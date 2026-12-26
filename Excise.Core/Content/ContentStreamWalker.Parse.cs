using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Parsing;

namespace Excise.Core.Content;

partial class ContentStreamWalker
{

    #region Inline images

    /// <summary>
    /// PDF spec ISO 32000-2:2020, Table 91 — inline image dict
    /// abbreviations. PDF allows either spelling on every key, but when
    /// BOTH appear in the same inline-image dict the spec was silent
    /// from PDF 1.0 (1993) until 2020. The PDF Association resolved
    /// (pdf-association/pdf-issues#3) that <b>the abbreviated key shall
    /// take precedence</b>. Without this, parsers that pick the wrong
    /// key get out of sync with the content stream — most viewers
    /// (Acrobat, Firefox, Chrome/PDFium, mutool) all needed fixes;
    /// see the SafeDocs test fixture <c>issue14256.pdf</c> which is
    /// specifically designed to exercise the eight semantic
    /// collisions in Table 91.
    /// </summary>
    private static readonly Dictionary<string, string> InlineImageFullToAbbrev = new()
    {
        ["BitsPerComponent"] = "BPC",
        ["ColorSpace"] = "CS",
        ["Decode"] = "D",
        ["DecodeParms"] = "DP",
        ["Filter"] = "F",
        ["Height"] = "H",
        ["ImageMask"] = "IM",
        ["Interpolate"] = "I",
        ["Length"] = "L",
        ["Width"] = "W",
    };

    /// <summary>
    /// The set of abbreviated forms (RHS of <see cref="InlineImageFullToAbbrev"/>)
    /// for fast O(1) "is this an abbreviated key?" lookups during parse.
    /// </summary>
    private static readonly HashSet<string> InlineImageAbbreviatedKeys =
        new(InlineImageFullToAbbrev.Values);

