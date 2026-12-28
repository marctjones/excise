using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Avalonia.Controls;

/// <summary>Annotation and sticky-note hit-testing and hover on the viewer.</summary>
internal sealed class ViewerAnnotationPointer
{
    private readonly PdfViewerControl _viewer;
    private readonly ViewerPointerMapping _mapping;
    internal ViewerAnnotationPointer(PdfViewerControl viewer, ViewerPointerMapping mapping)
    {
        _viewer = viewer;
        _mapping = mapping;
    }



    /// <summary>
    /// The annotation under the pointer whose <c>/Contents</c> is worth showing
    /// (#1074), or null.
    ///
    /// <para><b>Links deliberately do not participate.</b> A Link IS an
    /// annotation, but it already has its own hover affordance — Hand cursor
    /// plus the target in the status bar (#625) — and showing both would put
    /// two competing strings in one status line. Link wins; see
    /// <see cref="UpdateAnnotationHoverState"/>'s caller.</para>
    /// </summary>
    internal PdfAnnotation? HitTestAnnotationForEvent(PointerEventArgs e)
    {
        if (!_mapping.TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY))
            return null;

        var annots = _viewer.PageCaches.Annotations(pageNumber);
        if (annots.Count == 0) return null;

        // Topmost first: /Annots is painted in array order, so the LAST entry
        // is the one on top and therefore the one a click would reach.
        for (var i = annots.Count - 1; i >= 0; i--)
        {
            var a = annots[i];
            if (a.Subtype == PdfAnnotationSubtype.Link || a.IsThreadedReply) continue;
            if (a.Flags.HasFlag(PdfAnnotationFlags.Hidden)) continue;
            if (a.Flags.HasFlag(PdfAnnotationFlags.NoView)) continue;
            if (!IsCategoryShown(a)) continue;
            if (a.IsReadOnly) continue; // #2508: ReadOnly shows no hover text
            if (string.IsNullOrWhiteSpace(a.Contents) && string.IsNullOrWhiteSpace(a.Author))
                continue;

            if (ContainsPoint(a, pageNumber, pdfX, pdfY)) return a;
        }
        return null;
    }



    /// <summary>
    /// The topmost annotation a right-click can act on (#1815): unlike <see cref="HitTestAnnotationForEvent"/>
    /// it does not require text worth hovering, since a highlight or an ink stroke has none, but it skips
    /// what a right-click must not delete: links, popups (they go with their note), form fields and hidden
    /// annotations.
    /// </summary>
    internal PdfAnnotation? HitTestAnnotationForContextMenu(PointerEventArgs e) =>
        _mapping.TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY)
            ? ContextMenuAnnotationAt(pageNumber, pdfX, pdfY)
            : null;



    internal PdfAnnotation? ContextMenuAnnotationAt(int pageNumber, double pdfX, double pdfY)
    {
        var annots = _viewer.PageCaches.Annotations(pageNumber);
        for (var i = annots.Count - 1; i >= 0; i--)
        {
            var a = annots[i];
            if (a.Subtype is PdfAnnotationSubtype.Link or PdfAnnotationSubtype.Popup or PdfAnnotationSubtype.Widget) continue;
            if (a.IsThreadedReply) continue; // #2372: drawn in its thread, not on the page
            if (a.Flags.HasFlag(PdfAnnotationFlags.Hidden) || a.Flags.HasFlag(PdfAnnotationFlags.NoView)) continue;
            if (!IsCategoryShown(a)) continue;
            if (a.IsReadOnly) continue; // #2508: ReadOnly does not respond to clicks
            if (ContainsPoint(a, pageNumber, pdfX, pdfY)) return a;
        }
        return null;
    }



    /// <summary>
    /// Click-to-reopen hit test (#1788) — deliberately narrower than
    /// <see cref="HitTestAnnotationForEvent"/>: only /Text (a Popup itself
    /// carries no /Contents/T and never lands here; every other subtype has
    /// no click-to-edit affordance yet). No blank-contents/author gate either
    /// — <c>AddTextAnnotation</c> already refuses empty /Contents, so every
    /// note reaching this hit test has something to show.
    /// </summary>
    internal PdfAnnotation? HitTestStickyNoteForEvent(PointerEventArgs e, out int pageNumber)
    {
        pageNumber = 0;
        if (!_mapping.TryMapPointerToContent(e, out var mappedPage, out var pdfX, out var pdfY))
            return null;
        pageNumber = mappedPage;
        return StickyNoteAt(mappedPage, pdfX, pdfY);
    }



    internal PdfAnnotation? StickyNoteAt(int pageNumber, double pdfX, double pdfY)
    {
        var annots = _viewer.PageCaches.Annotations(pageNumber);
        for (var i = annots.Count - 1; i >= 0; i--)
        {
            var a = annots[i];
            if (a.Subtype != PdfAnnotationSubtype.Text || a.IsThreadedReply) continue;
            if (a.Flags.HasFlag(PdfAnnotationFlags.Hidden)) continue;
            if (a.Flags.HasFlag(PdfAnnotationFlags.NoView)) continue;
            if (!IsCategoryShown(a)) continue;
            if (a.IsReadOnly) continue; // #2508: a ReadOnly note neither opens nor moves
            if (ContainsPoint(a, pageNumber, pdfX, pdfY)) return a;
        }
        return null;
    }



    /// <summary>
    /// Whether (<paramref name="x"/>, <paramref name="y"/>) on page <paramref name="pageNumber"/>
    /// is on the annotation as drawn: <see cref="PdfAnnotation.DisplayBox"/>, the box the
    /// renderer draws it in. A note is its fixed-size icon whatever its /Rect (§12.5.6.4), and
    /// NoZoom and NoRotate appearances keep their on-screen size and stay upright (#2505), so
    /// the box depends on the page's /Rotate and the zoom, exactly as the drawing does.
    /// </summary>
    internal bool ContainsPoint(PdfAnnotation a, int pageNumber, double x, double y)
    {
        var rotation = _viewer.Document is { } doc && pageNumber >= 1 && pageNumber <= doc.PageCount
            ? _viewer.ShownPage(doc, pageNumber).Rotation
            : 0;
        var r = a.DisplayBox(rotation, _viewer.ZoomLevel).Normalize();
        return x >= r.Left && x <= r.Right && y >= r.Bottom && y <= r.Top;
    }



    /// <summary>
    /// Whether the page is drawing annotations of this kind. One the user has hidden shows no
    /// hover text or lock and takes no click.
    /// </summary>
    internal bool IsCategoryShown(PdfAnnotation a) =>
        _viewer.ShowAnnotations && (a.Subtype is PdfAnnotationSubtype.Widget or PdfAnnotationSubtype.Link
            ? _viewer.ShowFieldAndLinkAnnotations
            : _viewer.ShowCommentAnnotations);



    private PdfAnnotation? _lastHoveredAnnotation;


    internal void ForgetHoveredAnnotation() => _lastHoveredAnnotation = null;



    /// <summary>
    /// Raise <see cref="AnnotationHovered"/> on genuine enter/exit, mirroring
    /// <see cref="ViewerLinkPointer.UpdateLinkHoverState"/>'s reference-compare so it is a no-op
    /// while the pointer sits inside the same annotation.
    /// </summary>
    internal void UpdateAnnotationHoverState(PdfAnnotation? annot, int pageNumber = 0)
    {
        if (ReferenceEquals(annot, _lastHoveredAnnotation)) return;
        var previous = _lastHoveredAnnotation;
        _lastHoveredAnnotation = annot;

        _viewer.RaiseAnnotationHovered(
            new AnnotationHoveredEventArgs(annot == null ? null : DescribeAnnotation(annot)));

        // #2455: a note's icon, for a host that opens notes on hover.
        if (annot?.Subtype == PdfAnnotationSubtype.Text && pageNumber > 0)
            _viewer.RaiseStickyNoteHovered( new StickyNoteHoveredEventArgs(pageNumber, annot.Rect));
        else if (previous?.Subtype == PdfAnnotationSubtype.Text)
            _viewer.RaiseStickyNoteHovered( new StickyNoteHoveredEventArgs(0, null));
    }



    /// <summary>
    /// One line: author, then the note. Truncated, because /Contents has no
    /// length limit and a status bar does.
    /// </summary>
    internal static string? DescribeAnnotation(PdfAnnotation annot)
    {
        const int maxContents = 200;

        // #2478: a form field's /T is its internal name, not an author, and the
        // field's own tooltip already describes it; say nothing in the status bar.
        if (annot.Subtype == PdfAnnotationSubtype.Widget)
            return null;

        // Collapse newlines: a multi-line note must not break the status line.
        var contents = (annot.Contents ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (contents.Length > maxContents)
            contents = contents[..maxContents] + "…";

        // #1205: the AUTHOR is an identity claim made by the document, shown in
        // the status bar next to the note's prose. Escape it so an embedded bidi
        // control cannot make one person's comment appear to be another's. The
        // note body above stays prose and is left alone beyond newline
        // collapsing, per the issue's "preserve ordinary PDF prose" rule.
        var author = Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(
            (annot.Author ?? "").Trim());
        var subtype = annot.Subtype.ToString();

        if (author.Length > 0 && contents.Length > 0) return $"{subtype} — {author}: {contents}";
        if (contents.Length > 0) return $"{subtype} — {contents}";
        if (author.Length > 0) return $"{subtype} — {author}";
        return subtype;
    }
}
