using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Annotation subtypes defined in ISO 32000-2:2020 §12.5.6.
/// </summary>
public enum PdfAnnotationSubtype
{
    Unknown,
    Text,           // Sticky-note comment (§12.5.6.4)
    Link,           // Internal or URI link (§12.5.6.5)
    FreeText,       // Text directly on the page (§12.5.6.6)
    Line,           // Straight line (§12.5.6.7)
    Square,         // Rectangle shape (§12.5.6.8)
    Circle,         // Ellipse shape (§12.5.6.8)
    Polygon,        // Closed polygon (§12.5.6.9)
    PolyLine,       // Open polygon (§12.5.6.9)
    Highlight,      // Yellow-highlight text markup (§12.5.6.10)
    Underline,      // Underline text markup (§12.5.6.10)
    Squiggly,       // Squiggly underline markup (§12.5.6.10)
    StrikeOut,      // Strikethrough markup (§12.5.6.10)
    Stamp,          // Rubber-stamp (§12.5.6.12)
    Caret,          // Caret insertion (§12.5.6.11)
    Ink,            // Freehand drawing (§12.5.6.13)
    Popup,          // Pop-up comment window (§12.5.6.14)
    FileAttachment, // Attached file (§12.5.6.15)
    Sound,          // Sound (§12.5.6.16)
    Movie,          // Movie (§12.5.6.17)
    Widget,         // Form field (§12.5.6.19)
    Screen,         // Media (§12.5.6.18)
    Watermark,      // Fixed watermark (§12.5.6.22)
    Redact          // Redaction annotation (§12.5.6.23)
}

/// <summary>
/// Annotation flags defined in ISO 32000-2:2020 §12.5.3 table 165.
/// </summary>
[Flags]
public enum PdfAnnotationFlags
{
    None = 0,
    Invisible = 1,
    Hidden = 2,
    Print = 4,
    NoZoom = 8,
    NoRotate = 16,
    NoView = 32,
    ReadOnly = 64,
    Locked = 128,
    ToggleNoView = 256,
    LockedContents = 512
}

/// <summary>
/// A PDF annotation read from a page's /Annots array.
/// Covers the common properties from §12.5.2 plus subtype-specific ones.
/// </summary>
public sealed class PdfAnnotation
{
    // ── Common properties (§12.5.2 Table 164) ────────────────────────────────

    /// <summary>Annotation subtype (e.g. Highlight, Link, Widget).</summary>
    public PdfAnnotationSubtype Subtype { get; }

    /// <summary>Bounding rectangle in PDF points (Y-up).</summary>
    public PdfRectangle Rect { get; }

    /// <summary>
    /// #1797: the linked <c>/Popup</c> annotation's OWN <c>/Rect</c>
    /// (§12.5.6.14, Table 183) — independent of this annotation's own
    /// <see cref="Rect"/> by spec design. For a <c>/Text</c> (sticky note)
    /// annotation, <see cref="Rect"/> is the note's true anchor location and
    /// never moves once placed; <see cref="PopupRect"/> is where its open
    /// window/card is displayed, and IS meant to be repositioned freely —
    /// dragging the card must write here, never to <see cref="Rect"/>. Null
    /// when this annotation has no linked <c>/Popup</c>, or is itself one.
    /// </summary>
    public PdfRectangle? PopupRect { get; }

    /// <summary>Tooltip / body text (/Contents).</summary>
    public string? Contents { get; }

    /// <summary>Author or annotation title (/T).</summary>
    public string? Author { get; }

    /// <summary>Last-modification date (/M).</summary>
    public DateTimeOffset? ModDate { get; }

    /// <summary>Creation date (/CreationDate) — markup annotations only.</summary>
    public DateTimeOffset? CreationDate { get; }

    /// <summary>Annotation colour (/C — first three components as R,G,B 0-1).</summary>
    public (double R, double G, double B)? Color { get; }

    /// <summary>
    /// <c>/IC</c> — the INTERIOR colour, §12.5.6.8 Table 178: the fill for a
    /// Square, Circle, Line ending, Polygon or PolyLine. Distinct from
    /// <see cref="Color"/>, which is the border. Null when absent, and also
    /// null for an empty array, which the spec uses to mean "no interior
    /// colour" rather than black (#1055).
    /// </summary>
    public (double R, double G, double B)? InteriorColor { get; }