    /// <summary>
    /// Parse an inline image (§8.9.7).
    /// Called immediately after the BI token is consumed.
    /// Reads the image-parameter key-value pairs, skips past ID, and
    /// consumes the binary image data up to (and including) EI.
    ///
    /// Key normalization: full-form keys (e.g. <c>/Width</c>) are
    /// stored under their abbreviated equivalent (<c>/W</c>) so
    /// downstream code only sees one spelling. When both forms appear
    /// in the same dict, the abbreviated wins regardless of source
    /// order — implements the PDF Association's pdf-issues#3 ruling.
    /// </summary>
    private void ParseInlineImage<TSink>(ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        // --- 1. Parse abbreviated image parameters until 'ID' ---
        var imageParams = new PdfDictionary();
        // Tracks which abbreviated keys were *explicitly* set by the
        // source (i.e. an entry like `/W 10`, not `/Width 10` mapped).
        // When an explicit abbreviated key is present, later full-form
        // entries for the same semantic are ignored — abbreviated wins.
        var explicitlyAbbreviated = new HashSet<string>();

        while (_pos < _content.Length)
        {
            SkipWhitespaceAndComments();
            if (_pos >= _content.Length) break;

            // Peek: is this 'ID'?
            if (_content[_pos] == 'I' && _pos + 1 < _content.Length && _content[_pos + 1] == 'D' &&
                (_pos + 2 >= _content.Length || IsWhitespaceByte(_content[_pos + 2])))
            {
                _pos += 2; // consume 'ID'
                // Consume exactly one whitespace char that separates ID from data (per spec)
                if (_pos < _content.Length && IsWhitespaceByte(_content[_pos]))
                    _pos++;
                break;
            }

            var keyStart = _pos;
            var keyToken = ParseToken();
            if (keyToken is not PdfName keyName)
            {
                RecordSkipped(keyStart, _pos);
                continue;
            }
            var rawKey = keyName.Value;

            // Determine the canonical (abbreviated) storage key and
            // whether this key would be ignored under the precedence
            // rule. A full-form key is ignored iff its abbreviated
            // counterpart was explicitly set earlier.
            string canonicalKey = rawKey;
            bool ignore = false;
            if (InlineImageFullToAbbrev.TryGetValue(rawKey, out var ab))
            {
                canonicalKey = ab;
                if (explicitlyAbbreviated.Contains(ab)) ignore = true;
            }
            else if (InlineImageAbbreviatedKeys.Contains(rawKey))
            {
                explicitlyAbbreviated.Add(rawKey);
            }

            SkipWhitespaceAndComments();
            var valToken = ParseToken();
            if (ignore) continue;                   // abbreviated already won

            // ParseToken returns a `string` for keywords (because that's
            // how operator names propagate back to the main loop). For
            // inline-image dict values the only legal keywords are
            // booleans — promote those into proper PdfBoolean so
            // dict.GetBool("IM") works downstream.
            PdfObject? valObj = valToken switch
            {
                PdfObject obj => obj,
                "true" => PdfBoolean.True,
                "false" => PdfBoolean.False,
                _ => null,
            };
            if (valObj != null)
                imageParams[canonicalKey] = valObj;
        }

        // --- 2. Locate the end of the image data (past 'EI') ---
        // dataStart is the first byte of binary image data (the byte after
        // the single whitespace following ID, already consumed above).
        // dataEnd is the exclusive end of that data; the slice in between is
        // captured verbatim so the round-trip (rewrite) is lossless. (#354)
        //
        // §8.9.7 says ID is followed by EXACTLY ONE whitespace byte, and the
        // byte after it is data. Producers write CRLF anyway. pdf.js
        // bug1065245.pdf ends every one of its three inline images' ID with
        // `0d 0a` before the JPEG SOI:
        //
        //     ... I D 0d 0a ff d8 ff e0 ...
        //
        // Consuming only the `\r` left the data starting on `\n`, so the JPEG
        // decoder never found ffd8 at offset 0, returned null, and the page
        // rendered blank — while mutool and pdftocairo both draw it. Treat a
        // CRLF PAIR as the single separator, which is what they do.
        //
        // Deliberately narrow: only the exact `\r\n` pair, never a general
        // "skip all whitespace". For unfiltered inline image data the first
        // real byte can legitimately BE 0x0A or 0x20, and skipping those would
        // shift every sample by one — corrupting the image instead of failing
        // to draw it, which is the worse outcome.
        if (_pos > 0 && _pos < _content.Length &&
            _content[_pos - 1] == (byte)'\r' && _content[_pos] == (byte)'\n')
        {
            _pos++;
        }

        int dataStart = _pos;
        int dataEnd;
        bool consumed = false;

        // 2a. Trust an explicit data length when present (/L — PDF 2.0 §8.9.7;
        // or full-form /Length mapped to the canonical "L" key). Skip exactly
        // that many bytes and confirm EI follows. This avoids false-positive
        // 'EI' matches inside binary image data, which the byte-scan below
        // cannot reliably distinguish. (Issue #347)
        dataEnd = _content.Length;
        if (imageParams.GetOptional("L") is PdfInteger lenObj &&
            lenObj.Value > 0 && lenObj.Value <= int.MaxValue)
        {
            int afterData = _pos + (int)lenObj.Value;
            if (afterData <= _content.Length)
            {
                int probe = afterData;
                while (probe < _content.Length && IsWhitespaceByte(_content[probe])) probe++;
                if (probe + 1 < _content.Length &&
                    _content[probe] == 'E' && _content[probe + 1] == 'I' &&
                    (probe + 2 >= _content.Length || IsWordBoundaryByte(_content[probe + 2])))
                {
                    dataEnd = afterData; // data is exactly /L bytes
                    _pos = probe + 2;    // consume 'EI'
                    consumed = true;
                }
                // length present but EI didn't line up → fall back to scanning
            }
        }

        // 2b. No usable length: scan for 'EI' at a word boundary, consuming raw
        // image data. Each iteration advances _pos by at least one byte and
        // does a constant-time boundary check, so this is O(n) in the data size
        // and always terminates. A safety bound bails on absurd input — an
        // inline image with no /L that exceeds MaxInlineImageScanBytes without a
        // boundary EI is treated as malformed rather than scanned to the end of
        // a huge stream. (#347)
        if (!consumed)
        {
            dataEnd = _content.Length;
            while (_pos < _content.Length)
            {
                if (_pos - dataStart > MaxInlineImageScanBytes)
                    throw new PdfParseException(
                        $"Inline image (no /L) exceeded {MaxInlineImageScanBytes} bytes without an EI marker");
                if (IsWhitespaceByte(_content[_pos]) || _pos == dataStart)
                {
                    // Consume the whitespace, then check for 'EI'
                    int wsPos = _pos;
                    if (_pos != dataStart) _pos++; // skip whitespace byte

                    if (_pos + 1 < _content.Length &&
                        _content[_pos] == 'E' && _content[_pos + 1] == 'I' &&
                        (_pos + 2 >= _content.Length || IsWordBoundaryByte(_content[_pos + 2])))
                    {
                        // Data ends at the delimiter whitespace before EI
                        // (wsPos); the empty-data case (_pos == dataStart on
                        // the first iteration) leaves dataEnd == dataStart.
                        dataEnd = wsPos;
                        _pos += 2; // consume 'EI'
                        break;
                    }
                    // Not EI — roll back to whitespace position and advance one
                    _pos = wsPos + 1;
                }
                else
                {
                    _pos++;
                }
            }
        }

        // Capture the raw image data verbatim so ContentStreamWriter can
        // re-emit BI…ID<data>EI on round-trip. Clamp defensively in case a
        // malformed stream left the indices crossed or out of range.
        byte[] imageData = Array.Empty<byte>();
        if (dataEnd > dataStart && dataStart >= 0 && dataEnd <= _content.Length)
        {
            imageData = new byte[dataEnd - dataStart];
            Array.Copy(_content, dataStart, imageData, 0, dataEnd - dataStart);
        }

        FlushComments(ref sink);
        sink.OnInlineImage(imageParams, imageData);
    }

