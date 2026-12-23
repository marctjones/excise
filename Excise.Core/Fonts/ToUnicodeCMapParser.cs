using System.Globalization;
using System.Text;
using static Excise.Core.Fonts.CMapTokenizer;

namespace Excise.Core.Fonts;

/// <summary>
/// Parses ToUnicode CMap streams (ISO 32000-2 §9.10.3) into character-code →
/// Unicode-string mappings.
///
/// CMaps are emitted by every modern PDF producer for composite fonts. The
/// shape we have to handle:
///
///   <pre>
///   N begincodespacerange  &lt;LO&gt; &lt;HI&gt; ... endcodespacerange
///   N beginbfchar          &lt;src&gt; &lt;dst&gt; ... endbfchar
///   N beginbfrange         &lt;srcLo&gt; &lt;srcHi&gt; &lt;dst&gt;       ... endbfrange
///   N beginbfrange         &lt;srcLo&gt; &lt;srcHi&gt; [&lt;d1&gt; &lt;d2&gt;] ... endbfrange
///   </pre>
///
/// We tokenise the stream rather than regex it: the regex approach mis-matches
/// `<srcLo><srcHi>[<d1><d2>]` triples as if they were `<srcLo><srcHi><dstLo>`
/// simple ranges, double-emitting every array-form entry.
///
/// Source codes can be 1-, 2-, or even 4-byte; the codespace ranges declare
/// the lengths actually in use. Destination strings can be multi-character
/// (ligatures, ﬂag → "fl", emoji surrogate pairs, etc.) — we always store
/// them as System.String UTF-16.
/// </summary>
internal class ToUnicodeCMapParser
{
    private readonly Dictionary<int, string> _mapping = new();
    private readonly List<CodespaceRange> _codespaces = new();

    /// <summary>
    /// #2646: most entries one map may write, repeats included: 16 full 2-byte ranges, the
    /// budget <see cref="CidCMap"/> has (#2300).
    /// </summary>
    internal const int MaxMappedEntries = 16 * 65536;

    /// <summary>#2646: most characters those entries may hold in total.</summary>
    internal const int MaxMappedChars = 4 * MaxMappedEntries;

    private long _writtenEntries;
    private long _writtenChars;

    /// <summary>Parse a CMap byte stream. Returns code → Unicode string.</summary>
    public static Dictionary<int, string> Parse(byte[] cmapData)
    {
        var parser = new ToUnicodeCMapParser();
        parser.ParseInternal(Encoding.UTF8.GetString(cmapData));
        return parser._mapping;
    }

    /// <summary>Parse a CMap source string. Returns code → Unicode string.</summary>
    public static Dictionary<int, string> Parse(string cmapContent)
    {
        var parser = new ToUnicodeCMapParser();
        parser.ParseInternal(cmapContent);
        return parser._mapping;
    }

    /// <summary>Parse and return the parser instance for codespace introspection.</summary>
    public static ToUnicodeCMapParser ParseDetailed(byte[] cmapData)
    {
        var parser = new ToUnicodeCMapParser();
        parser.ParseInternal(Encoding.UTF8.GetString(cmapData));
        return parser;
    }

    /// <summary>Final code → Unicode mapping.</summary>
    public IReadOnlyDictionary<int, string> Mapping => _mapping;

    /// <summary>Declared codespace ranges (informs how many bytes per source code).</summary>
    internal IReadOnlyList<CodespaceRange> CodespaceRanges => _codespaces;

    /// <summary>Maximum source-code length declared by codespacerange (1, 2, 3, or 4).</summary>
    public int MaxCodeBytes => _codespaces.Count == 0 ? 1 : _codespaces.Max(r => r.Bytes);

    /// <summary>
    /// #2574: part of the map is damaged, so a code may mean something this parse
    /// did not read. Redaction reports it.
    /// </summary>
    internal bool IsDamaged { get; private set; }

    /// <summary>
    /// #2646: the map went over its budget. It is refused, not cut short: <see cref="Mapping"/>
    /// is empty and <see cref="IsDamaged"/> is set. The codespace ranges are still read.
    /// </summary>
    internal bool IsTooLarge { get; private set; }

    private void Map(int code, string text)
    {
        if (IsTooLarge) return;
        _writtenChars += text.Length;
        if (++_writtenEntries > MaxMappedEntries || _writtenChars > MaxMappedChars)
        {
            _mapping.Clear();
            IsTooLarge = IsDamaged = true;
            return;
        }
        _mapping[code] = text;
    }

    private void ParseInternal(string content)
    {
        var tokens = Tokenize(content);
        int i = 0;
        var isCMap = tokens.Count == 0;

        while (i < tokens.Count)
        {
            var t = tokens[i];

            // Look for `N keyword` openers.
            if (t.Type == TokenType.Keyword)
            {
                isCMap |= t.Text.StartsWith("begin", StringComparison.Ordinal);
                switch (t.Text)
                {
                    case "begincodespacerange":
                        var next = ParseCodespace(tokens, i + 1, _codespaces);
                        // An unended range must not take the rest of the map with it.
                        if (tokens[next - 1].Text != "endcodespacerange")
                        {
                            IsDamaged = true;
                            next = i + 1;
                        }
                        i = next;
                        continue;
                    case "beginbfchar":
                        i = ParseBfChar(tokens, i + 1);
                        continue;
                    case "beginbfrange":
                        i = ParseBfRange(tokens, i + 1);
                        continue;
                }
            }

            i++;
        }

        IsDamaged |= !isCMap;
    }