    /// <summary>
    /// Edge length, in PDF points, of the marker a /Text annotation draws.
    ///
    /// <para>§12.5.6.4: a Text annotation's icon is a FIXED size regardless of
    /// its /Rect, so producers legitimately write a degenerate one and mean it
    /// — veraPDF 6-3-3-t01-pass-a.pdf has <c>/Rect [50 110 50 110]</c>, zero by
    /// zero, and mutool, pdftocairo and Ghostscript all place a ~16-18pt icon
    /// at that point.</para>
    ///
    /// <para>It lives here rather than in the renderer because the RENDERER and
    /// the VIEWER'S HIT-TEST must agree on it. If they drift, a sticky note
    /// draws an icon the user can see and can never hover — invisible
    /// interactivity, on the one subtype where the icon is all there is.</para>
    /// </summary>
    public const double TextIconSize = 17.0;

    /// <summary>
    /// Whether this annotation's appearance keeps its size when the page is magnified
    /// (NoZoom, ISO 32000-2 §12.5.3 Table 167). §12.5.6.4: a Text annotation behaves as if it
    /// were set, whatever /F says.
    /// </summary>
    public bool IsNoZoom => Subtype == PdfAnnotationSubtype.Text || Flags.HasFlag(PdfAnnotationFlags.NoZoom);

    /// <summary>
    /// Whether this annotation's appearance stays upright on a rotated page (NoRotate,
    /// §12.5.3 Table 167); always for a Text annotation (§12.5.6.4).
    /// </summary>
    public bool IsNoRotate => Subtype == PdfAnnotationSubtype.Text || Flags.HasFlag(PdfAnnotationFlags.NoRotate);

    /// <summary>
    /// Where this annotation's appearance lies on the page, in default user space, when it is
    /// drawn with a page <paramref name="pageRotation"/> (0, 90, 180 or 270) at
    /// <paramref name="magnification"/> (1 = 100 %; null when there is none, as in print or
    /// export). NoZoom and NoRotate keep the appearance's on-screen size and orientation, pivoting
    /// on the /Rect's upper-left corner (§12.5.3); a Text annotation's icon is
    /// <see cref="TextIconSize"/> square at that corner. The renderer draws there and the
    /// viewer's hit test uses it, so the two cannot drift.
    /// </summary>
    public PdfRectangle DisplayBox(int pageRotation, double? magnification)
    {
        var r = Rect.Normalize();
        double w = r.Width, h = r.Height;
        if (Subtype == PdfAnnotationSubtype.Text)
            w = h = TextIconSize;
        if (!IsNoZoom && !IsNoRotate && Subtype != PdfAnnotationSubtype.Text)
            return r;

        var scale = IsNoZoom && magnification is > 0 ? 1 / magnification.Value : 1;
        w *= scale;
        h *= scale;
        double left = r.Left, top = r.Top;
        var rotation = IsNoRotate ? ((pageRotation % 360) + 360) % 360 : 0;
        // On screen the box runs right by w and down by h from the corner; in page space
        // "right" and "down" depend on /Rotate (the page turns clockwise for display).
        return rotation switch
        {
            90 => new PdfRectangle(left, top, left + h, top + w),
            180 => new PdfRectangle(left - w, top, left, top + h),
            270 => new PdfRectangle(left - h, top - w, left, top),
            _ => new PdfRectangle(left, top - h, left + w, top),
        };
    }

    /// <summary>Annotation flags (/F).</summary>
    public PdfAnnotationFlags Flags { get; }

    /// <summary>Annotation name/identifier (/NM).</summary>
    public string? Name { get; }

    /// <summary>
    /// A reply to another annotation: <c>/IRT</c> names one and <c>/RT</c> is R, the default
    /// (§12.5.6.2 Table 172).
    /// </summary>
    public bool IsReply { get; internal init; }

    /// <summary>
    /// A note that is a reply. Table 172: replies are not displayed individually but together, as
    /// a thread, so it has no icon on the page; the comments pane shows it (#2372).
    /// </summary>
    public bool IsThreadedReply => IsReply && Subtype == PdfAnnotationSubtype.Text;

