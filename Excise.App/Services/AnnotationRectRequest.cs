using System;
using System.Collections.Generic;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.App.Services;

/// <summary>
/// One annotation to add in a rectangle of a page: what the user chose, kept so that redo can add it again.
/// Each kind has its own request, with only the values that kind uses.
/// </summary>
internal abstract record AnnotationRectRequest(int PageNumber, PdfRectangle Rect)
{
    /// <summary>The kind's name in the log.</summary>
    public abstract string Kind { get; }

    public abstract string SuccessMessage { get; }

    public abstract string HistoryDescription { get; }

    public abstract PdfAnnotation AddTo(PdfDocument document, string author);
}

/// <param name="PopupRect">
/// #1797: the linked /Popup's own /Rect (the draggable CARD), independent of Rect (the note's true,
/// never-moving anchor). Null defaults to Rect itself: the popup starts where the note is placed.
/// </param>
internal sealed record StickyNoteRequest(
    int PageNumber, PdfRectangle Rect, string Contents, bool Open = false, PdfRectangle? PopupRect = null)
    : AnnotationRectRequest(PageNumber, Rect)
{
    public override string Kind => "TextNote";
    public override string SuccessMessage => Strings.StickyNoteAdded;
    public override string HistoryDescription => Strings.AddStickyNote;

    public override PdfAnnotation AddTo(PdfDocument document, string author) =>
        document.AddTextAnnotation(PageNumber, Rect, Contents, author: author, open: Open, popupRect: PopupRect ?? Rect);
}

internal enum TextMarkupKind
{
    Highlight,
    Underline,
    StrikeOut,
    Squiggly
}

/// <param name="LineRects">
/// #2009: one rectangle per selected line run, written as one quad per line. Null means Rect is the single run.
/// </param>
internal sealed record TextMarkupRequest(
    TextMarkupKind Markup, int PageNumber, PdfRectangle Rect, string Contents, IReadOnlyList<PdfRectangle>? LineRects = null)
    : AnnotationRectRequest(PageNumber, Rect)
{
    public override string Kind => Markup.ToString();

    public override string SuccessMessage => Markup switch
    {
        TextMarkupKind.Highlight => Strings.HighlightAdded,
        TextMarkupKind.Underline => Strings.UnderlineAdded,
        TextMarkupKind.StrikeOut => Strings.StrikethroughAdded,
        TextMarkupKind.Squiggly => Strings.SquigglyAdded,
        _ => throw new InvalidOperationException($"Unknown text markup {Markup}.")
    };

    public override string HistoryDescription => Markup switch
    {
        TextMarkupKind.Highlight => Strings.AddHighlight,
        TextMarkupKind.Underline => Strings.AddUnderline,
        TextMarkupKind.StrikeOut => Strings.AddStrikethrough,
        TextMarkupKind.Squiggly => Strings.AddSquiggly,
        _ => throw new InvalidOperationException($"Unknown text markup {Markup}.")
    };

    public override PdfAnnotation AddTo(PdfDocument document, string author)
    {
        IReadOnlyList<PdfRectangle> lines = LineRects is { Count: > 0 } ? LineRects : [Rect];
        return Markup switch
        {
            TextMarkupKind.Highlight => document.AddHighlightAnnotation(PageNumber, lines, Contents, author),
            TextMarkupKind.Underline => document.AddUnderlineAnnotation(PageNumber, lines, Contents, author),
            TextMarkupKind.StrikeOut => document.AddStrikeOutAnnotation(PageNumber, lines, Contents, author),
            TextMarkupKind.Squiggly => document.AddSquigglyAnnotation(PageNumber, lines, Contents, author),
            _ => throw new InvalidOperationException($"Unknown text markup {Markup}.")
        };
    }
}

internal sealed record SquareRequest(int PageNumber, PdfRectangle Rect, string Contents)
    : AnnotationRectRequest(PageNumber, Rect)
{
    public override string Kind => "Square";
    public override string SuccessMessage => Strings.SquareAdded;
    public override string HistoryDescription => Strings.AddSquare;

    public override PdfAnnotation AddTo(PdfDocument document, string author) =>
        document.AddSquareAnnotation(PageNumber, Rect, Contents, author);
}

internal sealed record CircleRequest(int PageNumber, PdfRectangle Rect, string Contents)
    : AnnotationRectRequest(PageNumber, Rect)
{
    public override string Kind => "Circle";
    public override string SuccessMessage => Strings.CircleAdded;
    public override string HistoryDescription => Strings.AddCircle;

    public override PdfAnnotation AddTo(PdfDocument document, string author) =>
        document.AddCircleAnnotation(PageNumber, Rect, Contents, author);
}

/// <param name="KeepUpright">#2693: on a page with /Rotate, turn the text so that it is upright as the page is seen.</param>
internal sealed record TextBoxRequest(
    int PageNumber, PdfRectangle Rect, string Contents, double FontSize, bool KeepUpright = false)
    : AnnotationRectRequest(PageNumber, Rect)
{
    public override string Kind => "FreeText";
    public override string SuccessMessage => Strings.TextBoxAdded;
    public override string HistoryDescription => Strings.AddTextBox;

    public override PdfAnnotation AddTo(PdfDocument document, string author) => KeepUpright
        ? AddUpright(document, author)
        : document.AddFreeTextAnnotation(PageNumber, Rect, Contents, author: author, fontSize: FontSize);

    /// <summary>As <see cref="PdfSignaturePictures.AddSignaturePicture"/> does for a picture.</summary>
    private PdfAnnotation AddUpright(PdfDocument document, string author)
    {
        var rotation = document.GetPage(PageNumber).Rotation;
        var box = Rect.Normalize();
        var sideways = rotation is 90 or 270;
        var annotation = document.AddFreeTextAnnotation(
            PageNumber,
            sideways ? new PdfRectangle(box.Left, box.Bottom, box.Left + box.Height, box.Bottom + box.Width) : box,
            Contents,
            author: author,
            fontSize: FontSize);
        if (sideways)
            PdfSignaturePictures.MoveTo(annotation, box);
        PdfSignaturePictures.KeepUpright(document, annotation, rotation);
        return annotation;
    }
}

/// <param name="Name">One of <see cref="PdfAnnotationAuthoring.StandardStampNames"/>.</param>
internal sealed record StampRequest(int PageNumber, PdfRectangle Rect, string Name)
    : AnnotationRectRequest(PageNumber, Rect)
{
    public override string Kind => "Stamp";
    public override string SuccessMessage => UiText.Format(Strings.StampAdded, Name);
    public override string HistoryDescription => UiText.Format(Strings.AddStamp, Name);

    public override PdfAnnotation AddTo(PdfDocument document, string author) =>
        document.AddStampAnnotation(PageNumber, Rect, Name, contents: null, author);
}
