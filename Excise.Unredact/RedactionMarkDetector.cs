using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Content;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>
/// #1587 — enumerates the redactions a document ADMITS to, independently of
/// whether any channel recovered what is under them.
///
/// <para><b>Why this is a separate pass and not a by-product of recovery.</b>
/// Every channel reports what it FOUND, so a report built only from channel
/// output can say "8 findings" over a document with 40 redactions and read as
/// success. Marks are the denominator. A mark with no finding is the most
/// important row in the report — it is the part of the redaction that held —
/// and it exists only if marks are counted on their own.</para>
///
/// <para><b>What counts as a mark.</b> Three things the page states outright:
/// an opaque dark filled rectangle in the content stream, a <c>/Redact</c>
/// annotation (§12.5.6.23, applied or — far more often — not), and a shape or
/// markup annotation with an opaque dark interior. A fourth kind,
/// <see cref="RedactionMarkKind.EmptiedRegion"/>, is INFERRED from a channel
/// (the width residue) rather than painted, so it is synthesised by
/// <see cref="RecoveryReportBuilder"/>, not here — this class only reads what
/// is on the page.</para>
///
/// <para><b>Gating.</b> A filled rectangle is also a table rule, a cell
/// background, a page border and a header band, so darkness alone would bury
/// the report in furniture. A fill qualifies when it is dark, larger than a
/// glyph and smaller than a substantial share of the page. That trades recall
/// for signal deliberately: a mark the geometry filter drops is not silently
/// lost, because any text under it still surfaces as an UNLINKED finding —
/// the report loses the attribution, never the leak.</para>
/// </summary>
internal static class RedactionMarkDetector
{
    /// <summary>Luminance at or below this counts as a redaction-dark fill.</summary>
    internal const double DarkLuminance = 0.45;

    /// <summary>A fill covering more of the page than this is a background, not a mark.</summary>
    private const double MaxPageAreaFraction = 0.4;

    /// <summary>
    /// Smaller than this in either dimension is a rule or a glyph-scale
    /// artefact. ⚠️ Shared with the builder's mark SYNTHESIS path since #1625 —
    /// this gate used to be honoured here and nowhere else, so a rule the
    /// detector rejected came back as a mark anyway.
    /// </summary>
    private const double MinSidePt = RecoveryGeometry.MinSidePt;

    /// <summary>Form XObjects nest, and a self-referencing one is a real corpus shape.</summary>
    private const int MaxFormDepth = 8;

    /// <summary>Scan every page.</summary>
    /// <param name="document">The document.</param>
    /// <param name="beforePage">Called with each 1-based page number, for progress and to stop by throwing.</param>
    /// <param name="onIncomplete">Told what could not be read, so that no marks there is not taken for an answer.</param>
    public static IReadOnlyList<RedactionMark> Detect(
        PdfDocument document, Action<int>? beforePage = null, Action<string>? onIncomplete = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var marks = new List<RedactionMark>();
        for (var p = 1; p <= document.PageCount; p++)
        {
            beforePage?.Invoke(p);
            marks.AddRange(DetectPage(document.GetPage(p), p, onIncomplete));
        }
        return marks;
    }

    /// <summary>Scan one page. Ids are "p{page}m{n}", stable for one report.</summary>
    public static IReadOnlyList<RedactionMark> DetectPage(PdfPage page, int pageNumber, Action<string>? onIncomplete = null)
    {
        void Unread(string what) => onIncomplete?.Invoke($"{what} on page {pageNumber} could not be read, so boxes in it were not looked for");
        ArgumentNullException.ThrowIfNull(page);
        var found = new List<(PdfRectangle Rect, RedactionMarkKind Kind, string Description)>();
        CollectContentFills(page, found, Unread);
        CollectAnnotations(page, found, Unread);

        var marks = new List<RedactionMark>(found.Count);
        var index = 0;
        foreach (var (rect, kind, description) in found)
        {
            // Two producers drawing the same box (a /Redact annotation whose
            // appearance stream also paints the fill) is one redaction, not two.
            if (marks.Any(m => m.Kind == kind && NearlySame(m.Rect, rect))) continue;
            marks.Add(new RedactionMark(
                $"p{pageNumber}m{++index}", pageNumber, rect.Normalize(), kind, description));
        }
        return marks;
    }