    private static bool IsWhitespaceByte(byte b) =>
        b == 0x20 || b == 0x09 || b == 0x0A || b == 0x0D || b == 0x0C || b == 0x00;

    private static bool IsWordBoundaryByte(byte b) =>
        IsWhitespaceByte(b) || b == '/' || b == '(' || b == ')' || b == '[' || b == ']';

    #endregion


    #region Tokenization

    private void SkipWhitespaceAndComments()
    {
        while (_pos < _content.Length)
        {
            var c = _content[_pos];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f' || c == 0)
            {
                _pos++;
            }
            else if (c == '%')
            {
                // Skip comment to end of line
                var start = _pos;
                while (_pos < _content.Length && _content[_pos] != '\n' && _content[_pos] != '\r')
                    _pos++;
                RecordSkipped(start, _pos);
            }
            else
            {
                break;
            }
        }
    }

    private object? ParseToken()
    {
        if (_pos >= _content.Length) return null;

        var c = _content[_pos];

        // String literal
        if (c == '(')
            return ParseStringLiteral();

        // Hex string
        if (c == '<')
        {
            if (_pos + 1 < _content.Length && _content[_pos + 1] == '<')
                return ParseDictionary();
            return ParseHexString();
        }

        // Array
        if (c == '[')
            return ParseArray();

        // Name
        if (c == '/')
            return ParseName();

        // Number or operator
        if (char.IsDigit((char)c) || c == '-' || c == '+' || c == '.')
            return ParseNumber();

        // Keyword/operator
        if (char.IsLetter((char)c) || c == '\'' || c == '"' || c == '*')
            return ParseKeyword();

        _pos++;
        return null;
    }

