using System.Runtime.CompilerServices;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Removes sensitive text from the structure tree of a tagged PDF (issue #636).
/// </summary>
/// <remarks>
/// Glyph removal rewrites the content stream, but a tagged PDF holds the same
/// text in carriers the content stream knows nothing about:
///
///   /ActualText — the real text a marked-content span represents
///   /Alt        — the alternate description of a figure
///   /E          — the expansion of an abbreviation
///
/// Acrobat, screen readers, and every tag-aware extractor read all three. Left
/// alone, they spell out the redacted name in a document whose glyphs are
/// perfectly gone — and text extraction, which reads only the content stream,
/// reports the file clean. That combination (a real leak plus a green test) is
/// why this runs as part of redaction rather than as an optional sanitize step.
///
/// Two passes, deliberately overlapping:
///
///  1. <b>Structural.</b> Map the redacted region to the /MCID marked-content
///     ids whose content it covers, then scrub the carriers on struct elements
///     that own those ids. This is the precise, correct removal.
///
///  2. <b>Content-matching.</b> Scrub any carrier on this page that still spells
///     out text we just removed. This catches what pass 1 structurally cannot:
///     a Figure whose /Alt describes the redacted content but which carries no
///     MCID of its own, and any element whose /Pg we can resolve but whose
///     marked-content mapping is absent or malformed.
///
/// Pass 2 exists because redaction must fail closed. A carrier we cannot prove
/// is unrelated is a carrier we remove.
///
/// What this deliberately does NOT do is strip the structure tree. Removing the
/// tags would satisfy every leak assertion while destroying the document's
/// accessibility for whoever receives it (#631). Only the offending entries go.
/// </remarks>
internal static class StructureTreeRedactionScrubber
{
    /// <summary>
    /// Text carriers on a STRUCTURE ELEMENT (§14.7.2 Table 355), in scrub
    /// order. <c>/T</c> is the element's human-readable title — "Section
    /// Quillfeather" — and #1583 measured it surviving a redaction that
    /// cleared <c>/ActualText</c>, <c>/Alt</c> and <c>/E</c> around it. It is
    /// shown in Acrobat's tag tree and read by assistive technology, so it is
    /// a carrier in exactly the sense #636 was filed for.
    /// </summary>
    internal static readonly string[] StructureElementTextCarriers =
        { "ActualText", "Alt", "E", "T" };

    /// <summary>
    /// Shortest removed run we will content-match on. One- and two-character
    /// fragments ("a", "of") match almost any alternate description and would
    /// turn pass 2 into "delete the structure tree".
    /// </summary>
    internal const int MinMatchLength = 3;

    /// <summary>
    /// Scrub structure-tree text carriers covering <paramref name="area"/>.
    /// Must be called BEFORE the content stream is rewritten, while the page's
    /// original operators and letters still describe what is being removed.
    /// </summary>
    /// <returns>True if any carrier was removed.</returns>
    public static bool ScrubArea(PdfPage page, PdfRectangle area) => ScrubAreas(page, [area]);

    /// <summary>
    /// <see cref="ScrubArea"/> for every area at once. The tree is walked once for all of them:
    /// a tagged document can hold tens of thousands of elements, and a walk per area took most
    /// of the redaction's time.
    /// </summary>
    public static bool ScrubAreas(PdfPage page, IReadOnlyList<PdfRectangle> areas)
    {
        var doc = page.Document;

        var root = doc.Catalog.ResolveDictionary(doc, "StructTreeRoot");
        if (root == null) return false;   // untagged document: nothing to scrub

        var affectedMcids = new HashSet<int>();
        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var area in areas)
        {
            affectedMcids.UnionWith(CollectAffectedMcids(page, area));
            removed.UnionWith(CollectRemovedText(page, area));
        }
        return Scrub(page, root, affectedMcids, removed.ToList());
    }

    /// <summary>Scrub the elements that own the marked content <paramref name="mcids"/> of this page.</summary>
    internal static bool ScrubContent(PdfPage page, HashSet<int> mcids) =>
        page.Document.Catalog.ResolveDictionary(page.Document, "StructTreeRoot") is { } root
        && Scrub(page, root, mcids, []);

    private static bool Scrub(PdfPage page, PdfDictionary root, HashSet<int> affectedMcids, IReadOnlyList<string> removedText)
    {
        if (affectedMcids.Count == 0 && removedText.Count == 0)
            return false;

        var doc = page.Document;
        // Struct elements point at their page by reference (/Pg).
        var pageRef = doc.GetPageReference(page.PageNumber);

        var changed = false;
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        Walk(doc, root.GetOptional("K"), pageRef, affectedMcids, removedText, visited, ref changed);
        // #2659: an element can be left out of /K and still be saved, from the parent tree or the ID tree.
        foreach (var elem in RedactionFeatureStripper.ReachableDictionaries(doc)
                     .Where(d => d.ResolveName(doc, "Type") == "StructElem" && !visited.Contains(d)))
            Walk(doc, elem, pageRef, affectedMcids, removedText, visited, ref changed);
        return changed;
    }

    private static void Walk(
        PdfDocument doc,
        PdfObject? node,
        PdfReference? pageRef,
        HashSet<int> affectedMcids,
        IReadOnlyList<string> removedText,
        HashSet<PdfObject> visited,
        ref bool changed)
    {
        // #2647: a worklist, since /K can nest as deep as the file is long, and an array can hold itself.
        var pending = new Stack<PdfObject?>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            switch (doc.Resolve(pending.Pop() ?? PdfNull.Instance))
            {
                case PdfArray array when visited.Add(array):
                    foreach (var item in array) pending.Push(item);
                    break;
                case PdfDictionary elem when visited.Add(elem):
                    if (ScrubElement(doc, elem, pageRef, affectedMcids, removedText))
                        changed = true;
                    pending.Push(elem.GetOptional("K"));
                    break;
            }
        }
    }

    private static bool ScrubElement(
        PdfDocument doc,
        PdfDictionary elem,
        PdfReference? pageRef,
        HashSet<int> affectedMcids,
        IReadOnlyList<string> removedText)
    {
        var carriers = StructureElementTextCarriers.Where(elem.ContainsKey).ToList();
        if (carriers.Count == 0) return false;

        // Only touch elements belonging to the page we are redacting. An element
        // with no /Pg is ambiguous; we fall through to content-matching rather
        // than assume it is safe.
        // Its marked-content references can each name a page of their own (Table 357).
        var elemPage = elem.GetOptional("Pg") as PdfReference;
        var items = CollectMcids(doc, elem.GetOptional("K"))
            .Where(i => (i.Page ?? elemPage) is not { } on || pageRef == null || on.Equals(pageRef)).ToList();
        if (pageRef != null && elemPage != null && !elemPage.Equals(pageRef) && items.Count == 0)
            return false;

        // Pass 1 — structural: does this element own a redacted MCID?
        var structural = items.Exists(i => affectedMcids.Contains(i.Mcid));

        var changed = false;
        foreach (var carrier in carriers)
        {
            // Resolve first: /ActualText, /Alt and /E may be stored as indirect
            // string objects, and GetDirectStringOrNull returns null on those, walking
            // past the carrier (#1155 — the same indirect-ref gap that let a
            // bookmark title survive in PdfDocumentSanitizer).
            var value = (doc.Resolve(elem.GetOptional(carrier) ?? PdfNull.Instance) as PdfString)?.Value;
            if (value == null) continue;

            // Pass 2 — content-matching: does the carrier still spell out
            // something we just removed from the glyphs, in the fold the page
            // matcher reads it in (#1880)?
            if (structural || TermMatch.Holds(value, removedText, MatchRules.Literal))
            {
                elem.Remove(carrier);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// The /MCID values whose marked content intersects the redaction area.
    /// Every span enclosing an operator in the area is implicated: nested spans
    /// all describe the content we are about to delete.
    /// </summary>
    /// <remarks>
    /// The <c>/MCID</c> sits in the span's property list, inline or reached by
    /// name through the page's <c>/Properties</c> (§14.6.2, #1849).
    /// </remarks>
    private static HashSet<int> CollectAffectedMcids(PdfPage page, PdfRectangle area)
    {
        var doc = page.Document;
        var properties = MarkedContentCarrierScrubber.PagePropertyLists(page);
        var affected = new HashSet<int>();
        foreach (var op in page.GetContentStream().Operators)
        {
            if (op.BoundingBox is not { } box || !box.IntersectsWith(area)) continue;
            foreach (var span in op.EnclosingSpans)
                if (MarkedContentCarrierScrubber.PropertyList(span, doc, properties)?.GetOptional("MCID") is { } mcid
                    && doc.Resolve(mcid) is PdfInteger id)
                    affected.Add((int)id.Value);
        }
        return affected;
    }

    /// <summary>The marked-content ids an element's <c>/K</c> names, each with the page its reference gives, if any (§14.7.5.2).</summary>
    private static IEnumerable<(int Mcid, PdfReference? Page)> CollectMcids(PdfDocument doc, PdfObject? k)
    {
        // #2659: one item can stand alone, without an array around it.
        var resolved = doc.Resolve(k ?? PdfNull.Instance);
        foreach (var item in resolved as IEnumerable<PdfObject> ?? [resolved])
        {
            switch (doc.Resolve(item))
            {
                case PdfInteger direct:
                    yield return ((int)direct.Value, null);
                    break;
                case PdfDictionary mcr when mcr.ResolveName(doc, "Type") is "MCR" or null
                                            && doc.Resolve(mcr.GetOptional("MCID") ?? PdfNull.Instance) is PdfInteger id:
                    yield return ((int)id.Value, mcr.GetOptional("Pg") as PdfReference);
                    break;
            }
        }
    }

    /// <summary>
    /// The words whose glyphs the redaction is about to delete, at least
    /// <see cref="MinMatchLength"/> long. Read from the page's own letters, so
    /// it reflects what will actually be removed rather than what the caller
    /// intended.
    /// </summary>
    internal static IReadOnlyList<string> CollectRemovedText(PdfPage page, PdfRectangle area)
    {
        var removed = new HashSet<string>(StringComparer.Ordinal);

        foreach (var word in page.GetWords().Concat(OtherReadings.GetValue(page.Letters, ReadOtherwise)))
        {
            if (!word.BoundingBox.IntersectsWith(area)) continue;
            if (string.IsNullOrWhiteSpace(word.Text) || word.Text.Length < MinMatchLength) continue;
            removed.Add(word.Text);
        }

        return removed.ToList();
    }

    // Kept with the letters they were read from, because a page is asked once for every area: a word that a book has
    // thousands of times. When the page changes, it gets new letters.
    private static readonly ConditionalWeakTable<IReadOnlyList<Letter>, List<Word>> OtherReadings = [];

    /// <summary>The words of a page read in other ways than <see cref="PdfPage.GetWords()"/>.</summary>
    /// <remarks>
    /// #2607: both readings. The words are what /ActualText says; the glyphs may say something else, and a carrier may
    /// restate either. And the words cut at a fixed distance besides: a carrier can hold text the way another program
    /// cut it, so one that spells either is removed.
    /// </remarks>
    private static List<Word> ReadOtherwise(IReadOnlyList<Letter> letters) =>
        [.. TextExtractor.BuildWords(letters), .. WordsByDistance(ActualTextReading.Read(letters)), .. WordsByDistance(letters)];

    private static IReadOnlyList<Word> WordsByDistance(IReadOnlyList<Letter> letters)
    {
        const double wordGap = 3, lineGap = 5; // points
        letters = OverprintedGlyphs.Representatives(letters);
        var startsWord = new bool[letters.Count];
        for (var i = 1; i < letters.Count; i++)
        {
            var ((before, baselineBefore), (box, baseline)) = (LetterGeometry.LineFrame(letters[i - 1]), LetterGeometry.LineFrame(letters[i]));
            startsWord[i] = LetterGeometry.DirectionChanges(letters[i - 1], letters[i]) || Math.Abs(baseline - baselineBefore) > lineGap
                || box.Left - before.Right > wordGap
                || LetterGeometry.RightToLeftGap(letters, i) > LetterGeometry.WordGapEmFraction * LetterGeometry.EmSize(letters[i]);
        }
        return ExtractedWords.Group(letters, startsWord);
    }
}