    private static void CollectContentFills(
        PdfPage page, List<(PdfRectangle, RedactionMarkKind, string)> found, Action<string> unread)
        => CollectFills(page, null, ContentTransform.Identity, found, unread, depth: 0);

    /// <summary>
    /// Dark fills in a content stream, in PAGE space. <paramref name="outer"/>
    /// is the transform mapping this stream's coordinates onto the page —
    /// identity for the page's own content, the composed Do CTM × /Matrix for a
    /// Form XObject.
    /// </summary>
    private static void CollectFills(
        PdfPage page,
        PdfStream? form,
        ContentTransform outer,
        List<(PdfRectangle, RedactionMarkKind, string)> found,
        Action<string> unread,
        int depth)
    {
        IReadOnlyList<ContentOperator> ops;
        try
        {
            ops = form == null
                ? page.GetContentStream().Operators
                : new ContentStreamParser(form.DecodedData, page).Parse().Operators;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Content that will not parse has no readable marks. It is not mark-free.
            unread(form == null ? "the content" : "a drawing (form XObject)");
            return;
        }

        var pageArea = Math.Max(1e-6, page.CropBox.Width * page.CropBox.Height);
        // §8.6.8: the initial fill colour IS black, and a producer that draws a
        // redaction bar without setting one is relying on exactly that.
        //
        // ⚠️ This used to start WHITE, with `fillSet` skipping any fill drawn
        // before a colour operator, on the reasoning that "a producer that never
        // sets one is not drawing a redaction". That was assumed, not measured,
        // and it is false on the most famous failed redaction there is: every
        // black bar in the Manafort breach-response filing (D.D.C. 1:17-cr-00201
        // #471, 2019-01-08) is `x y w -h re f` with no colour operator in scope,
        // and excise reported ZERO marks on a document whose bars are plainly
        // visible and whose text pdftotext reads straight out (#1617).
        //
        // What keeps the furniture out is SIZE, not the colour operator: the
        // same file's text underlines are 0.48-1.2pt tall and MinSidePt already
        // rejects them, while the bars are 13.8pt.
        // #1624: §8.4.2 q/Q save and restore the fill colour. This used to be a
        // bare local, so a colour set inside a block leaked past its Q.
        var fillState = new FillColourState();

        foreach (var op in ops)
        {
            // q/Q and every colour operator, in one place (#1624).
            if (fillState.Apply(op)) continue;

            switch (op.Name)
            {
                case "Do":
                    {
                        // #1606: a covering box drawn INSIDE a Form XObject. The
                        // page content stream holds only the Do, so without
                        // recursing the box is not a mark and the text under it
                        // reads as a redaction that held. Text inside a form is
                        // already in page.Letters (TextExtractor recurses), so
                        // finding the MARK is all that is missing.
                        if (op.Operands.Count == 0) break;
                        var xname = op.GetName(0);
                        // §8.10.1: resolve against the CURRENT form's /Resources
                        // first, then the page's. `form` is null at page level
                        // (#1666).
                        if (page.GetXObject(xname, form) is not PdfStream nested) break;
                        if (nested.ResolveName(page.Document, "Subtype") != "Form") break;
                        if (op.GraphicsTransform is not { } ctm) break;
                        CollectFormFills(page, nested, ctm, pageArea, found, unread, depth);
                        break;
                    }

                case "f":
                case "F":
                case "f*":
                case "B":
                case "B*":
                case "b":
                case "b*":
                    {
                        if (op.BoundingBox is not { } box) break;
                        var fill = fillState.Current;
                        if (!fill.IsDark(DarkLuminance)) break;
                        var r = outer.TransformBounds(box);
                        if (r.Width < MinSidePt || r.Height < MinSidePt) break;
                        if (r.Width * r.Height > MaxPageAreaFraction * pageArea) break;
                        found.Add((r,
                            depth == 0 ? RedactionMarkKind.FilledBox : RedactionMarkKind.FormXObjectBox,
                            depth == 0
                                ? $"{fill.Describe()} filled rectangle"
                                : $"{fill.Describe()} filled rectangle inside a Form XObject"));
                        break;
                    }
            }
        }
    }

