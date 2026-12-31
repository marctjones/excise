using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

namespace Excise.Redaction.CopyCheck;

/// <summary>
/// What redaction could not read in a damaged file, reported so the result is not
/// called clean: objects a damaged stream swallowed (#2572), a content stream no page
/// uses any more (#2573), a font whose <c>/ToUnicode</c> map is damaged (#2574), and a
/// term split by characters that print nothing (#2575). Nothing here removes anything.
/// </summary>
internal static class UnreadTextAudit
{
    /// <summary>A redaction's terms and the rules it matched them by.</summary>
    internal sealed record Search(IReadOnlyList<string> Terms, MatchRules Rules)
    {
        /// <summary>Spacing left out as well: what is read here has no reliable word breaks.</summary>
        internal bool FoundIn(string? text) =>
            TermMatch.Holds(text, Terms, Rules)
            || TermMatch.Holds(text, Terms, Rules.IgnoringSeparators());
    }

    /// <summary>One row per thing in the document this redaction could not read or did not remove.</summary>
    internal static List<CarrierResult> Inspect(PdfDocument document, Search search)
    {
        var rows = new List<CarrierResult>();
        var dictionaries = RedactionObjectGraph.ReachableDictionaries(document);
        rows.AddRange(DamagedToUnicodeMaps(document, dictionaries));
        if (search.Terms.Count == 0) return rows;

        var pageContent = PageContentStreams(document);
        foreach (var stream in dictionaries.OfType<PdfStream>())
        {
            if (stream.ResolveName(document, "Type") is "EmbeddedFile" or "ObjStm" or "XRef") continue;
            if (SwallowedObjects(stream, search) is { } swallowed) rows.Add(swallowed);
            if (!pageContent.Contains(stream) && UnusedContent(document, stream, search) is { } unused) rows.Add(unused);
        }
        return rows;
    }

    // ── A term split by characters that print nothing (#2575) ─────────────

    /// <summary>
    /// A row when <paramref name="letters"/> spell a term only with their unprintable
    /// characters left out, as Poppler reads them. Not removed: the characters may
    /// stand between two words.
    /// </summary>
    internal static CarrierResult? SplitTerm(IReadOnlyList<Letter> letters, int pageNumber, Search search)
    {
        if (!letters.Any(PrintsNothing)) return null;

        var text = new StringBuilder();
        var dropped = new List<int>();
        Letter? previous = null;
        foreach (var letter in letters)
        {
            if (PrintsNothing(letter))
            {
                dropped.Add(text.Length);
                continue;
            }
            if (previous != null && StartsNewLine(previous, letter)) text.Append('\n');
            text.Append(letter.Value);
            previous = letter;
        }

        var value = text.ToString();
        foreach (var term in search.Terms)
            for (var at = 0; at < value.Length;)
            {
                var found = TermMatch.IndexOf(value, term, search.Rules, at, out var length);
                if (found < 0) break;
                if (dropped.Any(d => d > found && d < found + length))
                    return new CarrierResult($"text split by unprintable characters on page {pageNumber}", false,
                        "the term can be read there when the characters between its letters are left out, as some " +
                        "programs do; it was not removed, so check the page");
                at = found + 1;
            }
        return null;
    }

    private static bool PrintsNothing(Letter letter) =>
        letter.Value.Length > 0 && letter.Value.All(c => (char.IsControl(c) && !char.IsWhiteSpace(c)) || c == '\uFFFD');

    private static bool StartsNewLine(Letter previous, Letter next)
    {
        var size = Math.Max(Math.Abs(previous.FontSize), 1);
        return Math.Abs(next.StartY - previous.StartY) > size && Math.Abs(next.StartX - previous.StartX) > size;
    }

    // ── A damaged /ToUnicode (#2574) ──────────────────────────────────────

    private static IEnumerable<CarrierResult> DamagedToUnicodeMaps(PdfDocument document, List<PdfDictionary> dictionaries)
    {
        var seen = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        foreach (var font in dictionaries)
        {
            if (font.ResolveStream(document, "ToUnicode") is not { } map || !seen.Add(map)) continue;
            GlyphUnicodeDecoder.ReadToUnicode(map, out var damaged);
            if (damaged)
                yield return new CarrierResult($"font {font.ResolveName(document, "BaseFont") ?? "(unnamed)"}", false,
                    "its /ToUnicode map is damaged, so text in this font may not have been fully read, and " +
                    "another program may read the term in it");
        }
    }

    // ── A content stream no page uses (#2573) ─────────────────────────────

    // A content stream has none of these keys; fonts, images, profiles and functions do.
    private static readonly string[] OtherStreamKeys =
        ["Type", "Subtype", "Length1", "N", "FunctionType", "ShadingType", "PatternType", "Width"];