    // A damaged entry is stepped over at the entry's own size, as Poppler does, so the
    // entries after it still pair up; a section ends only at a begin… or end… keyword.
    private static bool IsSectionEdge(Token t) =>
        t.Type == TokenType.Keyword
        && (t.Text.StartsWith("end", StringComparison.Ordinal) || t.Text.StartsWith("begin", StringComparison.Ordinal));

    private int StepOver(List<Token> tokens, int i, int size)
    {
        IsDamaged = true;
        for (var end = Math.Min(i + size, tokens.Count); i < end && !IsSectionEdge(tokens[i]); i++) { }
        return i;
    }

    private int EndSection(List<Token> tokens, int i, string keyword)
    {
        if (i < tokens.Count && tokens[i].Text == keyword) return i + 1;
        IsDamaged = true;
        return i;
    }

    private int ParseBfChar(List<Token> tokens, int i)
    {
        while (i < tokens.Count && !IsSectionEdge(tokens[i]))
        {
            if (i + 1 >= tokens.Count || tokens[i].Type != TokenType.HexString
                || tokens[i + 1].Type is not (TokenType.HexString or TokenType.Name))
            {
                i = StepOver(tokens, i, 2);
                continue;
            }
            var src = tokens[i];
            var dst = tokens[i + 1];
            // dst can be either a hex string (the common case) or a /name (rare).
            if (dst.Type == TokenType.HexString)
            {
                int code = HexToInt(src.Text);
                Map(code, HexToUnicodeString(dst.Text));
            }
            i += 2;
        }
        return EndSection(tokens, i, "endbfchar");
    }

    private int ParseBfRange(List<Token> tokens, int i)
    {
        while (i < tokens.Count && !IsSectionEdge(tokens[i]))
        {
            if (i + 2 >= tokens.Count || tokens[i].Type != TokenType.HexString || tokens[i + 1].Type != TokenType.HexString
                || tokens[i + 2].Type is not (TokenType.HexString or TokenType.ArrayStart))
            {
                i = StepOver(tokens, i, 3);
                continue;
            }
            var lo = tokens[i];
            var hi = tokens[i + 1];
            var dst = tokens[i + 2];

            // Kept as long: the last code can be int.MaxValue, and the cap below adds to the first.
            long srcLo = HexToInt(lo.Text);
            long srcHi = HexToInt(hi.Text);

            // Cap the incrementing expansion: a malformed range like
            // <0000> <7FFFFFFF> must not hang the parser or exhaust memory.
            // Spec-conforming bfranges vary only in the last byte (≤ 256
            // codes); a 64K cap keeps even a full 2-byte range intact. #515
            if (srcHi - srcLo > 0xFFFF)
                srcHi = srcLo + 0xFFFF;

            if (dst.Type == TokenType.HexString)
            {
                // <lo> <hi> <dstLo> — incrementing destination.
                // For multi-character destinations only the *last* code point increments.
                var dstStr = HexToUnicodeString(dst.Text);
                for (long next = srcLo; next <= srcHi && dstStr.Length > 0 && !IsTooLarge; next++)
                {
                    int code = (int)next;
                    int offset = (int)(next - srcLo);
                    if (offset == 0)
                    {
                        Map(code, dstStr);
                    }
                    else
                    {
                        // Increment the last code point by `offset`.
                        var lastIdx = dstStr.Length;
                        // Walk back one code point
                        if (char.IsLowSurrogate(dstStr[lastIdx - 1]) && lastIdx >= 2)
                            lastIdx -= 2;
                        else
                            lastIdx -= 1;

                        var prefix = dstStr.Substring(0, lastIdx);
                        int lastCp = char.ConvertToUtf32(dstStr, lastIdx);
                        int nextCp = lastCp + offset;

                        // Incrementing past the Unicode range (or into the
                        // surrogate block) can only happen in a malformed
                        // range — stop rather than throw away the whole
                        // CMap on ConvertFromUtf32's exception. #515
                        if (nextCp > 0x10FFFF || (nextCp >= 0xD800 && nextCp <= 0xDFFF))
                            break;

                        Map(code, prefix + char.ConvertFromUtf32(nextCp));
                    }
                }
                i += 3;
            }
            else
            {
                // <lo> <hi> [ <d1> <d2> ... ] — explicit list, one entry per code.
                int j = i + 3;
                long code = srcLo;
                while (j < tokens.Count && tokens[j].Type != TokenType.ArrayEnd && !IsSectionEdge(tokens[j]))
                {
                    if (tokens[j].Type == TokenType.HexString && code <= srcHi)
                    {
                        Map((int)code, HexToUnicodeString(tokens[j].Text));
                        code++;
                    }
                    j++;
                }
                i = j < tokens.Count && tokens[j].Type == TokenType.ArrayEnd ? j + 1 : j;
            }
        }
        return EndSection(tokens, i, "endbfrange");
    }

    private static string HexToUnicodeString(string hex)
    {
        if (hex.Length == 0) return string.Empty;
        if ((hex.Length & 1) != 0) hex = "0" + hex;

        int byteCount = hex.Length / 2;
        var bytes = new byte[byteCount];
        for (int k = 0; k < byteCount; k++)
            bytes[k] = (byte)((HexDigit(hex[2 * k]) << 4) | HexDigit(hex[2 * k + 1]));

        // Per spec the destination is UTF-16BE. A 1-byte hex string (which would
        // be illegal as UTF-16BE because it needs an even byte count) means a
        // single 8-bit code; treat it as Latin-1.
        if (byteCount == 1)
            return ((char)bytes[0]).ToString(CultureInfo.InvariantCulture);

        return Encoding.BigEndianUnicode.GetString(bytes);
    }
}
