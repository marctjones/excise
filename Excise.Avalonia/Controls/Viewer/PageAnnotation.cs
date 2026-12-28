using System;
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
