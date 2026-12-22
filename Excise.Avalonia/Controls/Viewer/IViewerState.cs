using System;
using System.Collections.Generic;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Text;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The viewer state a view reads but does not own (#1842).
/// The viewer implements it with its own styled properties; a view never declares
/// a second <c>StyledProperty</c> for the same value, so the once-per-process class
/// handlers stay single. Members are added as the views that read them move.
/// </summary>
internal interface IViewerState
{
    PdfDocument? Document { get; }

    /// <summary>The 1-based anchor page (in continuous view, the page at the viewport top, #1650).</summary>
    int CurrentPage { get; }

    double ZoomLevel { get; }

    /// <summary>
    /// The page as shown, with the reader's own rotation (#2324): for drawing it and for mapping points
    /// and rectangles between it and the screen. Its text and annotations come from the document's page.
    /// </summary>
    PdfPage ShownPage(PdfDocument document, int pageNumber);

    /// <summary>A rectangle in a space as seen, measured on the document's own page, as one that maps through <see cref="ShownPage"/> (#2324).</summary>
    PdfPageRect FromDocumentPage(PdfPageRect rect);

    /// <summary>A rectangle measured on the shown page, for a host that knows only the document's own page (#2324).</summary>
    PdfPageRect ToDocumentPage(PdfPageRect rect);

    InteractionMode InteractionMode { get; }

    PdfViewMode ViewMode { get; }

    /// <summary>One or two pages across in the continuous view (#2313).</summary>
    PdfPageSpread PageSpread { get; }

    /// <summary>The display's device-pixel ratio, or the test override (#682).</summary>
    double RenderScaling { get; }

    ReadingOrderStrategy ReadingOrderStrategy { get; }

    WhitespaceMode WhitespaceMode { get; }

    /// <summary>Any page's form fields, for the continuous slots (#1807).</summary>
    Func<int, IReadOnlyList<PdfField>>? PageFormFieldsProvider { get; }

    // The five annotation-render flags. Read on the UI thread at the point a render
    // captures them (the "read the styled property HERE" rule of the band render).
    bool ShowAnnotations { get; }
    bool ShowCommentAnnotations { get; }
    bool ShowFieldAndLinkAnnotations { get; }
    bool RevealHiddenAnnotations { get; }
    bool HighlightFormFields { get; }
    // Not an annotation flag: the #2088 extended optional-content view, captured the same way.
    bool ShowExtendedOptionalContent { get; }

    // The host's per-page collections the single-page overlays draw (#1842 step 7).
    IEnumerable<PdfAnnotation>? Annotations { get; }
    IReadOnlyList<PdfField>? FormFields { get; }
    IEnumerable<HiddenTextHighlight>? HiddenTextHighlights { get; }
    IEnumerable<PdfTypewriterTextOperation>? TypewriterTextOperations { get; }

    // The single-page render state the viewer publishes as styled properties. The
    // single-page view is the only writer (through the viewer's own setters).
    bool IsLoading { get; }
    bool HasError { get; }
    string? ErrorMessage { get; }
}
