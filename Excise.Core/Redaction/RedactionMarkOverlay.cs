using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Draws the covering boxes a redaction leaves on the page (#2824). Search, match and rewrite
/// stay on <see cref="PdfDocumentRedactionExtensions"/>: they share one <c>PageLines</c> model,
/// so a match is the same letter run the rewrite removes. The overlay is a later, separate job —
/// it paints after the glyphs are gone and does not decide what is removed.
/// </summary>
internal static class RedactionMarkOverlay
{
    /// <summary>
    /// Append a filled black rectangle for each of <paramref name="rects"/> to the page's content stream: the standard
    /// <c>q 0 0 0 rg X Y W H re f Q</c> sequence (marked as an artifact), used as a cosmetic overlay on top of
    /// structural glyph removal. The area overloads of <see cref="PdfPageRedactionExtensions"/> draw with it too (#1834).
    /// One parse and one write of the page's content stream cover all of them, instead of one of each per rectangle
    /// (#2075); the operators appended are exactly the ones separate per-rectangle calls would append, in order. A page that
    /// leaves a scale, a clip or anything else on is closed off first (<see cref="PageContentIsolation"/>).
    /// </summary>
    internal static void AppendBlackRectangles(PdfPage page, IReadOnlyCollection<PdfRectangle> rects, (double R, double G, double B)? boxColor = null)
    {
        if (rects.Count == 0) return;
        var (r, g, b) = boxColor ?? (0.0, 0.0, 0.0);
        (r, g, b) = PdfAEdit.AllowedColor(page.Document, r, g, b);
        PdfAEdit.AfterRedactionBox(page.Document, r, g, b);
        // Tracked spans: this appends five operators, so re-serializing the
        // whole page to do it is exactly the round-trip risk #1093 removes.
        var content = page.GetContentStream(trackSourceSpans: true);
        // The rectangles are in the page's own coordinates, not in ones its content leaves behind.
        var ops = PageContentIsolation.Isolate(content.Operators).ToList();
        // #1586: marked as an ARTIFACT (§14.8.2.2). In a TAGGED document every
        // piece of content must be either tagged as real content or marked as
        // an artifact, and an untagged filled rectangle fails PDF/UA-1 clause
        // 7.1 — measured with veraPDF, which rejected an otherwise conformant
        // document purely because of this box ("Content shall be marked as
        // Artifact or tagged as real content"). A covering box is the textbook
        // artifact: it carries no meaning, and a screen reader that announced
        // it would be reading the redaction rather than the document.
        //
        // Emitted unconditionally, not only for tagged documents: marked
        // content in an untagged page is inert, and a conditional would mean
        // the box is accessible only where somebody remembered to check.
        foreach (var rect in rects)
        {
            ops.Add(new ContentOperator("BMC", new Excise.Core.Primitives.PdfObject[]
            {
                new Excise.Core.Primitives.PdfName("Artifact"),
            }));
            ops.Add(ContentOperator.SaveState());
            if (page.Document.TargetsPdfA && !PdfAEdit.HasOutputIntent(page.Document))
                ops.Add(new ContentOperator("g", new Excise.Core.Primitives.PdfObject[] { new Excise.Core.Primitives.PdfReal(r) }));
            else
                ops.Add(ContentOperator.SetFillRgb(r, g, b));
            ops.Add(ContentOperator.Rectangle(
                rect.Left, rect.Bottom, rect.Right - rect.Left, rect.Top - rect.Bottom));
            ops.Add(ContentOperator.Fill());
            ops.Add(ContentOperator.RestoreState());
            ops.Add(new ContentOperator("EMC"));
        }
        page.SetContentStream(new ContentStream(ops) { SourceBytes = content.SourceBytes, SourceArrayBoundaries = content.SourceArrayBoundaries });
    }
}
