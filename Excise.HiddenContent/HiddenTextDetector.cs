using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Excise.Content;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>
/// A piece of text that is present in the PDF content stream but
/// visually hidden by an opaque object (filled rectangle, image, etc.)
/// painted on top of it later in the stream.
/// </summary>
/// <remarks>
/// This is the "redaction by black box" failure mode — the author
/// thought they redacted the text by drawing over it, but the bytes
/// are still there and any extractor will find them. Tools that
/// receive such a PDF should be able to detect and surface the leak.
/// </remarks>
public sealed record HiddenTextRecord(
    int PageNumber,             // 1-based
    string Text,
    PdfRectangle BoundingBox,   // page-space (bottom-left origin)
    string HiddenBy,            // e.g. "black filled rectangle", "image /Im0"
                                // #1587: the OBSTRUCTION's own rectangle -- the redaction mark this text
                                // was hiding under. The recovery model links findings to marks, and this
                                // detector already knows exactly which fill covered which run; re-deriving
                                // that link geometrically downstream would be a guess where an exact
                                // answer was available. Null for the #796 symbol-cmap class, which has no
                                // obstruction: nothing is drawn over that text, its ENCODING hides it.
    PdfRectangle? ObstructionBox = null)
{
    /// <summary>The searchable text of a scanned page, with no dark box over it (#1669).</summary>
    public bool IsScanText { get; init; }

    internal IReadOnlyList<Excise.HiddenContent.HiddenWord> Words { get; init; } = [];

    /// <summary>What covers it is white or nearly white, so nothing shows where it is (#3010).</summary>
    internal bool IsUnderWhite { get; init; }
}

/// <summary>
/// Scans a PDF for text that is structurally present but visually
/// hidden: covered by a later drawing, matching the background, clipped
/// away, or painted in an invisible render mode.
/// </summary>
/// <remarks>
/// Visibility comes from <see cref="Excise.HiddenContent.PageContentWalk"/>, a sink
/// on <see cref="Excise.Content.ContentStreamWalker"/>, so form XObjects, clipping,
/// transparency and layers are read as the renderer and text extraction read
/// them. Reveal-hidden-text, unredact, audit and redaction matching all use
/// this scan.
/// </remarks>
public static class HiddenTextDetector
{
    /// <summary>
    /// <see cref="HiddenTextRecord.HiddenBy"/> value for the #796 class: a
    /// symbolic simple TrueType whose <c>(3,0)</c> symbol-cmap glyphs spell
    /// real text, but which carries an <c>/Encoding</c> so every extractor
    /// (excise, mutool, poppler — #794/#795) decodes the WinAnsi interpretation
    /// instead. The visible text is not recoverable by extraction, so
    /// <see cref="PdfDocumentRedactionExtensions.RedactText"/> cannot match it.
    /// </summary>
    internal const string SymbolCmapUnrecoverable =
        "visible text via (3,0) symbol cmap not recoverable by extraction — redaction may not reach it";

    /// <summary>
    /// RGB distance below which text cannot be told from its background.
    /// Shared with <see cref="PageContentWalk"/>.
    /// </summary>
    internal const double SameColorDistance = 0.20;

    /// <summary>Scan every page of <paramref name="document"/>.</summary>
    /// <param name="includeVisibleFailedRedactions">#1184: when true, ALSO report
    /// Pairing C — READABLE text on a redaction-shaped box (a visible failed
    /// redaction, #1180). Default false keeps this a HIDDEN-text detector: a
    /// legible box is not hidden, and folding it in broke the #1131 negative
    /// controls. De-redaction AUDITS opt in; a hidden-text query does not.</param>
    public static IReadOnlyList<HiddenTextRecord> Scan(PdfDocument document,
        bool includeVisibleFailedRedactions = false) => Scan(document, includeVisibleFailedRedactions, beforePage: null, labels: null);

    /// <summary>What <see cref="Scan(PdfDocument, bool)"/> finds, readable text on redaction boxes included.</summary>
    /// <param name="document">The document.</param>
    /// <param name="unreadFonts">Gets the fonts whose damaged program kept the scan from checking their text.</param>
    internal static IReadOnlyList<HiddenTextRecord> ScanRedacted(PdfDocument document, HashSet<(string Font, int Page)> unreadFonts) =>
        Scan(document, includeVisibleFailedRedactions: true, beforePage: null, labels: null, unreadFonts);

