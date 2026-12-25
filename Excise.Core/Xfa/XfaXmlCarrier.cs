using System.Text;
using System.Xml;
using System.Xml.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Xfa;

/// <summary>
/// Reads and rewrites the XML Forms Architecture payload in /AcroForm /XFA.
/// </summary>
/// <remarks>
/// /XFA is either one stream containing a complete XDP document or an array of
/// packet-name/stream pairs. Packet arrays commonly split the opening and
/// closing XDP elements into separate streams, so the array must first be
/// considered as one XML document rather than parsing each stream in isolation.
/// </remarks>
internal static class XfaXmlCarrier
{
    private const long MaxXmlCharacters = 128L * 1024 * 1024;

    internal sealed record ScrubResult(bool Changed, int UnexaminedPacketCount);

    internal static ScrubResult ScrubTerms(
        PdfDocument document,
        IReadOnlyList<string> terms,
        bool caseSensitive,
        SeparatorMatching separators = default)
    {
        if (!TryGetXfa(document, out var acroForm, out var xfa))
            return new ScrubResult(false, 0);

        if (document.Resolve(xfa) is PdfStream singleStream)
        {
            if (!TryScrubXml(singleStream.DecodedData, terms, caseSensitive, separators,
                    out var rewritten, out var changed, out var hasRemainingTerm))
            {
                return new ScrubResult(false,
                    ContainsAnyTerm(singleStream.DecodedData, terms, caseSensitive, separators) ? 1 : 0);
            }

            if (changed)
                ReplaceStreamData(singleStream, rewritten);

            return new ScrubResult(changed, hasRemainingTerm ? 1 : 0);
        }

        if (document.Resolve(xfa) is not PdfArray packets)
            return new ScrubResult(false, 1);

        var streams = ResolvePacketStreams(document, packets);
        if (streams.Count == 0)
            return new ScrubResult(false, 1);

        // The standard packet-array shape is one XDP document split over the
        // streams (preamble opens xdp:xdp; postamble closes it). Parsing the
        // concatenation is the only way to validate that shape as XML.
        var combined = Concatenate(streams);
        if (TryScrubXml(combined, terms, caseSensitive, separators,
                out var combinedRewrite, out var combinedChanged, out var combinedHasRemainingTerm))
        {
            if (combinedChanged)
            {
                // Both a single XDP stream and a packet array are legal /XFA
                // values. Replacing a changed array with one complete stream
                // avoids unsafe byte-offset splitting after XML serialization.
                acroForm["XFA"] = document.AddIndirectObject(PdfStream.CreateCompressed(combinedRewrite));
            }

            return new ScrubResult(combinedChanged, combinedHasRemainingTerm ? 1 : 0);
        }

        // Some producers emit independently well-formed packet streams without
        // the preamble/postamble wrapper. Handle those in place. Any stream that
        // both fails XML parsing and contains a requested term remains explicitly
        // unexamined; callers surface that rather than falling back to byte splice.
        var anyChanged = false;
        var unexamined = 0;
        foreach (var stream in streams)
        {
            if (TryScrubXml(stream.DecodedData, terms, caseSensitive, separators,
                    out var rewritten, out var changed, out var hasRemainingTerm))
            {
                if (changed)
                {
                    ReplaceStreamData(stream, rewritten);
                    anyChanged = true;
                }
                if (hasRemainingTerm) unexamined++;
            }
            else if (ContainsAnyTerm(stream.DecodedData, terms, caseSensitive, separators))
            {
                unexamined++;
            }
        }

        return new ScrubResult(anyChanged, unexamined);
    }

    internal static int CountUnexaminedPackets(
        PdfDocument document,
        IReadOnlyList<string>? requestedTerms,
        bool caseSensitive = false,
        SeparatorMatching separators = default)
    {
        if (!TryGetXfa(document, out _, out var xfa)) return 0;

        var streams = document.Resolve(xfa) switch
        {
            PdfStream stream => new List<PdfStream> { stream },
            PdfArray packets => ResolvePacketStreams(document, packets),
            _ => new List<PdfStream>(),
        };

        if (requestedTerms == null || requestedTerms.Count == 0)
            return streams.Count == 0 ? 1 : streams.Count;

        if (streams.Count == 0) return 1;

        var combined = Concatenate(streams);
        if (TryLoadXml(combined, out var documentXml, out _))
            return XmlContainsAnyTerm(documentXml, requestedTerms, caseSensitive, separators) ? 1 : 0;

        var count = 0;
        foreach (var stream in streams)
        {
            if (TryLoadXml(stream.DecodedData, out var packetXml, out _))
            {
                if (XmlContainsAnyTerm(packetXml, requestedTerms, caseSensitive, separators)) count++;
            }
            else if (ContainsAnyTerm(stream.DecodedData, requestedTerms, caseSensitive, separators))
            {
                count++;
            }
        }

        return count;
    }

