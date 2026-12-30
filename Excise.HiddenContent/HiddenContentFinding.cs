using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>The heading a finding belongs under in the Hidden Content panel (#2687).</summary>
internal enum HiddenContentGroup
{
    /// <summary>Text on a page that a reader cannot see.</summary>
    Text,

    /// <summary>Pictures on a page that a reader cannot see.</summary>
    Pictures,

    /// <summary>Form fields and comments that are not shown.</summary>
    FieldsAndComments,

    /// <summary>Content in layers that are off on screen.</summary>
    Layers,

    /// <summary>Content wholly outside the part of the page that is shown.</summary>
    OutsidePage,

    /// <summary>What the file carries that belongs to no page: attachments, scripts, document details.</summary>
    InFile,
}

/// <summary>What was found, and why it does not show.</summary>
internal enum HiddenContentKind
{
    /// <summary>Text with something opaque drawn over it.</summary>
    CoveredText,

    /// <summary>Text in the colour of what is behind it.</summary>
    BackgroundColoredText,

    /// <summary>Text set to draw nothing: an invisible text mode, or fully transparent.</summary>
    InvisibleText,

    /// <summary>Text cut off by the clipping area it is drawn in.</summary>
    ClippedText,

    /// <summary>The searchable text of scanned pages. One finding for the document.</summary>
    ScanTextLayer,

    /// <summary>Searchable text of a scan at a place where its picture shows nothing.</summary>
    ScanTextOnBlank,

    /// <summary>A picture that is drawn fully transparent.</summary>
    TransparentPicture,

    /// <summary>A form field with a box that is not shown.</summary>
    HiddenField,

    /// <summary>A comment or other annotation that is not shown.</summary>
    HiddenAnnotation,

    /// <summary>Content in a layer that is off, on screen and on paper.</summary>
    LayerNotShown,

    /// <summary>Content in a layer that is off on screen and prints.</summary>
    LayerOnlyPrinted,

    /// <summary>
    /// Layer content that some other viewers show, because a form leaves a layer open or closes one it did
    /// not open: what Show Extended Layer Content reveals (#2088).
    /// </summary>
    ExtendedLayerContent,

    TextOutsidePage,
    PictureOutsidePage,
    DrawingOutsidePage,

    /// <summary>Trim marks, colour bars and the like around the page. One finding for the document.</summary>
    PrinterMarks,

    Attachment,
    Script,
    DocumentDetail,
}

/// <summary>Why a field or an annotation is not shown.</summary>
internal enum HiddenItemReason
{
    /// <summary>Not a field or an annotation.</summary>
    None,

    /// <summary>The Hidden flag: neither on screen nor on paper (ISO 32000-2 §12.5.3).</summary>
    Hidden,

    /// <summary>The NoView flag without the Print flag.</summary>
    NotOnScreen,

    /// <summary>The NoView and Print flags: shown on paper only.</summary>
    PrintOnly,

    /// <summary>Its layer is off.</summary>
    LayerOff,

    /// <summary>It lies outside the part of the page that is shown.</summary>
    OutsidePage,

    /// <summary>A field that holds a value and has no box on any page, or one without a size.</summary>
    NoBox,

    /// <summary>XFA <c>presence="hidden"</c>, on the field or a section around it.</summary>
    XfaHidden,

    /// <summary>XFA <c>presence="invisible"</c>, on the field or a section around it.</summary>
    XfaInvisible,

    /// <summary>XFA <c>presence="inactive"</c>, on the field or a section around it.</summary>
    XfaInactive,

    /// <summary>An XFA field the form's layout put on no page.</summary>
    XfaNeverPlaced,
}

/// <summary>Where a finding is.</summary>
/// <param name="PageNumber">The 1-based page.</param>
/// <param name="Area">
/// The place to outline, in PDF points from the bottom left; null when there is nothing to outline (a field
/// without a size).
/// </param>
/// <param name="Text">The words there, when they differ from place to place: the searchable text of each scanned page.</param>
internal readonly record struct HiddenContentPlace(int PageNumber, PdfRectangle? Area, string? Text = null);

/// <summary>One row of the Hidden Content panel.</summary>
internal sealed record HiddenContentFinding(HiddenContentKind Kind, string Explanation)
{
    /// <summary>One plain sentence: why this does not show.</summary>
    public string Explanation { get; init; } = Explanation;

    /// <summary>
    /// Where it is, in page order. Several when one row stands for the same thing on many pages (a layer, a
    /// scan's text, trim marks) or for a field with several hidden boxes. Empty when it belongs to no page.
    /// </summary>
    public IReadOnlyList<HiddenContentPlace> Places { get; init; } = [];

    /// <summary>The field's, layer's, attachment's or script's name; the kind of comment; null for page content.</summary>
    public string? Name { get; init; }

    /// <summary>
    /// The hidden text, field value or comment. Null when there is none, and for a password field, whose value
    /// is never read out (<see cref="IsValueWithheld"/>). Long text is cut and ends in "…".
    /// </summary>
    public string? Text { get; init; }

    /// <summary>A password field holds a value that <see cref="Text"/> leaves out.</summary>
    public bool IsValueWithheld { get; init; }

    public HiddenItemReason Reason { get; init; }

    /// <summary>Off or hidden on screen and shown on paper: a print-only field, or something in a layer that prints.</summary>
    public bool IsForPaper { get; init; }

    /// <summary>It is part of the document's XFA form, not of its pages.</summary>
    public bool IsInXfa { get; init; }

    /// <summary>
    /// The annotations this is about, and the field when it has no box: dictionaries of the scanned document,
    /// by which <see cref="HiddenContentCleaner"/> takes them out. Empty for everything else.
    /// </summary>
    internal IReadOnlyList<PdfDictionary> Objects { get; init; } = [];

    public int? PageNumber => Places.Count > 0 ? Places[0].PageNumber : null;

    public PdfRectangle? Area => Places.Count > 0 ? Places[0].Area : null;

    public HiddenContentGroup Group => Kind switch
    {
        HiddenContentKind.TransparentPicture => HiddenContentGroup.Pictures,
        HiddenContentKind.HiddenField or HiddenContentKind.HiddenAnnotation => HiddenContentGroup.FieldsAndComments,
        HiddenContentKind.LayerNotShown or HiddenContentKind.LayerOnlyPrinted
            or HiddenContentKind.ExtendedLayerContent => HiddenContentGroup.Layers,
        HiddenContentKind.TextOutsidePage or HiddenContentKind.PictureOutsidePage
            or HiddenContentKind.DrawingOutsidePage or HiddenContentKind.PrinterMarks => HiddenContentGroup.OutsidePage,
        HiddenContentKind.Attachment or HiddenContentKind.Script or HiddenContentKind.DocumentDetail => HiddenContentGroup.InFile,
        _ => HiddenContentGroup.Text,
    };
}

/// <summary>What <see cref="HiddenContentScanner.Scan"/> found.</summary>
/// <param name="Findings">By <see cref="HiddenContentGroup"/>, then page.</param>
/// <param name="PagesNotFullyChecked">
/// Pages with content that could not be read, so "nothing found" is not true of them. Text inside pictures is
/// never checked, on any page.
/// </param>
/// <param name="IsFileFullyChecked">False when the attachments, scripts or details of a damaged file could not all be read.</param>
/// <param name="PagesWithUncheckedDrawing">
/// Pages that draw text in a tiling pattern, a soft mask or a Type 3 font. That text was not checked (#2740).
/// </param>
internal sealed record HiddenContentReport(
    IReadOnlyList<HiddenContentFinding> Findings, IReadOnlyList<int> PagesNotFullyChecked, bool IsFileFullyChecked,
    IReadOnlyList<int>? PagesWithUncheckedDrawing = null)
{
    public IReadOnlyList<int> UncheckedDrawing => PagesWithUncheckedDrawing ?? [];
}

/// <summary>How far a scan has come. A cleaning counts every page three times: it checks, removes and checks again.</summary>
internal readonly record struct HiddenContentProgress(int PagesDone, int PageCount);