    /// <summary>
    /// #1606 — recurse into a Form XObject, composing its <c>/Matrix</c>
    /// (§8.10.1) with the CTM in force at the <c>Do</c>. Bounded: forms nest,
    /// and a self-referencing form is a real corpus shape.
    /// </summary>
    private static void CollectFormFills(
        PdfPage page,
        PdfStream form,
        ContentTransform ctm,
        double pageArea,
        List<(PdfRectangle, RedactionMarkKind, string)> found,
        Action<string> unread,
        int depth)
    {
        if (depth >= MaxFormDepth) return;

        // #1050: resolved, as FormXObjectFlattener reads it; unresolved read as identity.
        var matrix = ContentTransform.FromArray(form.ResolveArray(page.Document, "Matrix"), page.Document);

        try { CollectFills(page, form, matrix.Multiply(ctm), found, unread, depth + 1); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { unread("a drawing (form XObject)"); }
    }

    private static void CollectAnnotations(
        PdfPage page, List<(PdfRectangle, RedactionMarkKind, string)> found, Action<string> unread)
    {
        IReadOnlyList<PdfAnnotation> annots;
        try { annots = page.GetAnnotations(); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { unread("the comments"); return; }

        foreach (var annot in annots)
        {
            if (annot.Subtype == PdfAnnotationSubtype.Redact)
            {
                // §12.5.6.23: /QuadPoints are the regions to redact; /Rect is
                // their bounding box. Where quads exist they are the marks —
                // one annotation over three lines is three redactions, and
                // collapsing them to the bounding box would invent a mark over
                // the text between the lines.
                var quads = annot.QuadPoints;
                if (quads is { Count: > 0 })
                {
                    foreach (var quad in quads)
                        found.Add((quad, RedactionMarkKind.RedactAnnotation,
                            "/Redact annotation quad"));
                }
                else
                {
                    found.Add((annot.Rect, RedactionMarkKind.RedactAnnotation,
                        "/Redact annotation"));
                }
                continue;
            }

            // A shape or markup annotation filled dark enough to hide text is a
            // redaction drawn the lazy way — the page content is untouched and
            // the "redaction" is a viewer-side overlay anyone can delete.
            if (annot.Subtype is not (PdfAnnotationSubtype.Square or PdfAnnotationSubtype.Circle
                or PdfAnnotationSubtype.Polygon or PdfAnnotationSubtype.Highlight))
                continue;

            var colour = annot.InteriorColor ?? annot.Color;
            if (colour is not { } c) continue;
            var rgb = new FillColour(c.R, c.G, c.B);
            if (!rgb.IsDark(DarkLuminance)) continue;
            var rect = annot.Rect.Normalize();
            if (rect.Width < MinSidePt || rect.Height < MinSidePt) continue;
            found.Add((rect, RedactionMarkKind.ShapeAnnotation,
                $"/{annot.Subtype} annotation with {rgb.Describe()} interior"));
        }
    }

    /// <summary>Same mark drawn twice: within a point on every edge.</summary>
    private static bool NearlySame(PdfRectangle a, PdfRectangle b)
    {
        var x = a.Normalize();
        var y = b.Normalize();
        return Math.Abs(x.Left - y.Left) < 1 && Math.Abs(x.Right - y.Right) < 1
            && Math.Abs(x.Bottom - y.Bottom) < 1 && Math.Abs(x.Top - y.Top) < 1;
    }
}