    // ── Text-markup specific (§12.5.6.10 — Highlight/Underline/Squiggly/StrikeOut) ──

    /// <summary>
    /// Quad points defining the marked region (/QuadPoints).
    /// Each group of 4 PdfPoints forms one quadrilateral (8 numbers per rect).
    /// </summary>
    public IReadOnlyList<PdfRectangle>? QuadPoints { get; }

    // ── Link-specific (§12.5.6.5) ────────────────────────────────────────────

    /// <summary>1-based destination page for internal links (null for external/URI).</summary>
    public int? DestinationPage { get; }

    /// <summary>URI string for external links.</summary>
    public string? Uri { get; }

    // ── Text (sticky note) specific (§12.5.6.4) ──────────────────────────────

    /// <summary>Whether the pop-up window is initially open (/Open).</summary>
    public bool IsOpen { get; }

    /// <summary>
    /// The <c>/Name</c> entry. Its meaning depends on the subtype, and the old
    /// summary here named only the first case:
    ///   * <b>Text</b> (sticky note) — the icon, e.g. "Note", "Comment" (§12.5.6.4)
    ///   * <b>Stamp</b> — the STAMP NAME, e.g. "Confidential", "Draft" (§12.5.6.12)
    /// Not to be confused with <see cref="Name"/>, which is <c>/NM</c>, the
    /// annotation's unique identifier.
    /// </summary>
    public string? IconName { get; }

    // ── Line-specific (§12.5.6.7) ────────────────────────────────────────────

    /// <summary>Endpoints (x1, y1, x2, y2) for Line annotations (/L).</summary>
    public (double X1, double Y1, double X2, double Y2)? LineEndpoints { get; }

    /// <summary>
    /// Line endings (/LE) — the ornament at each end of a Line or PolyLine, e.g.
    /// <c>(None, ClosedArrow)</c> for an arrow (§12.5.6.7, Table 176).
    ///
    /// An ARROW IS NOT A DISTINCT SUBTYPE: it is a Line carrying these. Until
    /// this was readable, excise could author an arrow and had no way to
    /// observe that it had — so a command wired to draw arrows but calling the
    /// plain-line path was indistinguishable from a working one (#934 E).
    /// </summary>
    public (string Start, string End)? LineEndings { get; }

    // ── Polygon / PolyLine specific (§12.5.6.9) ──────────────────────────────

    /// <summary>Vertex points for Polygon and PolyLine annotations (/Vertices).</summary>
    public IReadOnlyList<(double X, double Y)>? Vertices { get; }

    // ── Ink specific (§12.5.6.13) ────────────────────────────────────────────

    /// <summary>
    /// Ink strokes (/InkList): one inner list per stroke, each a sequence of
    /// (x,y) coordinates the user drew. Multiple strokes per Ink annot for
    /// pen-up / pen-down events.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<(double X, double Y)>>? InkStrokes { get; }

    // ── FileAttachment specific (§12.5.6.15) ─────────────────────────────────

    /// <summary>Display filename for the attached file (/FS → /UF or /F).</summary>
    public string? AttachmentFileName { get; }

    /// <summary>
    /// Decoded contents of the embedded file. Pulled from /FS → /EF → /F (or
    /// /UF) → stream's DecodedData. Null if the attachment is unembedded
    /// (rare) or decoding failed.
    /// </summary>
    public byte[]? AttachmentBytes { get; }

    /// <summary>MIME type for the embedded file (/FS → /EF → /F → /Subtype).</summary>
    public string? AttachmentMimeType { get; }

    // ── Border / Border Style (§12.5.4) ──────────────────────────────────────

    /// <summary>
    /// Border width from the /Border array's third element. The /Border array
    /// shape is [HCornerR VCornerR Width DashPattern?]. Defaults to 1pt
    /// when the array is absent.
    /// </summary>
    public double? BorderWidth { get; }

    /// <summary>Border style ("S" Solid, "D" Dashed, "B" Beveled, "I" Inset, "U" Underline) from /BS /S.</summary>
    public string? BorderStyle { get; }

    /// <summary>Dash pattern (/Border[3] or /BS /D) — null when unset.</summary>
    public IReadOnlyList<double>? BorderDashPattern { get; }