    internal static bool TryGetXfa(
        PdfDocument document,
        out PdfDictionary acroForm,
        out PdfObject xfa)
    {
        acroForm = null!;
        xfa = null!;

        if (document.Resolve(document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance)
            is not PdfDictionary resolvedAcroForm)
        {
            return false;
        }

        var candidate = resolvedAcroForm.GetOptional("XFA");
        if (candidate == null) return false;

        acroForm = resolvedAcroForm;
        xfa = candidate;
        return true;
    }

    internal static List<PdfStream> ResolvePacketStreams(PdfDocument document, PdfArray packets)
    {
        var streams = new List<PdfStream>();
        foreach (var item in packets)
        {
            if (document.Resolve(item) is PdfStream stream)
                streams.Add(stream);
        }
        return streams;
    }

    internal static byte[] Concatenate(IReadOnlyList<PdfStream> streams)
    {
        var length = streams.Sum(s => (long)s.DecodedData.Length);
        if (length > int.MaxValue)
            throw new InvalidDataException("The combined XFA packet data is too large to process.");

        var combined = new byte[(int)length];
        var offset = 0;
        foreach (var stream in streams)
        {
            var data = stream.DecodedData;
            Buffer.BlockCopy(data, 0, combined, offset, data.Length);
            offset += data.Length;
        }
        return combined;
    }

    private static bool TryScrubXml(
        byte[] bytes,
        IReadOnlyList<string> terms,
        bool caseSensitive,
        SeparatorMatching separators,
        out byte[] rewritten,
        out bool changed,
        out bool hasRemainingTerm)
    {
        rewritten = bytes;
        changed = false;
        hasRemainingTerm = false;
        if (!TryLoadXml(bytes, out var document, out var encoding)) return false;

        foreach (var attribute in document.Descendants().Attributes()
                     .Where(a => !a.IsNamespaceDeclaration))
        {
            var scrubbed = Excise(attribute.Value, terms, caseSensitive, separators);
            if (scrubbed == attribute.Value) continue;
            attribute.Value = scrubbed;
            changed = true;
        }

        foreach (var text in document.DescendantNodes().OfType<XText>())
        {
            var scrubbed = Excise(text.Value, terms, caseSensitive, separators);
            if (scrubbed == text.Value) continue;
            text.Value = scrubbed;
            changed = true;
        }

        foreach (var comment in document.DescendantNodes().OfType<XComment>())
        {
            var scrubbed = Excise(comment.Value, terms, caseSensitive, separators);
            if (scrubbed == comment.Value) continue;
            comment.Value = scrubbed;
            changed = true;
        }

        foreach (var instruction in document.DescendantNodes().OfType<XProcessingInstruction>())
        {
            var scrubbed = Excise(instruction.Data, terms, caseSensitive, separators);
            if (scrubbed == instruction.Data) continue;
            instruction.Data = scrubbed;
            changed = true;
        }

        if (changed)
            rewritten = Serialize(document, encoding);

        // A term can be split over XML nodes (for example, inline formatting).
        // We do not guess how to rewrite across those semantic boundaries, but
        // we do detect it so the caller can report the packet as unexamined.
        hasRemainingTerm = XmlContainsAnyTerm(document, terms, caseSensitive, separators);

        return true;
    }

    /// <summary>
    /// The one XFA XML loader (#1547 reuses it for layout): DTDs prohibited, no
    /// resolver (so no external entity and no network access), and a character
    /// cap. XFA is untrusted input wherever it is read.
    /// </summary>
    /// <remarks>
    /// Real forms hold data that is not well-formed: IRCC's IMM 1344 writes a bare <c>&amp;</c> in its
    /// option lists, and rejecting the packet for it showed the filled form empty (#1824). A document
    /// that does not parse is therefore read once more with every ampersand that starts no predefined
    /// or character reference taken as text, as pdf.js reads it.
    /// </remarks>
    internal static bool TryLoadXml(byte[] bytes, out XDocument document, out Encoding encoding)
    {
        encoding = DetectEncoding(bytes);
        return TryParseXml(bytes, out document)
            || (EscapeBareAmpersands(bytes) is { } repaired && TryParseXml(repaired, out document));
    }