    private PdfString ParseStringLiteral()
    {
        // Accumulate BYTES, not chars. Building a .NET string and handing it to
        // PdfString(string) re-encoded the WHOLE operand as UTF-16BE-with-BOM
        // the moment any one char exceeded U+00FF — which a `\777` escape did,
        // because the octal value was not truncated to a byte. §7.3.4.2:
        // "high-order overflow shall be ignored". #980
        _stringScratchLen = 0; // reuse the scratch buffer across calls (#600)
        _pos++; // Skip '('
        int depth = 1;

        while (_pos < _content.Length && depth > 0)
        {
            var c = _content[_pos];

            if (c == '\\' && _pos + 1 < _content.Length)
            {
                _pos++;
                var escaped = _content[_pos];
                switch (escaped)
                {
                    case (byte)'n': ScratchAdd((byte)'\n'); break;
                    case (byte)'r': ScratchAdd((byte)'\r'); break;
                    case (byte)'t': ScratchAdd((byte)'\t'); break;
                    case (byte)'b': ScratchAdd((byte)'\b'); break;
                    case (byte)'f': ScratchAdd((byte)'\f'); break;
                    case (byte)'(': ScratchAdd((byte)'('); break;
                    case (byte)')': ScratchAdd((byte)')'); break;
                    case (byte)'\\': ScratchAdd((byte)'\\'); break;
                    // REVERSE SOLIDUS followed by an end-of-line marker is a
                    // line-continuation: it produces NO character (PDF32000-1
                    // §7.3.4.2 Table 3). CRLF is one marker, not two — consume
                    // both bytes. A mismatch here risks a matched-but-not-
                    // actually-excised redaction leak (#637).
                    case (byte)'\r':
                        if (_pos + 1 < _content.Length && _content[_pos + 1] == '\n') _pos++;
                        break;
                    case (byte)'\n':
                        break;
                    default:
                        if (escaped >= '0' && escaped <= '7')
                        {
                            int value = escaped - '0';
                            int digits = 1;
                            while (digits < 3 && _pos + 1 < _content.Length &&
                                   _content[_pos + 1] >= '0' && _content[_pos + 1] <= '7')
                            {
                                _pos++;
                                value = value * 8 + (_content[_pos] - '0');
                                digits++;
                            }
                            // Truncated to a byte (§7.3.4.2).
                            ScratchAdd(unchecked((byte)value));
                        }
                        else
                        {
                            ScratchAdd(escaped);
                        }
                        break;
                }
            }
            else if (c == '(')
            {
                depth++;
                ScratchAdd(c);
            }
            else if (c == ')')
            {
                depth--;
                if (depth > 0) ScratchAdd(c);
            }
            else
            {
                ScratchAdd(c);
            }
            _pos++;
        }

        return new PdfString(_stringScratch.AsSpan(0, _stringScratchLen).ToArray());
    }

    private PdfString ParseHexString()
    {
        _pos++; // Skip '<'
        _stringScratchLen = 0;
        int pendingNibble = -1;

        while (_pos < _content.Length && _content[_pos] != '>')
        {
            var c = (char)_content[_pos];
            // Per §7.3.4.3 a hex string holds only hex digits (whitespace is
            // ignored). Consume ONLY hex digits — letters G–Z would otherwise
            // reach a numeric conversion and throw FormatException on hostile
            // input. (#352)
            if (Uri.IsHexDigit(c))
            {
                int nibble = HexDigitValue(c);
                if (pendingNibble < 0)
                {
                    pendingNibble = nibble;
                }
                else
                {
                    ScratchAdd((byte)((pendingNibble << 4) | nibble));
                    pendingNibble = -1;
                }
            }
            _pos++;
        }
        _pos++; // Skip '>'

        // An odd digit count is padded with a trailing 0 (§7.3.4.3), which is
        // exactly a lone high nibble.
        if (pendingNibble >= 0)
            ScratchAdd((byte)(pendingNibble << 4));

        // Byte-identical to the previous build-a-string-then-PdfString(string)
        // form: every code is ≤ 0xFF, and that constructor Latin-1-encodes any
        // string with no char above U+00FF.
        return new PdfString(_stringScratch.AsSpan(0, _stringScratchLen).ToArray());
    }