    private static List<HiddenTextRecord> Scan(
        PdfDocument document, bool includeVisibleFailedRedactions, Action<int>? beforePage, List<HiddenTextRecord>? labels,
        HashSet<(string Font, int Page)>? unreadFonts = null)
    {
        var all = new List<HiddenTextRecord>();
        for (int p = 1; p <= document.PageCount; p++)
        {
            beforePage?.Invoke(p);
            all.AddRange(ScanPageCore(document.GetPage(p), includeVisibleFailedRedactions, darkBoxes: null, labels, unreadFonts));
        }
        return all;
    }

    /// <summary>
    /// What an audit reports: also readable text on a redaction-shaped box, and nothing without a letter or a
    /// digit. The ruled line under a signature, "______", is text to a PDF (#1669).
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="beforePage">Called with each 1-based page number, for progress and to stop by throwing.</param>
    /// <param name="labels">Gets the labels on redaction boxes, such as "(b)(6)". They are not text left behind (#3011).</param>
    internal static IEnumerable<HiddenTextRecord> ScanForAudit(
        PdfDocument document, Action<int>? beforePage = null, List<HiddenTextRecord>? labels = null) =>
        Scan(document, includeVisibleFailedRedactions: true, beforePage, labels)
            .Where(hit => !hit.Text.All(c => char.IsPunctuation(c) || char.IsWhiteSpace(c)));

    /// <summary>
    /// Scan a single page. The records carry its <see cref="PdfPage.PageNumber"/>.
    /// </summary>
    public static IReadOnlyList<HiddenTextRecord> ScanPage(PdfPage page, bool includeVisibleFailedRedactions = false)
        => ScanPageCore(page, includeVisibleFailedRedactions, darkBoxes: null);

    /// <summary>
    /// The page's dark opaque filled rectangles, in page space — the marks a
    /// redaction (real or fake) leaves. Same walk and same colour rule as the
    /// hidden-text scan, so the unredact carrier channel can say which
    /// findings sit under a redaction mark without a second operator walk.
    /// </summary>
    internal static IReadOnlyList<PdfRectangle> DarkFilledBoxes(PdfPage page)
    {
        var boxes = new List<PdfRectangle>();
        ScanPageCore(page, includeVisibleFailedRedactions: false, darkBoxes: boxes);
        return boxes;
    }

    private static IReadOnlyList<HiddenTextRecord> ScanPageCore(PdfPage page,
        bool includeVisibleFailedRedactions, List<PdfRectangle>? darkBoxes, List<HiddenTextRecord>? labels = null,
        HashSet<(string Font, int Page)>? unreadFonts = null)
    {
        var pageNumber = page.PageNumber;
        var records = new List<HiddenTextRecord>();
        var layers = new HiddenLayers(page.Document);
        var fonts = new ContentStreamWalker.FontCache();
        var walk = PageContentWalk.Run(page, page.GetAnnotations(), layers, fonts, CancellationToken.None);

        foreach (var hit in walk.AuditHits)
        {
            if (string.IsNullOrWhiteSpace(hit.Text))
                continue;
            records.Add(new HiddenTextRecord(pageNumber, hit.Text, hit.Area, hit.HiddenBy, hit.ObstructionBox) { IsScanText = hit.IsScanText, Words = hit.Words, IsUnderWhite = hit.IsUnderWhite });
        }

        if (includeVisibleFailedRedactions)
        {
            foreach (var hit in walk.FailedRedactions)
            {
                if (string.IsNullOrWhiteSpace(hit.Text))
                    continue;
                records.Add(new HiddenTextRecord(pageNumber, hit.Text, hit.Area, hit.HiddenBy, hit.ObstructionBox));
            }
        }

        labels?.AddRange(walk.Labels.Select(label =>
            new HiddenTextRecord(pageNumber, label.Text, label.Area, label.HiddenBy, label.ObstructionBox)));

        AddSymbolCmapRecords(page, pageNumber, records, unreadFonts);

        if (darkBoxes != null)
            darkBoxes.AddRange(walk.DarkFilledBoxes);

        return records;
    }