    private static bool TryParseXml(byte[] bytes, out XDocument document)
    {
        document = null!;

        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = false,
                IgnoreProcessingInstructions = false,
                IgnoreWhitespace = false,
                MaxCharactersInDocument = MaxXmlCharacters,
            });
            document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            return document.Root != null;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// <paramref name="bytes"/> with each bare <c>&amp;</c> written as <c>&amp;amp;</c>, or null when
    /// there is none. CDATA sections, comments and processing instructions, where an ampersand is
    /// ordinary text (scripts are full of them), are copied as they are. Works on bytes, which holds for
    /// every ASCII-compatible encoding; UTF-16 (recognised by its zero bytes) is left alone.
    /// </summary>
    private static byte[]? EscapeBareAmpersands(byte[] bytes)
    {
        ReadOnlySpan<byte> source = bytes;
        if (source.IndexOf((byte)'&') < 0 || source.IndexOf((byte)0) >= 0)
            return null;

        MemoryStream? output = null;
        int copied = 0;
        int at = 0;
        while (at < source.Length)
        {
            int step = source[at..].IndexOfAny((byte)'&', (byte)'<');
            if (step < 0)
                break;
            at += step;
            var rest = source[at..];
            if (rest[0] == '<')
            {
                at += LiteralSectionLength(rest);
                continue;
            }

            if (!StartsReference(rest))
            {
                output ??= new MemoryStream(bytes.Length + 256);
                output.Write(source[copied..at]);
                output.Write("&amp;"u8);
                copied = at + 1;
            }
            at++;
        }

        if (output == null)
            return null;
        output.Write(source[copied..]);
        return output.ToArray();
    }

    /// <summary>The length of the CDATA section, comment or instruction at the start, else 1 (the <c>&lt;</c>).</summary>
    internal static int LiteralSectionLength(ReadOnlySpan<byte> markup)
    {
        ReadOnlySpan<byte> end;
        if (markup.StartsWith("<![CDATA["u8))
            end = "]]>"u8;
        else if (markup.StartsWith("<!--"u8))
            end = "-->"u8;
        else if (markup.StartsWith("<?"u8))
            end = "?>"u8;
        else
            return 1;

        int close = markup.IndexOf(end);
        return close < 0 ? markup.Length : close + end.Length;
    }

    private static bool StartsReference(ReadOnlySpan<byte> text)
    {
        if (text.StartsWith("&amp;"u8) || text.StartsWith("&lt;"u8) || text.StartsWith("&gt;"u8)
            || text.StartsWith("&quot;"u8) || text.StartsWith("&apos;"u8))
            return true;
        if (!text.StartsWith("&#"u8))
            return false;

        var digits = text[2..];
        bool hex = digits.StartsWith("x"u8);
        if (hex)
            digits = digits[1..];
        int length = 0;
        while (length < digits.Length
            && (hex ? char.IsAsciiHexDigit((char)digits[length]) : char.IsAsciiDigit((char)digits[length])))
        {
            length++;
        }
        return length > 0 && length < digits.Length && digits[length] == ';';
    }

    private static Encoding DetectEncoding(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }))
            return new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }))
            return new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

        // XML without a BOM defaults to UTF-8. XmlReader still honors an
        // encoding declaration while parsing; XFA encountered in practice is
        // overwhelmingly UTF-8, and preserving BOM/no-BOM is what affects the
        // serialized packet contract.
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    }

    private static byte[] Serialize(XDocument document, Encoding encoding)
    {
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings
        {
            Encoding = encoding,
            OmitXmlDeclaration = document.Declaration == null,
            Indent = false,
            NewLineHandling = NewLineHandling.None,
            CloseOutput = false,
        }))
        {
            document.Save(writer);
        }
        return output.ToArray();
    }

    private static void ReplaceStreamData(PdfStream stream, byte[] bytes)
    {
        // The setter owns /Filter and /Length (#1549: it now Flate-encodes,
        // so /Length is the COMPRESSED size, not bytes.Length).
        stream.DecodedData = bytes;
    }

    private static bool XmlContainsAnyTerm(
        XDocument document,
        IReadOnlyList<string> terms,
        bool caseSensitive,
        SeparatorMatching separators = default)
    {
        bool Holds(string value) => TermMatch.Holds(value, terms, caseSensitive, wholeWord: false, separators);

        return document.Descendants().Attributes().Where(a => !a.IsNamespaceDeclaration).Any(a => Holds(a.Value))
            || document.DescendantNodes().OfType<XText>().Any(n => Holds(n.Value))
            || document.DescendantNodes().OfType<XComment>().Any(n => Holds(n.Value))
            || document.DescendantNodes().OfType<XProcessingInstruction>().Any(n => Holds(n.Data))
            || document.Descendants().Any(e => Holds(e.Value));
    }

    private static bool ContainsAnyTerm(
        byte[] bytes,
        IReadOnlyList<string> terms,
        bool caseSensitive,
        SeparatorMatching separators = default)
    {
        var encodings = new[]
        {
            Encoding.UTF8,
            Encoding.BigEndianUnicode,
            Encoding.Unicode,
            Encoding.Latin1,
        };

        return encodings.Any(encoding => TermMatch.Holds(encoding.GetString(bytes), terms, caseSensitive, wholeWord: false, separators));
    }

    // Substring, not whole-word: the packet checks above read it that way too.
    private static string Excise(
        string value, IReadOnlyList<string> terms, bool caseSensitive, SeparatorMatching separators) =>
        TermMatch.Mask(value, terms, caseSensitive, wholeWord: false, separators) ?? value;
}