    private static int HexDigitValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1
    };

    /// <summary>
    /// The most graphics states a page may have saved at once (<c>q</c> without its <c>Q</c>). Annex C
    /// asks readers for 28; real pages that never close theirs reach some thousands.
    /// </summary>
    internal const int MaxSavedStates = 100_000;

    /// <summary>
    /// Refuses a page that saves states without end: 20 million <c>q</c>, 39 KB in the file, took more
    /// than 4 GB. Leaving out the extra saves instead would put what follows in another place than other
    /// readers show it, and redaction would look for it there.
    /// </summary>
    internal static void ThrowIfTooManySavedStates(int saved)
    {
        if (saved < MaxSavedStates)
            return;
        throw new PdfParseException($"More than {MaxSavedStates:N0} graphics states are saved at once.")
        {
            IsResourceGuard = true,
        };
    }

    private PdfArray ParseArray()
    {
        // Bound recursion: ParseArray -> ParseToken -> ParseArray for nested
        // arrays. A deeply nested array in hostile input would otherwise drive
        // a StackOverflow, which .NET cannot catch. (#346/#971)
        if (++_nestingDepth > MaxNestingDepth)
        {
            _nestingDepth--;
            throw new PdfParseException(
                $"Maximum nesting depth ({MaxNestingDepth}) exceeded while parsing content-stream array");
        }
        try
        {
            var result = new PdfArray();
            _pos++; // Skip '['

            while (_pos < _content.Length)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                SkipWhitespaceAndComments();
                if (_pos >= _content.Length || _content[_pos] == ']')
                {
                    _pos++;
                    break;
                }

                // §7.3.6: an array element may be any object, including the
                // `true`/`false`/`null` literals ParseToken returns as keywords.
                // Dropping them shifts every later element: an inline image's
                // `/DP [null <<…>>]` then handed its predictor to the first
                // filter instead of the second and drew noise (#2199).
                var itemStart = _pos;
                var item = ParseToken();
                var element = item switch
                {
                    PdfObject obj => obj,
                    "true" => PdfBoolean.True,
                    "false" => PdfBoolean.False,
                    "null" => PdfNull.Instance,
                    _ => null,
                };
                if (element != null)
                    result.Add(element);
                else
                    RecordSkipped(itemStart, _pos);
            }

            return result;
        }
        finally { _nestingDepth--; }
    }

    private PdfDictionary ParseDictionary()
    {
        if (++_nestingDepth > MaxNestingDepth)
        {
            _nestingDepth--;
            throw new PdfParseException(
                $"Maximum nesting depth ({MaxNestingDepth}) exceeded while parsing content-stream dictionary");
        }

        try
        {
            var result = new PdfDictionary();
            _pos += 2; // Skip '<<'

            while (_pos < _content.Length)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                SkipWhitespaceAndComments();
                if (_pos + 1 < _content.Length && _content[_pos] == '>' && _content[_pos + 1] == '>')
                {
                    _pos += 2;
                    break;
                }

                var keyStart = _pos;
                var keyToken = ParseToken();
                if (keyToken is not PdfName key)
                {
                    RecordSkipped(keyStart, _pos);
                    continue;
                }

                SkipWhitespaceAndComments();
                if (_pos + 1 < _content.Length && _content[_pos] == '>' && _content[_pos + 1] == '>')
                {
                    result[key] = PdfNull.Instance;
                    _pos += 2;
                    break;
                }

                var valueStart = _pos;
                var valueToken = ParseToken();
                var value = valueToken switch
                {
                    PdfObject obj => obj,
                    "true" => PdfBoolean.True,
                    "false" => PdfBoolean.False,
                    "null" => PdfNull.Instance,
                    _ => null,
                };
                if (value != null)
                    result[key] = value;
                else
                    RecordSkipped(valueStart, _pos);
            }

            return result;
        }
        finally { _nestingDepth--; }
    }

    private PdfName ParseName()
    {
        _pos++; // Skip '/'
        int segStart = _pos;
        StringBuilder? sb = null; // only needed when a #XX escape occurs (rare)

        while (_pos < _content.Length)
        {
            var c = _content[_pos];
            // §7.2.3 Table 2: the delimiters are ()<>[]{}/% and every
            // whitespace byte. FORM FEED and the two BRACES were missing from
            // this copy and present in the extractor's, so `/Name{` parsed as
            // the name "Name{" in one machine and "Name" in the other — a
            // resource lookup that resolves in one and not the other (#980).
            if (IsWhitespaceByte(c) || c == '/' ||
                c == '[' || c == ']' || c == '<' || c == '>' ||
                c == '(' || c == ')' || c == '{' || c == '}')
                break;

            if (c == '#' && _pos + 2 < _content.Length)
            {
                var hex = Encoding.ASCII.GetString(_content, _pos + 1, 2);
                if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var code))
                {
                    sb ??= new StringBuilder();
                    sb.Append(Latin1(segStart, _pos - segStart));
                    sb.Append((char)code);
                    _pos += 3;
                    segStart = _pos;
                    continue;
                }
            }

            _pos++;
        }

        // The overwhelmingly common name has no #XX escape and needs no builder
        // at all — one Latin-1 decode of the byte run, which is exactly what
        // appending `(char)b` per byte produced.
        if (sb == null)
            return new PdfName(Latin1(segStart, _pos - segStart));

        sb.Append(Latin1(segStart, _pos - segStart));
        return new PdfName(sb.ToString());
    }

    /// <summary>Latin-1 decode of a content byte run — the `(char)b` cast, in bulk.</summary>
    private string Latin1(int start, int length) =>
        length <= 0 ? string.Empty : Encoding.Latin1.GetString(_content, start, length);

    private PdfObject ParseNumber()
    {
        int start = _pos;
        bool hasDot = false;

        while (_pos < _content.Length)
        {
            var c = _content[_pos];
            if (char.IsDigit((char)c) || c == '-' || c == '+' || c == '.')
            {
                if (c == '.') hasDot = true;
                _pos++;
            }
            else
            {
                break;
            }
        }

        int length = _pos - start;

        // Numeric operands are the bulk of a content stream (TJ kerns, Td/Tm/cm
        // coordinates). A StringBuilder plus its char[] plus the finished string
        // PER NUMBER is what #600 measured and removed on the extraction side;
        // this tokenizer is now that hot path, so it parses off a stack span
        // instead. Bit-identical: the same TryParse overloads see the same
        // characters, and a parse failure still yields integer 0.
        if (length <= MaxStackNumberChars)
        {
            Span<char> buffer = stackalloc char[MaxStackNumberChars];
            for (int i = 0; i < length; i++)
                buffer[i] = (char)_content[start + i];
            return ParseNumber(buffer[..length], hasDot);
        }

        return ParseNumber(Latin1(start, length).AsSpan(), hasDot);
    }

    private const int MaxStackNumberChars = 64;

    private static PdfObject ParseNumber(ReadOnlySpan<char> text, bool hasDot)
    {
        if (hasDot)
        {
            if (double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d))
                return new PdfReal(d) { FromFile = true };
        }
        else
        {
            if (int.TryParse(text, out var i))
                return IntegerFor(i);
        }

        return IntegerFor(0);
    }

    private string ParseKeyword()
    {
        int start = _pos;

        while (_pos < _content.Length)
        {
            var c = _content[_pos];
            if (char.IsLetterOrDigit((char)c) || c == '\'' || c == '"' || c == '*')
                _pos++;
            else
                break;
        }

        int length = _pos - start;

        // Return the cached instance for a known token (every operator, plus the
        // three literal keywords) — value-identical to the substring, and
        // allocation-free for the case that is essentially all of them (#600).
        if (length is > 0 and <= MaxKnownKeywordChars)
        {
            Span<char> buffer = stackalloc char[MaxKnownKeywordChars];
            for (int i = 0; i < length; i++)
                buffer[i] = (char)_content[start + i];
            if (KnownKeywordLookup.TryGetValue(buffer[..length], out var known))
                return known;
        }

        return Latin1(start, length);
    }

    private const int MaxKnownKeywordChars = 8;

    private static double GetNumber(PdfObject obj)
    {
        return obj switch
        {
            PdfInteger i => i.Value,
            PdfReal r => r.Value,
            _ => 0
        };
    }

    private static readonly HashSet<string> Operators = new()
    {
        // Graphics state
        "q", "Q", "cm", "w", "J", "j", "M", "d", "ri", "i", "gs",
        // Path construction
        "m", "l", "c", "v", "y", "h", "re",
        // Path painting
        "S", "s", "f", "F", "f*", "B", "B*", "b", "b*", "n",
        // Clipping
        "W", "W*",
        // Text
        "BT", "ET", "Tc", "Tw", "Tz", "TL", "Tf", "Tr", "Ts",
        "Td", "TD", "Tm", "T*", "Tj", "TJ", "'", "\"",
        // Color
        "CS", "cs", "SC", "SCN", "sc", "scn", "G", "g", "RG", "rg", "K", "k",
        // Shading
        "sh",
        // XObject/Images
        "Do", "BI", "ID", "EI",
        // Type 3 font character widths
        "d0", "d1",
        // Marked content + compatibility
        "MP", "DP", "BMC", "BDC", "EMC", "BX", "EX"
    };

    private static bool IsOperator(string token) => Operators.Contains(token);

    // Span-keyed lookup returning the cached string instance for a known
    // content-stream token, so ParseKeyword does not allocate a fresh string per
    // operator (#600). Covers every operator plus the non-operator keywords that
    // legally appear as operands.
    private static readonly HashSet<string> KnownKeywords =
        new(Operators.Concat(new[] { "true", "false", "null" }), StringComparer.Ordinal);

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> KnownKeywordLookup =
        KnownKeywords.GetAlternateLookup<ReadOnlySpan<char>>();

    #endregion
}