    // ── Appearance (§12.5.5) ─────────────────────────────────────────────────

    /// <summary>True when an /AP appearance dictionary is present on the annotation.</summary>
    public bool HasAppearance { get; }

    // ── Raw dictionary ────────────────────────────────────────────────────────

    /// <summary>The underlying PDF dictionary for properties not exposed above.</summary>
    public PdfDictionary RawDictionary { get; }

    internal PdfAnnotation(
        PdfAnnotationSubtype subtype,
        PdfRectangle rect,
        string? contents,
        string? author,
        DateTimeOffset? modDate,
        DateTimeOffset? creationDate,
        (double R, double G, double B)? color,
        PdfAnnotationFlags flags,
        string? name,
        IReadOnlyList<PdfRectangle>? quadPoints,
        int? destinationPage,
        string? uri,
        bool isOpen,
        string? iconName,
        (double X1, double Y1, double X2, double Y2)? lineEndpoints,
        (string Start, string End)? lineEndings,
        IReadOnlyList<(double X, double Y)>? vertices,
        IReadOnlyList<IReadOnlyList<(double X, double Y)>>? inkStrokes,
        string? attachmentFileName,
        byte[]? attachmentBytes,
        string? attachmentMimeType,
        double? borderWidth,
        (double R, double G, double B)? interiorColor,
        string? borderStyle,
        IReadOnlyList<double>? borderDashPattern,
        bool hasAppearance,
        PdfDictionary rawDictionary,
        PdfRectangle? popupRect = null)
    {
        Subtype = subtype;
        Rect = rect;
        PopupRect = popupRect;
        Contents = contents;
        Author = author;
        ModDate = modDate;
        CreationDate = creationDate;
        Color = color;
        Flags = flags;
        Name = name;
        QuadPoints = quadPoints;
        DestinationPage = destinationPage;
        Uri = uri;
        IsOpen = isOpen;
        IconName = iconName;
        LineEndpoints = lineEndpoints;
        LineEndings = lineEndings;
        Vertices = vertices;
        InkStrokes = inkStrokes;
        AttachmentFileName = attachmentFileName;
        AttachmentBytes = attachmentBytes;
        AttachmentMimeType = attachmentMimeType;
        BorderWidth = borderWidth;
        InteriorColor = interiorColor;
        BorderStyle = borderStyle;
        BorderDashPattern = borderDashPattern;
        HasAppearance = hasAppearance;
        RawDictionary = rawDictionary;
    }

    /// <summary>
    /// ReadOnly (§12.5.3 Table 167): drawn, but does not interact with the user: no hover text,
    /// no popup, no response to clicks (#2508). Read from /F as it is now, so an edit since
    /// parsing counts.
    /// </summary>
    public bool IsReadOnly => (CurrentFlags & PdfAnnotationFlags.ReadOnly) != 0;

    /// <summary>
    /// Locked (§12.5.3 Table 167): cannot be deleted, and its properties, position and size
    /// included, cannot be changed; its contents still can (#2508).
    /// </summary>
    public bool IsLocked => (CurrentFlags & PdfAnnotationFlags.Locked) != 0;

    /// <summary>LockedContents (§12.5.3 Table 167): its /Contents cannot be changed (#2508).</summary>
    public bool IsContentsLocked => (CurrentFlags & PdfAnnotationFlags.LockedContents) != 0;

    internal PdfAnnotationFlags CurrentFlags =>
        RawDictionary.GetOptional("F") is PdfInteger f ? (PdfAnnotationFlags)f.Value : Flags;

    /// <summary>Whether this is a text-markup annotation (Highlight/Underline/Squiggly/StrikeOut).</summary>
    public bool IsTextMarkup =>
        Subtype is PdfAnnotationSubtype.Highlight or PdfAnnotationSubtype.Underline
                 or PdfAnnotationSubtype.Squiggly or PdfAnnotationSubtype.StrikeOut;

    /// <inheritdoc />
    public override string ToString() =>
        $"{Subtype} @ [{Rect.Left:F0},{Rect.Bottom:F0},{Rect.Right:F0},{Rect.Top:F0}]" +
        (Contents != null ? $" \"{Contents}\"" : "");
}