    private static CarrierResult? UnusedContent(PdfDocument document, PdfStream stream, Search search)
    {
        if (document.PageCount == 0 || OtherStreamKeys.Any(key => stream.ContainsKey(key))) return null;
        // One that can't be unpacked is listed by WholeFileCheck.
        if (CarrierTextRecovery.SafeDecoded(stream) is not { Length: > 0 } bytes
            || !CarrierTextRecovery.LooksLikeContentStream(bytes)) return null;

        var held = search.FoundIn(ShownStrings(bytes));
        try
        {
            var page = OwnerOf(document, stream);
            held = held || search.FoundIn(CarrierTextRecovery.StreamPaintedText(document, page, stream, page.Resources, default));
        }
        // It cannot be walked: what its strings spell is all there is to go by.
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            if (!held)
                return new CarrierResult($"content stream {stream.ObjectNumber ?? 0} 0 R that no page uses", false,
                    "it could not be read as page content, so excise couldn't check the text it draws");
        }
        return held
            ? new CarrierResult($"content stream {stream.ObjectNumber ?? 0} 0 R that no page uses", false,
                "its text holds the term; no page shows it, but the saved file keeps it")
            : null;
    }

    private static HashSet<PdfStream> PageContentStreams(PdfDocument document)
    {
        var streams = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        for (var p = 1; p <= document.PageCount; p++)
            foreach (var stream in StreamsOf(document, document.GetPage(p).Dictionary.GetOptional("Contents")))
                streams.Add(stream);
        return streams;
    }

    /// <summary>The page whose dictionary points at the stream under some other key, else the first page.</summary>
    private static PdfPage OwnerOf(PdfDocument document, PdfStream stream)
    {
        for (var p = 1; p <= document.PageCount; p++)
        {
            var page = document.GetPage(p);
            if (page.Dictionary.Values.Any(v => StreamsOf(document, v).Any(s => ReferenceEquals(s, stream))))
                return page;
        }
        return document.GetPage(1);
    }

    private static IEnumerable<PdfStream> StreamsOf(PdfDocument document, PdfObject? value) =>
        document.Resolve(value ?? PdfNull.Instance) switch
        {
            PdfStream stream => [stream],
            PdfArray array => array.Select(document.Resolve).OfType<PdfStream>(),
            _ => [],
        };

    // ── Objects inside a stream (#2572) ───────────────────────────────────

    private static CarrierResult? SwallowedObjects(PdfStream stream, Search search)
    {
        var bytes = stream.EncodedData;
        var at = PdfLexer.SwallowedObjectAt(bytes);
        if (at < 0) return null;

        var tail = bytes[at..];
        var held = search.FoundIn(CarrierTextRecovery.DecodeTextBytes(tail)) || search.FoundIn(ShownStrings(tail));
        var holdsStreams = false;
        for (var from = 0; !held;)
        {
            var start = tail.AsSpan(from).IndexOf("stream"u8);
            if (start < 0) break;
            start += from + "stream"u8.Length;
            from = start;
            var length = tail.AsSpan(start).IndexOf("endstream"u8);
            if (length < 0) length = tail.Length - start;
            holdsStreams = true;
            while (length > 0 && tail[start] is (byte)'\r' or (byte)'\n') { start++; length--; }
            from = start + length + (start + length < tail.Length ? "endstream"u8.Length : 0);
            var inner = Excise.Objects.Filters.FlateFilterDecoder.DecodeUntilDamage(tail[start..(start + length)], MaxInnerBytes);
            held = search.FoundIn(ShownStrings(inner));
        }
        if (!held && !holdsStreams) return null;
        return new CarrierResult($"other objects inside damaged stream {stream.ObjectNumber ?? 0} 0 R", false,
            held
                ? "they hold the term; the stream runs past its real end, and the saved file keeps those bytes"
                : "the stream runs past its real end, and the content in those bytes was not fully examined");
    }

    private const int MaxInnerBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Every string in <paramref name="bytes"/>, one per line, with the pieces of a
    /// <c>TJ</c> array joined: a kerned word is one word.
    /// </summary>
    private static string ShownStrings(byte[] bytes)
    {
        var text = new StringBuilder();
        var inArray = false;
        for (var i = 0; i < bytes.Length; i++)
            switch (bytes[i])
            {
                case (byte)'[': inArray = true; break;
                case (byte)']': inArray = false; text.Append('\n'); break;
                case (byte)'(' or (byte)'<' when StringAt(bytes, ref i) is { } value:
                    text.Append(value);
                    if (!inArray) text.Append('\n');
                    break;
            }
        return text.ToString();
    }

    /// <summary>The string that starts at <paramref name="i"/>, leaving it on the last byte; null when it is not one.</summary>
    private static string? StringAt(byte[] bytes, ref int i)
    {
        var end = i + 1;
        if (bytes[i] == (byte)'<')
        {
            while (end < bytes.Length && (char.IsAsciiHexDigit((char)bytes[end]) || char.IsWhiteSpace((char)bytes[end]))) end++;
            if (end >= bytes.Length || bytes[end] != (byte)'>') return null;
        }
        else
        {
            for (var depth = 1; end < bytes.Length; end++)
            {
                if (bytes[end] == (byte)'\\') end++;
                else if (bytes[end] == (byte)'(') depth++;
                else if (bytes[end] == (byte)')' && --depth == 0) break;
            }
            if (end >= bytes.Length) return null;
        }

        try
        {
            using var parser = new PdfParser(bytes[i..(end + 1)]);
            if (parser.ParseObject() is not PdfString value) return null;
            i = end;
            return value.Value;
        }
        // Harmless: these bytes are no string, and the search goes on with the next one.
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return null; }
    }
}