    /// <summary>
    /// #796: a simple symbolic TrueType whose (3,0) cmap spells text that
    /// extraction, honouring /Encoding, does not recover.
    /// </summary>
    private static void AddSymbolCmapRecords(
        PdfPage page, int pageNumber, List<HiddenTextRecord> records, HashSet<(string Font, int Page)>? unreadFonts)
    {
        var cache = new Dictionary<PdfDictionary, IReadOnlyDictionary<int, string>?>(
            ReferenceEqualityComparer.Instance);
        string? run = null;
        PdfRectangle box = default;
        string? fontName = null;

        void Flush()
        {
            if (run == null)
                return;
            records.Add(new HiddenTextRecord(pageNumber, run, box, SymbolCmapUnrecoverable));
            run = null;
            fontName = null;
        }

        foreach (var letter in page.Letters)
        {
            var font = page.GetFont(letter.FontName);
            var map = ResolveSymbolDivergenceMap(page, font, cache, unreadFonts);
            var raw = letter.CodeByteLength == 1 ? ((char)(letter.CharacterCode & 0xFF)).ToString() : "";
            if (map == null || !TrySymbolCmapDivergence(raw, map, letter.Value, out var visible))
            {
                Flush();
                continue;
            }

            if (run != null && fontName == letter.FontName)
            {
                run += visible;
                box = Union(box, letter.GlyphRectangle);
            }
            else
            {
                Flush();
                run = visible;
                box = letter.GlyphRectangle;
                fontName = letter.FontName;
            }
        }

        Flush();
    }

    private static PdfRectangle Union(PdfRectangle a, PdfRectangle b) => new(
        Math.Min(a.Left, b.Left), Math.Min(a.Bottom, b.Bottom),
        Math.Max(a.Right, b.Right), Math.Max(a.Top, b.Top));

    /// <summary>
    /// Returns the symbolic (3,0) symbol-cmap code→Unicode map for
    /// <paramref name="font"/> when it is the #796 class that renders text no
    /// extractor recovers — a simple TrueType that is symbolic (FontDescriptor
    /// /Flags bit 3), carries a Microsoft-Symbol <c>(3,0)</c> cmap, AND has an
    /// <c>/Encoding</c> (which makes extraction honour WinAnsi and ignore the
    /// (3,0) glyphs, #794/#795). Returns <c>null</c> for every other font,
    /// including a (3,0) font WITHOUT <c>/Encoding</c> (which #791 already
    /// extracts correctly, so there is no redaction gap to flag). Cached per
    /// font dictionary.
    /// </summary>
    private static IReadOnlyDictionary<int, string>? ResolveSymbolDivergenceMap(
        PdfPage page,
        PdfDictionary? font,
        Dictionary<PdfDictionary, IReadOnlyDictionary<int, string>?> cache,
        HashSet<(string Font, int Page)>? unreadFonts)
    {
        if (font == null) return null;
        if (cache.TryGetValue(font, out var cached)) return cached;

        IReadOnlyDictionary<int, string>? map = null;
        try
        {
            if (font.ResolveName(page.Document, "Subtype") == "TrueType"
                && font.GetOptional("Encoding") != null
                && font.ResolveDictionary(page.Document, "FontDescriptor") is { } fd
                && (fd.ResolveInt(page.Document, "Flags", 0) & 0x4) != 0 // bit 3: Symbolic
                && fd.ResolveStream(page.Document, "FontFile2") is { } ff2)
            {
                var ttf = TrueTypeFontFile.Parse(ff2.DecodedData);
                if (ttf.HasSymbolCmap)
                {
                    var built = GlyphUnicodeDecoder.BuildSymbolCodeToUnicode(ttf);
                    if (built.Count > 0) map = built;
                }
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Neither "says the same" nor "says something else": the caller reports that it wasn't checked.
            unreadFonts?.Add((font.ResolveName(page.Document, "BaseFont") ?? "(unnamed)", page.PageNumber));
        }

        cache[font] = map;
        return map;
    }

    /// <summary>
    /// True when the (3,0) symbol-cmap decode of <paramref name="rawCodes"/>
    /// (the raw one-byte content codes) spells real text (contains a letter or
    /// digit) that DIVERGES from <paramref name="extracted"/> (what extraction
    /// yielded for the same op). Equal decodes — e.g. ASCII codes where
    /// WinAnsi(code) already equals the symbol glyph — are NOT a divergence and
    /// return false, so a recoverable font is never falsely flagged.
    /// </summary>
    private static bool TrySymbolCmapDivergence(
        string rawCodes,
        IReadOnlyDictionary<int, string> symbolMap,
        string extracted,
        out string visible)
    {
        var sb = new StringBuilder();
        bool hasRealText = false;
        foreach (var ch in rawCodes)
        {
            if (!symbolMap.TryGetValue(ch & 0xFF, out var u)) continue;
            sb.Append(u);
            foreach (var r in u)
                if (char.IsLetterOrDigit(r)) hasRealText = true;
        }

        visible = sb.ToString();
        if (!hasRealText) return false;
        return !string.Equals(visible.Trim(), (extracted ?? string.Empty).Trim(), StringComparison.Ordinal);
    }
}
