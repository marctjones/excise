using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>An annotation and the page it is on.</summary>
/// <param name="PageNumber">1-based.</param>
public sealed record PageAnnotation(int PageNumber, PdfAnnotation Annotation);

/// <summary>Payload for <see cref="PdfViewerControl.AnnotationMoved"/>: how far it was dragged, in PDF points.</summary>
public class AnnotationMovedEventArgs : EventArgs
{
    public AnnotationMovedEventArgs(int pageNumber, PdfAnnotation annotation, double dx, double dy)
    {
        PageNumber = pageNumber;
        Annotation = annotation;
        Dx = dx;
        Dy = dy;
    }

    public int PageNumber { get; }
    public PdfAnnotation Annotation { get; }
    public double Dx { get; }
    public double Dy { get; }
}

/// <summary>
/// Picking up what was placed on a page (#2643, #2752): with no tool active, a press on a stamp, a text
/// box or a drawing selects it and a drag moves it. A note is selected too; its card is opened and
/// moved by its own events. The host makes the change, as it does for notes.
/// </summary>
public partial class PdfViewerControl
{
    public static readonly StyledProperty<bool> IsAnnotationSelectionEnabledProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(IsAnnotationSelectionEnabled));

    /// <summary>Let the mouse select and move annotations. Off by default; the app turns it on.</summary>
    public bool IsAnnotationSelectionEnabled
    {
        get => GetValue(IsAnnotationSelectionEnabledProperty);
        set => SetValue(IsAnnotationSelectionEnabledProperty, value);
    }

    public static readonly StyledProperty<PageAnnotation?> SelectedAnnotationProperty =
        AvaloniaProperty.Register<PdfViewerControl, PageAnnotation?>(
            nameof(SelectedAnnotation), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>The selected annotation, outlined on its page, or null.</summary>
    public PageAnnotation? SelectedAnnotation
    {
        get => GetValue(SelectedAnnotationProperty);
        set => SetValue(SelectedAnnotationProperty, value);
    }

    public static readonly StyledProperty<Point?> ContextMenuPagePointProperty =
        AvaloniaProperty.Register<PdfViewerControl, Point?>(nameof(ContextMenuPagePoint));

    /// <summary>
    /// Where on <see cref="ContextMenuPageNumber"/> the menu was opened, in PDF points from the page's
    /// lower left. Null when no menu is open.
    /// </summary>
    public Point? ContextMenuPagePoint
    {
        get => GetValue(ContextMenuPagePointProperty);
        set => SetValue(ContextMenuPagePointProperty, value);
    }

    public static readonly StyledProperty<ICommand?> AnnotationMovedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(AnnotationMovedCommand));

    /// <summary>Runs when an annotation other than a note is dragged, with <see cref="AnnotationMovedEventArgs"/> as its parameter.</summary>
    public ICommand? AnnotationMovedCommand
    {
        get => GetValue(AnnotationMovedCommandProperty);
        set => SetValue(AnnotationMovedCommandProperty, value);
    }


    /// <summary>An annotation other than a note was dragged. A locked one too, so the host can say why it stays.</summary>
    public event EventHandler<AnnotationMovedEventArgs>? AnnotationMoved;
    internal Cursor MoveCursor => _annotationSelection.MoveCursor;


    /// <summary>The outline's place in this control, or null when it is hidden. For tests.</summary>
    internal Rect? SelectionOutline => _annotationSelection.SelectionOutline;


    // ── the gesture ─────────────────────────────────────────────────────────

    /// <summary>A left press with no tool: select what it is on, or nothing. True when a drag may follow.</summary>
    internal bool BeginAnnotationDrag(PointerPressedEventArgs e) => _annotationSelection.BeginAnnotationDrag(e);


    /// <summary>One thing is selected at a time, so Copy is never in doubt: the text goes.</summary>
    internal void SelectAnnotation(int pageNumber, PdfAnnotation annotation) => _annotationSelection.SelectAnnotation(pageNumber, annotation);


    /// <summary>A right-click selects what its menu acts on, but leaves selected text under it alone.</summary>
    internal void SelectForContextMenu(PointerEventArgs e) => _annotationSelection.SelectForContextMenu(e);


    /// <summary>True while an annotation is pressed or dragged, so nothing else takes the move.</summary>
    internal bool ContinueAnnotationDrag(PointerEventArgs e) => _annotationSelection.ContinueAnnotationDrag(e);


    internal bool EndAnnotationDrag(PointerEventArgs e) => _annotationSelection.EndAnnotationDrag(e);


    /// <summary>Escape puts a dragged annotation back, or else selects nothing.</summary>
    internal bool HandleAnnotationEscape(Key key) => _annotationSelection.HandleAnnotationEscape(key);


    internal bool IsOverMovableAnnotation(PointerEventArgs e) => _annotationSelection.IsOverMovableAnnotation(e);


    // ── the outline ─────────────────────────────────────────────────────────

    internal void OnSelectedAnnotationChanged(PageAnnotation? before, PageAnnotation? now) => _annotationSelection.OnSelectedAnnotationChanged(before, now);


    /// <summary>
    /// After an edit the page's annotations are read anew: take the selected one's new reading, or
    /// select nothing when it has gone. Its dictionary is what stays the same.
    /// </summary>
    internal void RefreshSelectedAnnotation() => _annotationSelection.RefreshSelectedAnnotation();

}
