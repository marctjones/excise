using System.Globalization;
using System.Text;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// FreeText annotation quadding (justification) — the /Q entry of
/// ISO 32000-2:2020 §12.5.6.6 Table 177.
/// </summary>
public enum PdfFreeTextQuadding
{
    /// <summary>Left-justified text (/Q 0, the default).</summary>
    LeftJustified = 0,

    /// <summary>Centered text (/Q 1).</summary>
    Centered = 1,

    /// <summary>Right-justified text (/Q 2).</summary>
    RightJustified = 2
}

/// <summary>
/// Programmatic PDF annotation authoring for common office workflows.
/// </summary>
/// <remarks>
/// One type on purpose (#2823). Every kind writes the same <c>/Annots</c> list,
/// the same flags, and the same appearance rules. Sticky notes, markup, shapes,
/// stamps and ink have different dictionaries, and they share that one write
/// path. Splitting by kind would duplicate the attach, flag and appearance
/// rules. Signature appearances already live in
/// <see cref="Excise.Core.Document.SignatureAppearanceAuthoring"/>.
/// </remarks>
public static class PdfAnnotationAuthoring
{
    /// <summary>
    /// Add a sticky-note Text annotation to a page.
    /// </summary>
    /// <param name="withPopup">
    /// Also author a linked <c>/Popup</c> annotation (§12.5.6.14) — the actual
    /// pop-up comment WINDOW a note's icon opens in every interactive viewer,
    /// as opposed to the icon itself. Defaults to false so every existing
    /// caller (including <c>Excise.Core/Redaction/Recovery/RestoredCopyBuilder</c>,
    /// which must not gain a second unexpected <c>/Annots</c> entry) is
    /// byte-for-byte unaffected; the interactive sticky-note workflow in
    /// <c>Excise.App</c> is the one caller that opts in. Without it, a note
    /// authored here is UI-only in every OTHER reader — Acrobat, Preview and
    /// the rest all render a /Text annotation's icon fine, but its "comment"
    /// is only readable as a real pop-up when /Popup exists (#TODO issue).
    /// </param>
    /// <param name="popupRect">
    /// The linked <c>/Popup</c>'s own <c>/Rect</c> (§12.5.6.14, ignored unless
    /// <paramref name="withPopup"/> is true) — independent of <paramref name="rect"/>
    /// by spec design (#1797). Defaults to <paramref name="rect"/> itself, i.e.
    /// the popup starts exactly where the note's anchor is.
    /// </param>
    public static PdfAnnotation AddTextAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        string contents,
        string? author = null,
        bool open = false,
        string iconName = "Note",
        bool withPopup = false,
        PdfRectangle? popupRect = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ValidateRect(rect);
        if (withPopup && popupRect is { } explicitPopupRect)
            ValidateRect(explicitPopupRect);

        if (string.IsNullOrWhiteSpace(contents))
            throw new ArgumentException("Annotation contents must not be empty.", nameof(contents));
        if (string.IsNullOrWhiteSpace(iconName))
            throw new ArgumentException("Icon name must not be empty.", nameof(iconName));

        var normalized = rect.Normalize();
        var annot = NewAnnotationDict("Text", normalized);
        // §12.5.6.4: a /Text annotation behaves as if NoZoom and NoRotate were
        // always set. Only the /Text carries them; its linked /Popup keeps the
        // plain Print flag (§12.5.6.14 says nothing of the sort about popups).
        // Our own viewer does not read either bit yet, so this changes no
        // on-screen behaviour here; it lets readers that honour them do so (#1798).
        annot.SetInt("F", (int)(PdfAnnotationFlags.Print | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate));
        annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);
        annot.SetBool("Open", open);
        annot.SetName("Name", iconName);

        // §12.5.2 Table 166: PDF 2.0 requires /AP on a Text annotation (#2502), and with one every
        // reader draws the same icon at the top-left of /Rect instead of its own.
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(BuildTextIconAppearanceStream(document, normalized));
        annot["AP"] = ap;
        if (document.TargetsPdfA && !PdfAEdit.HasOutputIntent(document))
        {
            var gray = PdfAEdit.AllowedColor(document, 1, 0.878, 0.4);
            annot["C"] = new PdfArray(new PdfReal(gray.R), new PdfReal(gray.G), new PdfReal(gray.B));
        }

        var added = withPopup
            ? AttachTextAnnotationWithPopup(
                document, pageNumber, annot, open, (popupRect ?? rect).Normalize())
            : AttachAnnotation(document, pageNumber, annot);
        PdfAEdit.AfterAnnotation(document, pageNumber, rgb: PdfAEdit.HasOutputIntent(document) || !document.TargetsPdfA,
            transparency: false, unembeddedFont: false);
        return added;
    }

    /// <summary>
    /// Update an already-authored sticky note's <c>/Contents</c> and, when
    /// given, the <c>/Open</c> state of both the <c>/Text</c> annotation and
    /// its linked <c>/Popup</c> (Tables 172 and 183 each carry their own
    /// <c>/Open</c>). This is the edit half of <see cref="AddTextAnnotation"/>
    /// — until now every "Add" in this file was write-once, and a reviewer
    /// could not correct a note's text without deleting and re-adding it.
    /// </summary>
    /// <param name="document">The document that owns <paramref name="existing"/>.</param>
    /// <param name="pageNumber">1-based page the annotation lives on.</param>
    /// <param name="existing">
    /// The annotation to update. Must belong to <paramref name="document"/>'s
    /// own object graph — this mutates its <see cref="PdfAnnotation.RawDictionary"/>
    /// directly, so an instance parsed from a DIFFERENT <c>PdfDocument</c>
    /// (e.g. a separately-loaded viewer mirror) will not persist here.
    /// </param>
    /// <param name="contents">The new /Contents. Must not be empty — same rule as <see cref="AddTextAnnotation"/>.</param>
    /// <param name="open">New /Open state for both the note and its popup, or null to leave it unchanged.</param>
    public static PdfAnnotation UpdateTextAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfAnnotation existing,
        string contents,
        bool? open = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(existing);
        if (existing.Subtype != PdfAnnotationSubtype.Text)
            throw new ArgumentException("Only a /Text annotation can be updated this way.", nameof(existing));
        if (string.IsNullOrWhiteSpace(contents))
            throw new ArgumentException("Annotation contents must not be empty.", nameof(contents));

        var raw = existing.RawDictionary;
        raw.SetString("Contents", contents);
        raw.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));
        if (open.HasValue)
        {
            raw.SetBool("Open", open.Value);
            if (raw.GetOptional("Popup") is { } popupRef &&
                document.Resolve(popupRef) is PdfDictionary popup)
            {
                popup.SetBool("Open", open.Value);
            }
        }

        var page = document.GetPage(pageNumber);
        return page.GetAnnotations().FirstOrDefault(a => ReferenceEquals(a.RawDictionary, raw))
            ?? existing;
    }

    /// <summary>
    /// Reposition an already-authored sticky note's <c>/Rect</c> — drag-to-move
    /// for the interactive post-it card (#1794). A separate method rather than
    /// an added parameter on <see cref="UpdateTextAnnotation"/>: that method's
    /// contract (text/open) predates this feature, and a caller that only
    /// edits text should not have to reason about a rect it is not changing.
    /// </summary>
    /// <param name="document">The document that owns <paramref name="existing"/>.</param>
    /// <param name="pageNumber">1-based page the annotation lives on.</param>
    /// <param name="existing">
    /// The annotation to move. Must belong to <paramref name="document"/>'s own
    /// object graph — same caveat as <see cref="UpdateTextAnnotation"/>.
    /// </param>
    /// <param name="newRect">The note's new position/size.</param>
    /// <remarks>
    /// The linked <c>/Popup</c>'s own <c>/Rect</c> is a UI hint only
    /// (§12.5.6.14) — it is not load-bearing for anything #1788 already does
    /// with it, so it is deliberately left untouched here.
    /// </remarks>
    public static PdfAnnotation MoveTextAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfAnnotation existing,
        PdfRectangle newRect)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(existing);
        if (existing.Subtype != PdfAnnotationSubtype.Text)
            throw new ArgumentException("Only a /Text annotation can be moved this way.", nameof(existing));

        var normalized = newRect.Normalize();
        ValidateRect(normalized);

        var raw = existing.RawDictionary;
        raw["Rect"] = PdfArray.FromRectangle(
            normalized.Left, normalized.Bottom, normalized.Right, normalized.Top);
        raw.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));

        var page = document.GetPage(pageNumber);
        return page.GetAnnotations().FirstOrDefault(a => ReferenceEquals(a.RawDictionary, raw))
            ?? existing;
    }

    /// <summary>
    /// #1797: reposition a sticky note's CARD without moving the note itself.
    /// Writes only the linked <c>/Popup</c>'s own <c>/Rect</c> (§12.5.6.14) —
    /// <paramref name="existing"/>'s own <c>/Rect</c>, the note's true anchor
    /// location, is untouched. This is what a drag-to-move gesture on a
    /// RESTING note must call, never <see cref="MoveTextAnnotation"/>.
    /// </summary>
    /// <param name="document">The document that owns <paramref name="existing"/>.</param>
    /// <param name="existing">The note whose popup to reposition. Must carry a linked <c>/Popup</c>.</param>
    /// <param name="newPopupRect">The popup's new <c>/Rect</c>.</param>
    public static PdfAnnotation MoveTextAnnotationPopup(
        this PdfDocument document,
        PdfAnnotation existing,
        PdfRectangle newPopupRect)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(existing);
        if (existing.Subtype != PdfAnnotationSubtype.Text)
            throw new ArgumentException("Only a /Text annotation's popup can be moved this way.", nameof(existing));

        var normalized = newPopupRect.Normalize();
        ValidateRect(normalized);

        var raw = existing.RawDictionary;
        if (raw.GetOptional("Popup") is not { } popupRef || document.Resolve(popupRef) is not PdfDictionary popup)
            throw new InvalidOperationException("This note has no linked /Popup to reposition.");

        popup["Rect"] = PdfArray.FromRectangle(
            normalized.Left, normalized.Bottom, normalized.Right, normalized.Top);
        popup.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));

        return existing;
    }

    /// <summary>
    /// Give a note's card the rectangle <paramref name="popupRect"/>, creating its <c>/Popup</c>
    /// (§12.5.6.14) when another program saved the note without one (#1647). Null takes the
    /// <c>/Popup</c> away again, which undoes creating it.
    /// </summary>
    internal static void SetTextAnnotationPopupRect(
        this PdfDocument document,
        int pageNumber,
        PdfAnnotation existing,
        PdfRectangle? popupRect)
    {
        var raw = existing.RawDictionary;
        var linked = raw.GetOptional("Popup") is { } popupRef && document.Resolve(popupRef) is PdfDictionary;
        if (popupRect is { } rect && linked)
        {
            document.MoveTextAnnotationPopup(existing, rect);
            return;
        }

        var annots = GetOrCreateAnnotsArray(document, document.GetPage(pageNumber).Dictionary);
        if (popupRect is not { } newRect)
        {
            if (linked)
            {
                var popup = document.Resolve(raw.GetOptional("Popup")!);
                for (var i = annots.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(document.Resolve(annots[i]), popup))
                        annots.RemoveAt(i);
                }
                raw.Remove("Popup");
            }
            return;
        }

        var normalized = newRect.Normalize();
        ValidateRect(normalized);
        for (var i = 0; i < annots.Count; i++)
        {
            if (!ReferenceEquals(document.Resolve(annots[i]), raw))
                continue;
            // /Parent has to be a reference, so a note written directly in /Annots becomes an object of its own.
            if (annots[i] is not PdfReference)
                annots[i] = document.AddIndirectObject(raw);
            annots.Add(AddPopup(document, raw, annots[i], normalized, open: false, document.GetPageReference(pageNumber)));
            return;
        }
    }

    /// <summary>
    /// Add a rectangular Highlight text-markup annotation to a page.
    /// </summary>
    public static PdfAnnotation AddHighlightAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        string? contents = null,
        string? author = null,
        double red = 1,
        double green = 1,
        double blue = 0)
    {
        ArgumentNullException.ThrowIfNull(document);
        return AddHighlightAnnotation(document, pageNumber, new[] { rect }, contents, author, red, green, blue);
    }

    /// <summary>
    /// Add a Highlight over a selection that spans several lines: one /QuadPoints quad per
    /// entry of <paramref name="lineRects"/> (ISO 32000-2 §12.5.6.10 allows n quads), so a
    /// viewer paints only the selected runs and not the gap between lines (#2009). /Rect is
    /// the union of the quads.
    /// </summary>
    public static PdfAnnotation AddHighlightAnnotation(
        this PdfDocument document,
        int pageNumber,
        IReadOnlyList<PdfRectangle> lineRects,
        string? contents = null,
        string? author = null,
        double red = 1,
        double green = 1,
        double blue = 0)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(lineRects);
        if (lineRects.Count == 0)
            throw new ArgumentException("At least one line rectangle is required.", nameof(lineRects));
        foreach (var r in lineRects) ValidateRect(r);
        ValidateColor(red, nameof(red));
        ValidateColor(green, nameof(green));
        ValidateColor(blue, nameof(blue));

        var quads = lineRects.Select(r => r.Normalize()).ToList();
        // The rounded ends overshoot each quad by a fifth of its height (#1004's measurement of
        // what mutool, poppler and pdfbox draw), so /Rect is the union of the quads widened by
        // that much: the appearance must fit inside /Rect (§12.5.5).
        var union = new PdfRectangle(
            quads.Min(q => q.Left - HighlightOvershoot(q)), quads.Min(q => q.Bottom),
            quads.Max(q => q.Right + HighlightOvershoot(q)), quads.Max(q => q.Top));
        var annot = NewAnnotationDict("Highlight", union);

        if (!string.IsNullOrWhiteSpace(contents))
            annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);

        var (hr, hg, hb) = PdfAEdit.AllowedColor(document, red, green, blue);
        annot["C"] = new PdfArray(
            new PdfReal(hr),
            new PdfReal(hg),
            new PdfReal(hb));

        var points = new List<PdfObject>(quads.Count * 8);
        foreach (var q in quads)
        {
            points.Add(new PdfReal(q.Left)); points.Add(new PdfReal(q.Top));
            points.Add(new PdfReal(q.Right)); points.Add(new PdfReal(q.Top));
            points.Add(new PdfReal(q.Left)); points.Add(new PdfReal(q.Bottom));
            points.Add(new PdfReal(q.Right)); points.Add(new PdfReal(q.Bottom));
        }
        annot["QuadPoints"] = new PdfArray(points);
        // Markup annotations carry /CreationDate (§12.5.6.2 Table 172).
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));

        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(BuildHighlightAppearanceStream(document, union, quads, (hr, hg, hb)));
        annot["AP"] = ap;

        var added = AttachAnnotation(document, pageNumber, annot);
        PdfAEdit.AfterAnnotation(document, pageNumber, rgb: PdfAEdit.HasOutputIntent(document) || !document.TargetsPdfA,
            transparency: true, unembeddedFont: false);
        return added;
    }

    private static double HighlightOvershoot(PdfRectangle quad) => quad.Height * 0.2;

    /// <summary>
    /// The normal appearance of a Highlight (#2503): each quad filled in /C with Multiply blending,
    /// so the text under it stays dark, and its ends bulged out by <see cref="HighlightOvershoot"/>.
    /// PDF 2.0 requires /AP on every Highlight (§12.5.2 Table 166). The form's /BBox is /Rect in page
    /// space, so the §12.5.5 mapping is the identity.
    /// </summary>
    private static PdfStream BuildHighlightAppearanceStream(
        PdfDocument document, PdfRectangle rect, IReadOnlyList<PdfRectangle> quads, (double R, double G, double B) color)
    {
        var sb = new StringBuilder();
        sb.Append("/GS0 gs\n");
        sb.Append(PdfAEdit.FillOp(document, color.R, color.G, color.B)).Append('\n');
        foreach (var q in quads)
        {
            // A cubic whose control points sit 4/3 of the overshoot out peaks at exactly the overshoot.
            var bulge = HighlightOvershoot(q) * 4.0 / 3.0;
            sb.Append(CultureInfo.InvariantCulture, $"{Num(q.Left)} {Num(q.Bottom)} m\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(q.Right)} {Num(q.Bottom)} l\n");
            sb.Append(CultureInfo.InvariantCulture,
                $"{Num(q.Right + bulge)} {Num(q.Bottom)} {Num(q.Right + bulge)} {Num(q.Top)} {Num(q.Right)} {Num(q.Top)} c\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(q.Left)} {Num(q.Top)} l\n");
            sb.Append(CultureInfo.InvariantCulture,
                $"{Num(q.Left - bulge)} {Num(q.Top)} {Num(q.Left - bulge)} {Num(q.Bottom)} {Num(q.Left)} {Num(q.Bottom)} c\n");
            sb.Append("f\n");
        }

        var multiply = new PdfDictionary();
        multiply.SetName("Type", "ExtGState");
        multiply.SetName("BM", "Multiply");
        var extGState = new PdfDictionary();
        extGState["GS0"] = multiply;
        var resources = new PdfDictionary();
        resources["ExtGState"] = extGState;

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(rect.Left, rect.Bottom, rect.Right, rect.Top);
        stream["Resources"] = resources;
        return stream;
    }

    /// <summary>
    /// Add a Square (rectangle) shape annotation to a page
    /// (ISO 32000-2:2020 §12.5.6.8, Table 180).
    /// </summary>
    /// <remarks>
    /// Unlike the earlier sticky-note / highlight authoring methods, shape
    /// annotations are written with a baked normal appearance stream
    /// (<c>/AP /N</c>) so every ISO-conforming viewer renders the exact same
    /// pixels — excise, Acrobat, Preview, mutool, pdftocairo. Synthesized
    /// no-/AP fallbacks are viewer-specific and not interoperable (#626).
    /// </remarks>
    /// <param name="document">Target document.</param>
    /// <param name="pageNumber">1-based page number.</param>
    /// <param name="rect">Annotation rectangle in PDF points (Y-up).</param>
    /// <param name="contents">Optional pop-up comment text (/Contents).</param>
    /// <param name="author">Optional author (/T).</param>
    /// <param name="red">Border color red component, 0–1 (/C).</param>
    /// <param name="green">Border color green component, 0–1 (/C).</param>
    /// <param name="blue">Border color blue component, 0–1 (/C).</param>
    /// <param name="borderWidth">Border stroke width in points (/BS /W). Pass 0
    /// for a borderless filled shape (interior color then required).</param>
    /// <param name="interiorRed">Interior fill red component, 0–1 (/IC).
    /// All three interior components must be given together, or none.</param>
    /// <param name="interiorGreen">Interior fill green component, 0–1 (/IC).</param>
    /// <param name="interiorBlue">Interior fill blue component, 0–1 (/IC).</param>
    public static PdfAnnotation AddSquareAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        string? contents = null,
        string? author = null,
        double red = 1,
        double green = 0,
        double blue = 0,
        double borderWidth = 1,
        double? interiorRed = null,
        double? interiorGreen = null,
        double? interiorBlue = null)
        => AddShapeAnnotation(
            document, pageNumber, rect, isEllipse: false, contents, author,
            red, green, blue, borderWidth, interiorRed, interiorGreen, interiorBlue);

    /// <summary>
    /// Add a Circle (ellipse) shape annotation to a page
    /// (ISO 32000-2:2020 §12.5.6.8, Table 180). The ellipse is inscribed in
    /// <paramref name="rect"/>. See <see cref="AddSquareAnnotation"/> for
    /// parameter semantics — the two subtypes share Table 180.
    /// </summary>
    public static PdfAnnotation AddCircleAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        string? contents = null,
        string? author = null,
        double red = 1,
        double green = 0,
        double blue = 0,
        double borderWidth = 1,
        double? interiorRed = null,
        double? interiorGreen = null,
        double? interiorBlue = null)
        => AddShapeAnnotation(
            document, pageNumber, rect, isEllipse: true, contents, author,
            red, green, blue, borderWidth, interiorRed, interiorGreen, interiorBlue);

    /// <summary>
    /// Add a FreeText annotation — a text box drawn directly on the page
    /// (ISO 32000-2:2020 §12.5.6.6, Table 177). This is the most common
    /// review annotation: unlike a sticky note, the text is always visible.
    /// </summary>
    /// <remarks>
    /// The annotation carries both the machine-readable entries — /Contents,
    /// /DA (default appearance string: color + Helvetica + size), /Q
    /// (quadding) — and a baked normal appearance stream (<c>/AP /N</c>) that
    /// actually draws the text with BT/Tf/Td/Tj, so every ISO-conforming
    /// viewer renders the same pixels (#626). The /DA font is the base-14
    /// Helvetica referenced as <c>/Helv</c>; the same font dictionary is
    /// placed in the appearance stream's own /Resources so the appearance is
    /// self-contained. Full font embedding is out of scope. Characters
    /// outside printable ASCII are replaced with '?' in the drawn appearance
    /// (the /Contents string keeps the full text).
    /// </remarks>
    /// <param name="document">Target document.</param>
    /// <param name="pageNumber">1-based page number.</param>
    /// <param name="rect">Annotation rectangle in PDF points (Y-up).</param>
    /// <param name="text">The text shown in the box (/Contents, and drawn by /AP).</param>
    /// <param name="author">Optional author (/T).</param>
    /// <param name="fontSize">Font size in points for the /DA string and the appearance.</param>
    /// <param name="textRed">Text color red component, 0–1 (in /DA).</param>
    /// <param name="textGreen">Text color green component, 0–1 (in /DA).</param>
    /// <param name="textBlue">Text color blue component, 0–1 (in /DA).</param>
    /// <param name="quadding">Justification of the text within the box (/Q).</param>
    /// <param name="borderWidth">Border stroke width in points (/BS /W); 0 for
    /// no border. The border is stroked in the text color.</param>
    /// <param name="backgroundRed">Background fill red component, 0–1 (/C).
    /// All three background components must be given together, or none.</param>
    /// <param name="backgroundGreen">Background fill green component, 0–1 (/C).</param>
    /// <param name="backgroundBlue">Background fill blue component, 0–1 (/C).</param>
    public static PdfAnnotation AddFreeTextAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        string text,
        string? author = null,
        double fontSize = 12,
        double textRed = 0,
        double textGreen = 0,
        double textBlue = 0,
        PdfFreeTextQuadding quadding = PdfFreeTextQuadding.LeftJustified,
        double borderWidth = 0,
        double? backgroundRed = null,
        double? backgroundGreen = null,
        double? backgroundBlue = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ValidateRect(rect);

        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("FreeText annotation text must not be empty.", nameof(text));
        if (double.IsNaN(fontSize) || double.IsInfinity(fontSize) || fontSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(fontSize),
                "Font size must be a finite, positive number of points.");
        ValidateColor(textRed, nameof(textRed));
        ValidateColor(textGreen, nameof(textGreen));
        ValidateColor(textBlue, nameof(textBlue));
        if (!Enum.IsDefined(quadding))
            throw new ArgumentOutOfRangeException(nameof(quadding));
        if (double.IsNaN(borderWidth) || double.IsInfinity(borderWidth) || borderWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(borderWidth),
                "Border width must be a finite, non-negative number of points.");

        var backgroundSet = new[] { backgroundRed, backgroundGreen, backgroundBlue }
            .Count(c => c.HasValue);
        if (backgroundSet is not (0 or 3))
            throw new ArgumentException(
                "Background color requires all three of backgroundRed, backgroundGreen " +
                "and backgroundBlue, or none.", nameof(backgroundRed));

        (double R, double G, double B)? background = null;
        if (backgroundSet == 3)
        {
            ValidateColor(backgroundRed!.Value, nameof(backgroundRed));
            ValidateColor(backgroundGreen!.Value, nameof(backgroundGreen));
            ValidateColor(backgroundBlue!.Value, nameof(backgroundBlue));
            background = (backgroundRed.Value, backgroundGreen.Value, backgroundBlue.Value);
        }

        var normalized = rect.Normalize();
        var annot = NewAnnotationDict("FreeText", normalized);

        annot.SetString("Contents", text);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);

        // Markup annotations carry /CreationDate (§12.5.6.2 Table 172).
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));

        var (textR, textG, textB) = PdfAEdit.AllowedColor(document, textRed, textGreen, textBlue);
        var embedded = document.TargetsPdfA ? PdfAEdit.EmbeddedTextFont(fontSize, text) : null;
        var fontName = embedded != null ? "ExciseText" : "Helv";
        // /DA — required by Table 177.
        annot.SetString("DA", document.TargetsPdfA && !PdfAEdit.HasOutputIntent(document)
            ? $"{Num(textR)} g /{fontName} {Num(fontSize)} Tf"
            : $"{Num(textR)} {Num(textG)} {Num(textB)} rg /{fontName} {Num(fontSize)} Tf");
        annot.SetInt("Q", (int)quadding);

        // For FreeText, viewers treat /C as the box background color.
        if (background is { } bg)
        {
            var (br, bgG, bb) = PdfAEdit.AllowedColor(document, bg.R, bg.G, bg.B);
            annot["C"] = new PdfArray(new PdfReal(br), new PdfReal(bgG), new PdfReal(bb));
            background = (br, bgG, bb);
        }

        var bs = new PdfDictionary();
        bs.SetName("Type", "Border");
        bs.SetNumber("W", borderWidth);
        bs.SetName("S", "S");
        annot["BS"] = bs;

        // Baked normal appearance so third-party viewers draw the same pixels.
        var apStream = BuildFreeTextAppearanceStream(
            document, normalized, text, fontSize,
            (textR, textG, textB), quadding, borderWidth, background, embedded, fontName);
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(apStream);
        annot["AP"] = ap;

        // The /DA names /Helv, which §12.7.4.3 resolves in the form's /DR (#2504): a reader that
        // rebuilds the appearance from /DA, after an edit, needs it there.
        if (embedded == null)
            AcroFormAuthoring.EnsureHelvResource(document);

        var added = AttachAnnotation(document, pageNumber, annot);
        PdfAEdit.AfterAnnotation(document, pageNumber, rgb: PdfAEdit.HasOutputIntent(document) || !document.TargetsPdfA,
            transparency: false, unembeddedFont: embedded == null && document.TargetsPdfA);
        return added;
    }

    /// <summary>
    /// Add an Ink (freehand) annotation — one or more hand-drawn polylines
    /// (ISO 32000-2:2020 §12.5.6.13, Table 182). Each stroke is a list of
    /// (x, y) points in PDF page coordinates (Y-up); consecutive points are
    /// connected with straight lines.
    /// </summary>
    /// <remarks>
    /// The annotation carries the machine-readable entries — /InkList (an
    /// array of arrays of alternating x/y numbers, one inner array per
    /// stroke), /C stroke color, /BS border width — and a baked normal
    /// appearance stream (<c>/AP /N</c>) that strokes each polyline with
    /// m/l…S in the annotation color at the /BS width, so every
    /// ISO-conforming viewer renders the same pixels (#626). /Rect is the
    /// bounding box of all points, expanded by half the stroke width so
    /// round line caps at the extreme points are not clipped. The appearance
    /// is fully self-contained (paths only, no fonts or images).
    /// </remarks>
    /// <param name="document">Target document.</param>
    /// <param name="pageNumber">1-based page number.</param>
    /// <param name="strokes">One or more polylines; each needs at least two
    /// points, in PDF page coordinates (Y-up).</param>
    /// <param name="contents">Optional pop-up comment text (/Contents).</param>
    /// <param name="author">Optional author (/T).</param>
    /// <param name="red">Stroke color red component, 0–1 (/C).</param>
    /// <param name="green">Stroke color green component, 0–1 (/C).</param>
    /// <param name="blue">Stroke color blue component, 0–1 (/C).</param>
    /// <param name="borderWidth">Stroke (pen) width in points (/BS /W). Must
    /// be positive — a zero-width ink annotation would be invisible.</param>
    public static PdfAnnotation AddInkAnnotation(
        this PdfDocument document,
        int pageNumber,
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes,
        string? contents = null,
        string? author = null,
        double red = 0,
        double green = 0,
        double blue = 0,
        double borderWidth = 2)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(strokes);

        if (strokes.Count == 0)
            throw new ArgumentException(
                "An ink annotation needs at least one stroke.", nameof(strokes));
        foreach (var stroke in strokes)
        {
            if (stroke is null || stroke.Count < 2)
                throw new ArgumentException(
                    "Each ink stroke needs at least two points.", nameof(strokes));
            foreach (var (x, y) in stroke)
                if (double.IsNaN(x) || double.IsInfinity(x) ||
                    double.IsNaN(y) || double.IsInfinity(y))
                    throw new ArgumentException(
                        "Ink stroke coordinates must be finite numbers.", nameof(strokes));
        }

        ValidateColor(red, nameof(red));
        ValidateColor(green, nameof(green));
        ValidateColor(blue, nameof(blue));
        if (double.IsNaN(borderWidth) || double.IsInfinity(borderWidth) || borderWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(borderWidth),
                "Ink stroke width must be a finite, positive number of points — " +
                "a zero-width ink annotation would be invisible.");

        // /Rect: bounding box of every point, padded by half the stroke width
        // so the round line caps at the extreme points stay inside the BBox.
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var stroke in strokes)
            foreach (var (x, y) in stroke)
            {
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
        double pad = borderWidth / 2;
        var rect = new PdfRectangle(minX - pad, minY - pad, maxX + pad, maxY + pad);

        var annot = NewAnnotationDict("Ink", rect);

        if (!string.IsNullOrWhiteSpace(contents))
            annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);

        // Markup annotations carry /CreationDate (§12.5.6.2 Table 172).
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));

        // /InkList — Table 182: an array of arrays; each inner array holds
        // alternating x/y page-space coordinates for one stroke.
        var inkList = new PdfArray();
        foreach (var stroke in strokes)
        {
            var points = new PdfArray();
            foreach (var (x, y) in stroke)
            {
                points.Add(x);
                points.Add(y);
            }
            inkList.Add(points);
        }
        annot["InkList"] = inkList;

        annot["C"] = new PdfArray(
            new PdfReal(red), new PdfReal(green), new PdfReal(blue));

        var bs = new PdfDictionary();
        bs.SetName("Type", "Border");
        bs.SetNumber("W", borderWidth);
        bs.SetName("S", "S");
        annot["BS"] = bs;

        // Baked normal appearance so third-party viewers draw the same pixels.
        var apStream = BuildInkAppearanceStream(
            rect, strokes, (red, green, blue), borderWidth);
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(apStream);
        annot["AP"] = ap;

        return AttachAnnotation(document, pageNumber, annot);
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for an Ink annotation
    /// (§12.5.5 appearance streams). Each polyline is stroked with
    /// m/l…S in the annotation color at the /BS width, with round line
    /// caps and joins — the conventional freehand-pen look. The stream
    /// draws in a local space whose <c>/BBox</c> is <c>[0 0 w h]</c>
    /// (points translated by the /Rect origin); viewers map that box onto
    /// the annotation's <c>/Rect</c>. Fully self-contained: paths only.
    /// </summary>
    private static PdfStream BuildInkAppearanceStream(
        PdfRectangle rect,
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes,
        (double R, double G, double B) stroke,
        double borderWidth)
    {
        double ox = rect.Left;
        double oy = rect.Bottom;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(stroke.R)} {Num(stroke.G)} {Num(stroke.B)} RG\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n");
        sb.Append("1 J\n1 j\n"); // round caps and joins — freehand pen look

        foreach (var polyline in strokes)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(polyline[0].X - ox)} {Num(polyline[0].Y - oy)} m\n");
            for (int i = 1; i < polyline.Count; i++)
                sb.Append(CultureInfo.InvariantCulture, $"{Num(polyline[i].X - ox)} {Num(polyline[i].Y - oy)} l\n");
            sb.Append("S\n");
        }

        var streamObj = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        streamObj.SetName("Type", "XObject");
        streamObj.SetName("Subtype", "Form");
        streamObj.SetInt("FormType", 1);
        streamObj["BBox"] = PdfArray.FromRectangle(0, 0, rect.Width, rect.Height);
        streamObj["Resources"] = new PdfDictionary();
        return streamObj;
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a FreeText annotation
    /// (§12.5.5 appearance streams). Draws, in order: the /C background fill,
    /// the border (stroked in the text color at /BS /W), then the text as
    /// BT/Tf/Td/Tj lines — word-wrapped to the box width with real Helvetica
    /// advance widths and offset per line for /Q quadding. The stream's own
    /// /Resources carries the /Helv font dictionary so the appearance is
    /// self-contained; the /BBox clips any overflowing text.
    /// </summary>
    private static PdfStream BuildFreeTextAppearanceStream(
        PdfDocument document,
        PdfRectangle rect,
        string text,
        double fontSize,
        (double R, double G, double B) textColor,
        PdfFreeTextQuadding quadding,
        double borderWidth,
        (double R, double G, double B)? background,
        PdfFont? embedded = null,
        string fontName = "Helv")
    {
        double w = rect.Width;
        double h = rect.Height;

        var sb = new StringBuilder();

        if (background is { } bg)
        {
            sb.Append(PdfAEdit.FillOp(document, bg.R, bg.G, bg.B)).Append('\n');
            sb.Append(CultureInfo.InvariantCulture, $"0 0 {Num(w)} {Num(h)} re f\n");
        }

        if (borderWidth > 0)
        {
            // Inset by half the stroke width so the border lies fully inside
            // the BBox; never so far that the rectangle inverts.
            double inset = Math.Min(borderWidth / 2, Math.Min(w, h) / 2 * 0.999);
            sb.Append(PdfAEdit.StrokeOp(document, textColor.R, textColor.G, textColor.B)).Append('\n');
            sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(inset)} {Num(inset)} {Num(w - 2 * inset)} {Num(h - 2 * inset)} re S\n");
        }

        // Text area inset: border plus a 2pt padding, matching what common
        // viewers leave around FreeText content.
        double pad = borderWidth + 2;
        double availableWidth = Math.Max(1, w - 2 * pad);

        var font = embedded ?? PdfFont.Helvetica(fontSize);
        var lines = WrapFreeTextLines(text, font, availableWidth);
        double leading = fontSize * 1.2;

        sb.Append("BT\n");
        sb.Append(CultureInfo.InvariantCulture, $"/{fontName} {Num(fontSize)} Tf\n");
        sb.Append(PdfAEdit.FillOp(document, textColor.R, textColor.G, textColor.B)).Append('\n');

        // First baseline sits one ascender below the top padding edge.
        double prevX = 0, prevY = 0;
        double baseline = h - pad - fontSize * 0.8;
        foreach (var line in lines)
        {
            if (baseline < -fontSize)
                break; // fully below the BBox — clipped anyway, stop emitting

            double lineWidth = font.MeasureWidth(line);
            double x = quadding switch
            {
                PdfFreeTextQuadding.Centered => pad + (availableWidth - lineWidth) / 2,
                PdfFreeTextQuadding.RightJustified => w - pad - lineWidth,
                _ => pad
            };
            sb.Append(CultureInfo.InvariantCulture, $"{Num(x - prevX)} {Num(baseline - prevY)} Td\n");
            sb.Append(font.EncodeString(line)).Append(" Tj\n");
            prevX = x;
            prevY = baseline;
            baseline -= leading;
        }

        sb.Append("ET\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);

        var fonts = new PdfDictionary();
        if (embedded != null)
            fonts[fontName] = document.AddIndirectObject(embedded.BuildFontDictionary(document));
        else
        {
            // Self-contained resources: the /Helv the /DA and the Tf refer to.
            var helv = new PdfDictionary();
            helv.SetName("Type", "Font");
            helv.SetName("Subtype", "Type1");
            helv.SetName("BaseFont", "Helvetica");
            helv.SetName("Encoding", "WinAnsiEncoding");
            fonts["Helv"] = document.AddIndirectObject(helv);
        }
        var resources = new PdfDictionary();
        resources["Font"] = fonts;
        stream["Resources"] = resources;

        return stream;
    }

    /// <summary>
    /// The height in points a FreeText box <paramref name="width"/> points wide needs so that
    /// the appearance <see cref="AddFreeTextAnnotation"/> builds shows every line of
    /// <paramref name="text"/>: the same wrapping, padding and leading, one line at least.
    /// The appearance clips at its /BBox, so a shorter box loses the lines that do not fit.
    /// </summary>
    public static double FreeTextHeightToFit(string text, double width, double fontSize = 12, double borderWidth = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        double pad = borderWidth + 2;
        var lines = WrapFreeTextLines(text, PdfFont.Helvetica(fontSize), Math.Max(1, width - 2 * pad));
        return 2 * pad + Math.Max(1, lines.Count) * fontSize * 1.2;
    }

    /// <summary>
    /// A note's icon (#2502): a sheet of yellow note paper with a folded top-right corner and
    /// three ruled lines, <see cref="PdfAnnotation.TextIconSize"/> square at the top-left of the
    /// /BBox, which is the /Rect's size so the appearance maps onto /Rect unscaled (§12.5.5). The
    /// same artwork the renderer draws for a note with no /AP (SkiaRenderer.RenderStickyNoteDefault).
    /// </summary>
    private static PdfStream BuildTextIconAppearanceStream(PdfDocument document, PdfRectangle rect)
    {
        double w = rect.Width, h = rect.Height;
        double size = Math.Min(PdfAnnotation.TextIconSize, Math.Min(w, h));
        double fold = size * 0.3, bottom = h - size;
        var sb = new StringBuilder();
        sb.Append(PdfAEdit.FillOp(document, 1, 0.878, 0.4)).Append(' ')
            .Append(PdfAEdit.StrokeOp(document, 0.45, 0.395, 0.18)).Append(" 1 j\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(size * 0.06)} w\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"0 {Num(h)} m {Num(size - fold)} {Num(h)} l {Num(size)} {Num(h - fold)} l {Num(size)} {Num(bottom)} l 0 {Num(bottom)} l b\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"{Num(size - fold)} {Num(h)} m {Num(size - fold)} {Num(h - fold)} l {Num(size)} {Num(h - fold)} l S\n");
        for (var i = 0; i < 3; i++)
        {
            var y = h - size * (0.45 + 0.17 * i);
            sb.Append(CultureInfo.InvariantCulture, $"{Num(size * 0.2)} {Num(y)} m {Num(size * 0.8)} {Num(y)} l S\n");
        }

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);
        stream["Resources"] = new PdfDictionary();
        return stream;
    }

    /// <summary>
    /// Split text on explicit newlines, then greedily word-wrap each paragraph
    /// to <paramref name="maxWidth"/> points using real font advance widths.
    /// A single word wider than the box is hard-broken by characters.
    /// </summary>
    private static List<string> WrapFreeTextLines(string text, PdfFont font, double maxWidth)
    {
        var result = new List<string>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (font.MeasureWidth(paragraph) <= maxWidth)
            {
                result.Add(paragraph);
                continue;
            }

            var current = new StringBuilder();
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = current.Length == 0 ? word : $"{current} {word}";
                if (font.MeasureWidth(candidate) <= maxWidth)
                {
                    current.Clear();
                    current.Append(candidate);
                    continue;
                }

                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }

                // Word alone still too wide: hard-break by characters.
                var piece = new StringBuilder();
                foreach (var ch in word)
                {
                    if (piece.Length > 0 && font.MeasureWidth(piece.ToString() + ch) > maxWidth)
                    {
                        result.Add(piece.ToString());
                        piece.Clear();
                    }
                    piece.Append(ch);
                }
                current.Append(piece);
            }

            if (current.Length > 0)
                result.Add(current.ToString());
        }

        return result;
    }

    // ── Text markup: Underline / StrikeOut / Squiggly (#626, ISO 32000-2 §12.5.6.10) ──

    /// <summary>
    /// Add an Underline text-markup annotation — a straight line drawn under
    /// the marked text (ISO 32000-2:2020 §12.5.6.10, Table 179). Mirrors
    /// <see cref="AddHighlightAnnotation"/>'s shape: a single axis-aligned
    /// <paramref name="rect"/> becomes one /QuadPoints quad. Unlike Highlight
    /// (which most viewers synthesize an appearance for), Underline carries a
    /// baked <c>/AP /N</c> stroke so every viewer draws the same line (#626).
    /// </summary>
    public static PdfAnnotation AddUnderlineAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        string? contents = null,
        string? author = null,
        double red = 1,
        double green = 0,
        double blue = 0)
        => AddTextMarkupAnnotation(document, pageNumber, rect, "Underline", contents, author, red, green, blue);

    /// <summary>
    /// Add a StrikeOut text-markup annotation — a line through the middle of
    /// the marked text (ISO 32000-2:2020 §12.5.6.10, Table 179). See
    /// <see cref="AddUnderlineAnnotation"/> for shared parameter semantics.
    /// </summary>
    public static PdfAnnotation AddStrikeOutAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        string? contents = null,
        string? author = null,
        double red = 1,
        double green = 0,
        double blue = 0)
        => AddTextMarkupAnnotation(document, pageNumber, rect, "StrikeOut", contents, author, red, green, blue);

    /// <summary>
    /// Add a Squiggly text-markup annotation — a wavy underline (ISO
    /// 32000-2:2020 §12.5.6.10, Table 179). See
    /// <see cref="AddUnderlineAnnotation"/> for shared parameter semantics.
    /// </summary>
    public static PdfAnnotation AddSquigglyAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        string? contents = null,
        string? author = null,
        double red = 1,
        double green = 0,
        double blue = 0)
        => AddTextMarkupAnnotation(document, pageNumber, rect, "Squiggly", contents, author, red, green, blue);

    /// <summary>
    /// Underline over a selection that spans several lines: one /QuadPoints quad and one
    /// stroke per entry of <paramref name="lineRects"/> (#2009), so nothing is drawn in
    /// the gap between lines. /Rect is the union. A one-element list is exactly the
    /// single-rect overload.
    /// </summary>
    public static PdfAnnotation AddUnderlineAnnotation(
        this PdfDocument document, int pageNumber, IReadOnlyList<PdfRectangle> lineRects,
        string? contents = null, string? author = null, double red = 1, double green = 0, double blue = 0)
        => AddTextMarkupAnnotation(document, pageNumber, lineRects, "Underline", contents, author, red, green, blue);

    /// <summary>StrikeOut over a selection that spans several lines; see the Underline overload (#2009).</summary>
    public static PdfAnnotation AddStrikeOutAnnotation(
        this PdfDocument document, int pageNumber, IReadOnlyList<PdfRectangle> lineRects,
        string? contents = null, string? author = null, double red = 1, double green = 0, double blue = 0)
        => AddTextMarkupAnnotation(document, pageNumber, lineRects, "StrikeOut", contents, author, red, green, blue);

    /// <summary>Squiggly over a selection that spans several lines; see the Underline overload (#2009).</summary>
    public static PdfAnnotation AddSquigglyAnnotation(
        this PdfDocument document, int pageNumber, IReadOnlyList<PdfRectangle> lineRects,
        string? contents = null, string? author = null, double red = 1, double green = 0, double blue = 0)
        => AddTextMarkupAnnotation(document, pageNumber, lineRects, "Squiggly", contents, author, red, green, blue);

    private static PdfAnnotation AddTextMarkupAnnotation(
        PdfDocument document, int pageNumber, PdfRectangle rect, string subtype,
        string? contents, string? author, double red, double green, double blue)
        => AddTextMarkupAnnotation(
            document, pageNumber, new[] { rect }, subtype, contents, author, red, green, blue);

    private static PdfAnnotation AddTextMarkupAnnotation(
        PdfDocument document,
        int pageNumber,
        IReadOnlyList<PdfRectangle> lineRects,
        string subtype,
        string? contents,
        string? author,
        double red,
        double green,
        double blue)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(lineRects);
        if (lineRects.Count == 0)
            throw new ArgumentException("At least one line rectangle is required.", nameof(lineRects));
        foreach (var r in lineRects) ValidateRect(r);
        ValidateColor(red, nameof(red));
        ValidateColor(green, nameof(green));
        ValidateColor(blue, nameof(blue));

        if (lineRects.Count > 1)
        {
            // #2009: one quad and one stroke per line. Each line measures its own text
            // direction, so a selection across differently turned runs still follows each.
            var lines = lineRects.Select(r =>
            {
                var n = r.Normalize();
                var (dx, dy) = TextDirectionIn(document, pageNumber, n);
                return (n, dx, dy);
            }).ToList();
            return AttachAnnotation(document, pageNumber,
                TurnedTextMarkup(document, lines, subtype, contents, author, (red, green, blue)));
        }

        var rect = lineRects[0];
        var normalized = rect.Normalize();

        // #1984: text whose baseline does not run along +x in user space (the
        // scanned-landscape shape: a /Rotate 90 page whose text matrix turns the
        // other way, so it reads upright on screen) gets its line drawn along the
        // text, on the text's own baseline side, in user space.
        var (dirX, dirY) = TextDirectionIn(document, pageNumber, normalized);
        if (dirX != 1 || dirY != 0)
            return AttachAnnotation(document, pageNumber,
                TurnedTextMarkup(document, new[] { (normalized, dirX, dirY) }, subtype, contents, author, (red, green, blue)));

        // #1796 follow-up: QuadPoints mark up the SELECTED TEXT — the letter
        // cells ContentStreamWalker hands out run baseline -> baseline+fontSize
        // for every glyph, with no descender allowance (Cell = AxisAlignedBox
        // from the pen origin), so normalized.Bottom IS the baseline exactly,
        // never below it. QuadPoints must stay this rect; only the /Rect and
        // appearance for Underline/Squiggly grow downward from it — otherwise
        // the annotation's own bounding box clips a line drawn below baseline.
        var (apRect, apStream) = BuildTextMarkupAppearance(normalized, subtype, (red, green, blue));

        var annot = NewAnnotationDict(subtype, apRect);

        if (!string.IsNullOrWhiteSpace(contents))
            annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);

        // Markup annotations carry /CreationDate (§12.5.6.2 Table 172).
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));

        annot["C"] = new PdfArray(new PdfReal(red), new PdfReal(green), new PdfReal(blue));

        annot["QuadPoints"] = new PdfArray(
            new PdfReal(normalized.Left), new PdfReal(normalized.Top),
            new PdfReal(normalized.Right), new PdfReal(normalized.Top),
            new PdfReal(normalized.Left), new PdfReal(normalized.Bottom),
            new PdfReal(normalized.Right), new PdfReal(normalized.Bottom));

        // Baked normal appearance so third-party viewers draw the same pixels.
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(apStream);
        annot["AP"] = ap;

        return AttachAnnotation(document, pageNumber, annot);
    }

    /// <summary>
    /// The baseline direction, snapped to a quarter turn in user space, of the page's
    /// text inside <paramref name="rect"/>: a majority vote over the pen advance between
    /// consecutive letters (content order) whose glyph centres lie in it. Pairs further
    /// apart than three font sizes (a line break) do not vote. (1, 0) — upright text,
    /// the path every existing caller takes — when nothing votes or the vote ties.
    /// </summary>
    private static (int X, int Y) TextDirectionIn(PdfDocument document, int pageNumber, PdfRectangle rect)
    {
        IReadOnlyList<Graphics.Letter> letters;
        try { letters = document.GetPage(pageNumber).Letters; }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return (1, 0); }

        var votes = new Dictionary<(int, int), int>();
        Graphics.Letter? previous = null;
        foreach (var l in letters)
        {
            var g = l.GlyphRectangle;
            double cx = (g.Left + g.Right) / 2, cy = (g.Bottom + g.Top) / 2;
            if (cx < rect.Left - 0.5 || cx > rect.Right + 0.5 || cy < rect.Bottom - 0.5 || cy > rect.Top + 0.5)
                continue;
            if (previous != null)
            {
                double dx = l.StartX - previous.StartX, dy = l.StartY - previous.StartY;
                double reach = 3 * Math.Max(1, Math.Abs(previous.FontSize));
                if ((Math.Abs(dx) > 1e-6 || Math.Abs(dy) > 1e-6) && Math.Abs(dx) <= reach && Math.Abs(dy) <= reach)
                {
                    var key = Math.Abs(dx) >= Math.Abs(dy) ? (Math.Sign(dx), 0) : (0, Math.Sign(dy));
                    votes[key] = votes.GetValueOrDefault(key) + 1;
                }
            }
            previous = l;
        }
        if (votes.Count == 0)
            return (1, 0);
        var ranked = votes.OrderByDescending(v => v.Value).ToList();
        return ranked.Count > 1 && ranked[0].Value == ranked[1].Value ? (1, 0) : ranked[0].Key;
    }

    /// <summary>
    /// An Underline/StrikeOut/Squiggly whose text runs along (<paramref name="dirX"/>,
    /// <paramref name="dirY"/>) in user space rather than +x (#1984). Same geometry as
    /// <see cref="BuildTextMarkupAppearance"/>, measured in the text's own frame: the
    /// along extent is the word's length, the cross extent its font-size cell, and the
    /// baseline is the cell side the text's "down" points to. The appearance is drawn in
    /// user-space coordinates with its BBox equal to /Rect, so the §12.5.5 BBox-to-Rect
    /// mapping is the identity. QuadPoints keep the §12.5.6.10 order in the text frame:
    /// the first edge is the text's top edge in reading direction.
    /// </summary>
    private static PdfDictionary TurnedTextMarkup(
        PdfDocument document, IReadOnlyList<(PdfRectangle Rect, int DirX, int DirY)> lines, string subtype,
        string? contents, string? author, (double R, double G, double B) color)
    {
        var path = new StringBuilder();
        var quads = new List<PdfObject>();
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        double lineWidthMax = 0.5;

        foreach (var (rect, dirX, dirY) in lines)
        {
            // "Down" in the text frame is the reading direction turned a quarter clockwise.
            int downX = dirY, downY = -dirX;
            bool vertical = dirX == 0;
            double along = vertical ? rect.Height : rect.Width;
            double cross = vertical ? rect.Width : rect.Height;

            // The text frame origin: the start of the text along its direction, on the baseline.
            double startX = dirX > 0 ? rect.Left : dirX < 0 ? rect.Right : 0;
            double startY = dirY > 0 ? rect.Bottom : dirY < 0 ? rect.Top : 0;
            double baseX = downX > 0 ? rect.Right : downX < 0 ? rect.Left : startX;
            double baseY = downY > 0 ? rect.Top : downY < 0 ? rect.Bottom : startY;
            if (vertical) baseY = startY; else baseX = startX;

            // Text-frame (t along, s up from the baseline) to user space.
            (double X, double Y) At(double t, double s) =>
                (baseX + t * dirX - s * downX, baseY + t * dirY - s * downY);

            bool belowBaseline = subtype is "Underline" or "Squiggly";
            double pad = belowBaseline ? Math.Max(1.0, cross * 0.15) : 0;
            double offset = subtype == "StrikeOut" ? cross * 0.45 : -pad * 0.6;
            lineWidthMax = Math.Max(lineWidthMax, Math.Max(0.5, cross * 0.06));

            foreach (var c in new[] { At(0, -pad), At(along, -pad), At(0, cross), At(along, cross) })
            {
                minX = Math.Min(minX, c.X); maxX = Math.Max(maxX, c.X);
                minY = Math.Min(minY, c.Y); maxY = Math.Max(maxY, c.Y);
            }

            var p0 = At(0, offset);
            path.Append(CultureInfo.InvariantCulture, $"{Num(p0.X)} {Num(p0.Y)} m\n");
            if (subtype == "Squiggly")
            {
                double amplitude = Math.Max(1, cross * 0.06);
                double period = Math.Max(2, cross * 0.18);
                bool up = true;
                int emitted = 0;
                for (double t = period; t <= along + period && emitted < 200; t += period, emitted++)
                {
                    var p = At(Math.Min(t, along), offset + (up ? amplitude : -amplitude));
                    path.Append(CultureInfo.InvariantCulture, $"{Num(p.X)} {Num(p.Y)} l\n");
                    up = !up;
                }
                if (emitted == 0)
                {
                    var p = At(along, offset);
                    path.Append(CultureInfo.InvariantCulture, $"{Num(p.X)} {Num(p.Y)} l\n");
                }
            }
            else
            {
                var p1 = At(along, offset);
                path.Append(CultureInfo.InvariantCulture, $"{Num(p1.X)} {Num(p1.Y)} l\n");
            }
            path.Append("S\n");

            // One quad per line, in the text frame: the first edge is the text's top edge in reading direction.
            foreach (var q in new[] { At(0, cross), At(along, cross), At(0, 0), At(along, 0) })
            {
                quads.Add(new PdfReal(q.X));
                quads.Add(new PdfReal(q.Y));
            }
        }

        var apRect = new PdfRectangle(minX, minY, maxX, maxY);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} RG\n");
        // A single line keeps its own width; several share the widest, so the lines match.
        sb.Append(CultureInfo.InvariantCulture, $"{Num(lineWidthMax)} w\n");
        sb.Append(path);

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(apRect.Left, apRect.Bottom, apRect.Right, apRect.Top);
        stream["Resources"] = new PdfDictionary();

        var annot = NewAnnotationDict(subtype, apRect);
        if (!string.IsNullOrWhiteSpace(contents))
            annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));
        annot["C"] = new PdfArray(new PdfReal(color.R), new PdfReal(color.G), new PdfReal(color.B));
        annot["QuadPoints"] = new PdfArray(quads.ToArray());

        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(stream);
        annot["AP"] = ap;
        return annot;
    }

    /// <summary>
    /// Build the <c>/Rect</c>-and-<c>/AP /N</c> pair for an Underline/StrikeOut/
    /// Squiggly markup annotation: a single stroked line (Underline/StrikeOut)
    /// or a zig-zag (Squiggly) across the marked-up width.
    ///
    /// <para><c>rect</c> is the marked-up text's own cell — <c>rect.Bottom</c> IS
    /// the baseline (see the caller's remark). StrikeOut draws through the
    /// visual middle of that cell, unchanged. Underline and Squiggly draw
    /// BELOW the baseline — grown out of the cell, not "12% up from the
    /// bottom" of it, which is 12% up from the baseline, i.e. through the
    /// lower strokes of the letters, reading as a second strikeout. The
    /// returned rect is padded down to hold that line without the Form
    /// XObject's own BBox clipping it.</para>
    /// </summary>
    private static (PdfRectangle Rect, PdfStream Stream) BuildTextMarkupAppearance(
        PdfRectangle rect, string subtype, (double R, double G, double B) color)
    {
        bool belowBaseline = subtype is "Underline" or "Squiggly";
        double pad = belowBaseline ? Math.Max(1.0, rect.Height * 0.15) : 0;
        var apRect = belowBaseline
            ? new PdfRectangle(rect.Left, rect.Bottom - pad, rect.Right, rect.Top)
            : rect;

        double w = apRect.Width;
        double h = apRect.Height;
        double lineWidth = Math.Max(0.5, rect.Height * 0.06);

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} RG\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(lineWidth)} w\n");

        // Below-baseline placement, measured from the padded band (0 at
        // apRect.Bottom = rect.Bottom - pad); through-the-cell placement is
        // measured from the unpadded cell (0 at rect.Bottom == apRect.Bottom).
        double y = subtype switch
        {
            "StrikeOut" => rect.Height * 0.45,
            _ /* Underline, Squiggly */ => pad * 0.4,
        };

        if (subtype == "Squiggly")
        {
            double amplitude = Math.Max(1, rect.Height * 0.06);
            double period = Math.Max(2, rect.Height * 0.18);
            sb.Append(CultureInfo.InvariantCulture, $"0 {Num(y)} m\n");
            bool up = true;
            int emitted = 0;
            for (double x = period; x <= w + period && emitted < 200; x += period, emitted++)
            {
                double sy = y + (up ? amplitude : -amplitude);
                sb.Append(CultureInfo.InvariantCulture, $"{Num(Math.Min(x, w))} {Num(sy)} l\n");
                up = !up;
            }
            if (emitted == 0)
                sb.Append(CultureInfo.InvariantCulture, $"{Num(w)} {Num(y)} l\n");
            sb.Append("S\n");
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"0 {Num(y)} m\n{Num(w)} {Num(y)} l\nS\n");
        }

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);
        stream["Resources"] = new PdfDictionary();
        return (apRect, stream);
    }

    // ── Line / Arrow (#626, ISO 32000-2 §12.5.6.7) ───────────────────────────

    /// <summary>
    /// Add a Line annotation — a straight line between two points (ISO
    /// 32000-2:2020 §12.5.6.7, Table 178).
    /// </summary>
    /// <remarks>
    /// Carries <c>/L</c> (the two absolute-page-space endpoints) and a baked
    /// <c>/AP /N</c> stroke so every viewer draws the same line (#626).
    /// <c>/Rect</c> is the line's bounding box, padded by half the stroke
    /// width so the stroke isn't clipped.
    /// </remarks>
    public static PdfAnnotation AddLineAnnotation(
        this PdfDocument document,
        int pageNumber,
        double x1, double y1, double x2, double y2,
        string? contents = null,
        string? author = null,
        double red = 0,
        double green = 0,
        double blue = 0,
        double lineWidth = 1)
        => AddLineOrArrowAnnotation(
            document, pageNumber, x1, y1, x2, y2, contents, author,
            red, green, blue, lineWidth, startLineEnding: "None", endLineEnding: "None");

    /// <summary>
    /// Add an Arrow annotation — a Line annotation whose <c>/LE</c> entry
    /// gives one or both ends an arrowhead (ISO 32000-2:2020 §12.5.6.7,
    /// Table 178, <c>/LE</c> line-ending styles per Table 179). The default
    /// draws a closed arrowhead at the end point only — the common "points at
    /// X" review mark.
    /// </summary>
    /// <param name="startLineEnding">Line-ending style at (x1,y1): "None",
    /// "OpenArrow" or "ClosedArrow".</param>
    /// <param name="endLineEnding">Line-ending style at (x2,y2): "None",
    /// "OpenArrow" or "ClosedArrow".</param>
    public static PdfAnnotation AddArrowAnnotation(
        this PdfDocument document,
        int pageNumber,
        double x1, double y1, double x2, double y2,
        string? contents = null,
        string? author = null,
        double red = 0,
        double green = 0,
        double blue = 0,
        double lineWidth = 1,
        string startLineEnding = "None",
        string endLineEnding = "ClosedArrow")
        => AddLineOrArrowAnnotation(
            document, pageNumber, x1, y1, x2, y2, contents, author,
            red, green, blue, lineWidth, startLineEnding, endLineEnding);

    private static readonly HashSet<string> SupportedLineEndings =
        new(StringComparer.Ordinal) { "None", "OpenArrow", "ClosedArrow" };

    private static PdfAnnotation AddLineOrArrowAnnotation(
        PdfDocument document,
        int pageNumber,
        double x1, double y1, double x2, double y2,
        string? contents,
        string? author,
        double red, double green, double blue,
        double lineWidth,
        string startLineEnding,
        string endLineEnding)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (double.IsNaN(x1) || double.IsInfinity(x1) || double.IsNaN(y1) || double.IsInfinity(y1) ||
            double.IsNaN(x2) || double.IsInfinity(x2) || double.IsNaN(y2) || double.IsInfinity(y2))
            throw new ArgumentException("Line endpoints must be finite numbers.");
        if (x1 == x2 && y1 == y2)
            throw new ArgumentException("A line annotation needs two distinct endpoints.");

        ValidateColor(red, nameof(red));
        ValidateColor(green, nameof(green));
        ValidateColor(blue, nameof(blue));
        if (double.IsNaN(lineWidth) || double.IsInfinity(lineWidth) || lineWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(lineWidth),
                "Line width must be a finite, positive number of points.");
        if (!SupportedLineEndings.Contains(startLineEnding))
            throw new ArgumentException(
                $"Unsupported start line ending \"{startLineEnding}\". Supported: " +
                string.Join(", ", SupportedLineEndings) + ".",
                nameof(startLineEnding));
        if (!SupportedLineEndings.Contains(endLineEnding))
            throw new ArgumentException(
                $"Unsupported end line ending \"{endLineEnding}\". Supported: " +
                string.Join(", ", SupportedLineEndings) + ".",
                nameof(endLineEnding));

        // Arrowheads extend past the endpoint; pad the rect enough to contain them.
        double headSize = Math.Max(6, lineWidth * 4);
        bool hasHead = startLineEnding != "None" || endLineEnding != "None";
        double pad = lineWidth / 2 + (hasHead ? headSize : 0);
        var rect = new PdfRectangle(
            Math.Min(x1, x2) - pad, Math.Min(y1, y2) - pad,
            Math.Max(x1, x2) + pad, Math.Max(y1, y2) + pad);

        var annot = NewAnnotationDict("Line", rect);

        if (!string.IsNullOrWhiteSpace(contents))
            annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));

        annot["L"] = new PdfArray(new PdfReal(x1), new PdfReal(y1), new PdfReal(x2), new PdfReal(y2));
        annot["C"] = new PdfArray(new PdfReal(red), new PdfReal(green), new PdfReal(blue));
        annot["LE"] = new PdfArray(new PdfName(startLineEnding), new PdfName(endLineEnding));

        var bs = new PdfDictionary();
        bs.SetName("Type", "Border");
        bs.SetNumber("W", lineWidth);
        bs.SetName("S", "S");
        annot["BS"] = bs;

        // Baked normal appearance so third-party viewers draw the same pixels.
        var apStream = BuildLineAppearanceStream(
            rect, x1, y1, x2, y2, (red, green, blue), lineWidth, startLineEnding, endLineEnding, headSize);
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(apStream);
        annot["AP"] = ap;

        return AttachAnnotation(document, pageNumber, annot);
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a Line/Arrow annotation. The
    /// stream draws in a local space whose <c>/BBox</c> is <c>[0 0 w h]</c>
    /// (points translated by the /Rect origin), strokes the line itself, then
    /// appends a triangular arrowhead at each end whose <c>/LE</c> style is
    /// not "None".
    /// </summary>
    private static PdfStream BuildLineAppearanceStream(
        PdfRectangle rect,
        double x1, double y1, double x2, double y2,
        (double R, double G, double B) color,
        double lineWidth,
        string startLineEnding,
        string endLineEnding,
        double headSize)
    {
        double ox = rect.Left, oy = rect.Bottom;
        double lx1 = x1 - ox, ly1 = y1 - oy, lx2 = x2 - ox, ly2 = y2 - oy;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} RG\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} rg\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(lineWidth)} w\n1 J\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(lx1)} {Num(ly1)} m\n{Num(lx2)} {Num(ly2)} l\nS\n");

        double dx = lx2 - lx1, dy = ly2 - ly1;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double ux = len > 0 ? dx / len : 1, uy = len > 0 ? dy / len : 0;

        if (endLineEnding != "None")
            AppendArrowHead(sb, lx2, ly2, ux, uy, endLineEnding, headSize);
        if (startLineEnding != "None")
            AppendArrowHead(sb, lx1, ly1, -ux, -uy, startLineEnding, headSize);

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, rect.Width, rect.Height);
        stream["Resources"] = new PdfDictionary();
        return stream;
    }

    /// <summary>
    /// Append a triangular arrowhead at (tipX,tipY) pointing along the unit
    /// direction (dirX,dirY) — the line's own direction for an end-of-line
    /// head, or its negation for a start-of-line head. "ClosedArrow" fills
    /// the triangle; "OpenArrow" strokes just the two wings (open at the
    /// base, per the ISO 32000-2 Table 179 line-ending gallery).
    /// </summary>
    private static void AppendArrowHead(
        StringBuilder sb, double tipX, double tipY, double dirX, double dirY, string style, double size)
    {
        double px = -dirY, py = dirX; // perpendicular to the direction
        double wingSpread = size * 0.4;

        double baseX = tipX - dirX * size, baseY = tipY - dirY * size;
        double leftX = baseX + px * wingSpread, leftY = baseY + py * wingSpread;
        double rightX = baseX - px * wingSpread, rightY = baseY - py * wingSpread;

        if (style == "ClosedArrow")
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(tipX)} {Num(tipY)} m\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(leftX)} {Num(leftY)} l\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(rightX)} {Num(rightY)} l\n");
            sb.Append("h\nB\n");
        }
        else // OpenArrow
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(leftX)} {Num(leftY)} m\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(tipX)} {Num(tipY)} l\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(rightX)} {Num(rightY)} l\nS\n");
        }
    }

    // ── Polygon / PolyLine (#626, ISO 32000-2 §12.5.6.9) ─────────────────────

    /// <summary>
    /// Add a Polygon annotation — a closed multi-sided shape (ISO
    /// 32000-2:2020 §12.5.6.9, Table 178). See <see cref="AddSquareAnnotation"/>
    /// for the shared border/interior-fill parameter semantics.
    /// </summary>
    public static PdfAnnotation AddPolygonAnnotation(
        this PdfDocument document,
        int pageNumber,
        IReadOnlyList<(double X, double Y)> vertices,
        string? contents = null,
        string? author = null,
        double red = 0,
        double green = 0,
        double blue = 0,
        double borderWidth = 1,
        double? interiorRed = null,
        double? interiorGreen = null,
        double? interiorBlue = null)
        => AddPolyAnnotation(
            document, pageNumber, vertices, isClosed: true, contents, author,
            red, green, blue, borderWidth, interiorRed, interiorGreen, interiorBlue);

    /// <summary>
    /// Add a PolyLine annotation — an open multi-segment line (ISO
    /// 32000-2:2020 §12.5.6.9, Table 178). Unlike Polygon, PolyLine has no
    /// interior fill — it is always stroke-only.
    /// </summary>
    public static PdfAnnotation AddPolyLineAnnotation(
        this PdfDocument document,
        int pageNumber,
        IReadOnlyList<(double X, double Y)> vertices,
        string? contents = null,
        string? author = null,
        double red = 0,
        double green = 0,
        double blue = 0,
        double borderWidth = 1)
        => AddPolyAnnotation(
            document, pageNumber, vertices, isClosed: false, contents, author,
            red, green, blue, borderWidth, null, null, null);

    private static PdfAnnotation AddPolyAnnotation(
        PdfDocument document,
        int pageNumber,
        IReadOnlyList<(double X, double Y)> vertices,
        bool isClosed,
        string? contents,
        string? author,
        double red, double green, double blue,
        double borderWidth,
        double? interiorRed, double? interiorGreen, double? interiorBlue)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(vertices);

        int minVertices = isClosed ? 3 : 2;
        if (vertices.Count < minVertices)
            throw new ArgumentException(
                $"A {(isClosed ? "Polygon" : "PolyLine")} annotation needs at least {minVertices} vertices.",
                nameof(vertices));
        foreach (var (x, y) in vertices)
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                throw new ArgumentException("Vertex coordinates must be finite numbers.", nameof(vertices));

        ValidateColor(red, nameof(red));
        ValidateColor(green, nameof(green));
        ValidateColor(blue, nameof(blue));
        if (double.IsNaN(borderWidth) || double.IsInfinity(borderWidth) || borderWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(borderWidth),
                "Border width must be a finite, non-negative number of points.");

        var interiorSet = new[] { interiorRed, interiorGreen, interiorBlue }.Count(c => c.HasValue);
        if (interiorSet is not (0 or 3))
            throw new ArgumentException(
                "Interior color requires all three of interiorRed, interiorGreen " +
                "and interiorBlue, or none.", nameof(interiorRed));

        (double R, double G, double B)? interior = null;
        if (interiorSet == 3)
        {
            ValidateColor(interiorRed!.Value, nameof(interiorRed));
            ValidateColor(interiorGreen!.Value, nameof(interiorGreen));
            ValidateColor(interiorBlue!.Value, nameof(interiorBlue));
            interior = (interiorRed.Value, interiorGreen.Value, interiorBlue.Value);
        }

        if (borderWidth == 0 && interior == null)
            throw new ArgumentException(
                $"A {(isClosed ? "polygon" : "polyline")} with zero border width and no interior " +
                "color would be invisible. Give it a border, a fill, or both.",
                nameof(borderWidth));

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (x, y) in vertices)
        {
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }
        double pad = borderWidth / 2;
        var rect = new PdfRectangle(minX - pad, minY - pad, maxX + pad, maxY + pad);

        var annot = NewAnnotationDict(isClosed ? "Polygon" : "PolyLine", rect);

        if (!string.IsNullOrWhiteSpace(contents))
            annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));

        var verticesArr = new PdfArray();
        foreach (var (x, y) in vertices)
        {
            verticesArr.Add(x);
            verticesArr.Add(y);
        }
        annot["Vertices"] = verticesArr;

        annot["C"] = new PdfArray(new PdfReal(red), new PdfReal(green), new PdfReal(blue));
        if (interior is { } ic)
            annot["IC"] = new PdfArray(new PdfReal(ic.R), new PdfReal(ic.G), new PdfReal(ic.B));

        var bs = new PdfDictionary();
        bs.SetName("Type", "Border");
        bs.SetNumber("W", borderWidth);
        bs.SetName("S", "S");
        annot["BS"] = bs;

        // Baked normal appearance so third-party viewers draw the same pixels.
        var apStream = BuildPolyAppearanceStream(rect, vertices, isClosed, (red, green, blue), interior, borderWidth);
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(apStream);
        annot["AP"] = ap;

        return AttachAnnotation(document, pageNumber, annot);
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a Polygon/PolyLine annotation
    /// — a single path visiting every vertex in order, closed with <c>h</c>
    /// for Polygon, left open for PolyLine.
    /// </summary>
    private static PdfStream BuildPolyAppearanceStream(
        PdfRectangle rect,
        IReadOnlyList<(double X, double Y)> vertices,
        bool isClosed,
        (double R, double G, double B) stroke,
        (double R, double G, double B)? interior,
        double borderWidth)
    {
        double ox = rect.Left, oy = rect.Bottom;
        var sb = new StringBuilder();
        if (interior is { } ic)
            sb.Append(CultureInfo.InvariantCulture, $"{Num(ic.R)} {Num(ic.G)} {Num(ic.B)} rg\n");
        if (borderWidth > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(stroke.R)} {Num(stroke.G)} {Num(stroke.B)} RG\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n1 j\n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"{Num(vertices[0].X - ox)} {Num(vertices[0].Y - oy)} m\n");
        for (int i = 1; i < vertices.Count; i++)
            sb.Append(CultureInfo.InvariantCulture, $"{Num(vertices[i].X - ox)} {Num(vertices[i].Y - oy)} l\n");
        if (isClosed)
            sb.Append("h\n");

        sb.Append(interior != null
            ? (borderWidth > 0 ? "B\n" : "f\n")
            : "S\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, rect.Width, rect.Height);
        stream["Resources"] = new PdfDictionary();
        return stream;
    }

    // ── Stamp (#626, ISO 32000-2 §12.5.6.12) ─────────────────────────────────

    /// <summary>
    /// The standard rubber-stamp names defined in ISO 32000-2:2020 §12.5.6.12
    /// (Table 181) that <see cref="AddStampAnnotation"/> accepts for
    /// <c>stampName</c>.
    /// </summary>
    public static IReadOnlyList<string> StandardStampNames { get; } =
    [
        "Approved", "Experimental", "NotApproved", "AsIs", "Expired",
        "NotForPublicRelease", "Confidential", "Sold", "Departmental",
        "TopSecret", "Draft", "ForComment", "Final", "ForPublicRelease",
        "InformationOnly"
    ];

    private static readonly HashSet<string> StandardStampNameSet =
        new(StandardStampNames, StringComparer.Ordinal);

    private static readonly HashSet<string> NegativeStampNames = new(StringComparer.Ordinal)
        { "NotApproved", "Expired", "NotForPublicRelease", "Confidential", "TopSecret", "Draft" };

    private static readonly HashSet<string> PositiveStampNames = new(StringComparer.Ordinal)
        { "Approved", "Final", "Sold", "ForPublicRelease" };

    /// <summary>
    /// Add a Stamp annotation using one of the standard rubber-stamp names
    /// (ISO 32000-2:2020 §12.5.6.12, Table 181).
    /// </summary>
    /// <remarks>
    /// excise has no bundled stamp icon artwork, so the baked <c>/AP /N</c>
    /// appearance draws a bordered box with the stamp name as bold, centered
    /// text in a color matching common reviewer convention (red for
    /// negative/urgent stamps such as "Confidential"/"Draft"/"Expired", green
    /// for positive ones such as "Approved"/"Final", blue otherwise) — not
    /// Acrobat's own icon artwork, but every ISO-conforming viewer renders the
    /// exact same pixels, which is the property #626 cares about. For a
    /// company logo or other custom artwork use
    /// <see cref="AddImageStampAnnotation"/> instead.
    /// </remarks>
    /// <param name="stampName">One of <see cref="StandardStampNames"/>.</param>
    public static PdfAnnotation AddStampAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        string stampName,
        string? contents = null,
        string? author = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ValidateRect(rect);
        if (string.IsNullOrWhiteSpace(stampName) || !StandardStampNameSet.Contains(stampName))
            throw new ArgumentException(
                $"\"{stampName}\" is not a standard stamp name. Supported: " +
                string.Join(", ", StandardStampNames) + ".",
                nameof(stampName));

        var normalized = rect.Normalize();
        var annot = NewAnnotationDict("Stamp", normalized);
        annot.SetName("Name", stampName);

        if (!string.IsNullOrWhiteSpace(contents))
            annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));

        var color = StampColor(stampName);
        annot["C"] = new PdfArray(new PdfReal(color.R), new PdfReal(color.G), new PdfReal(color.B));

        var apStream = BuildStampAppearanceStream(document, normalized, stampName, color);
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(apStream);
        annot["AP"] = ap;

        return AttachAnnotation(document, pageNumber, annot);
    }

    private static (double R, double G, double B) StampColor(string stampName) =>
        NegativeStampNames.Contains(stampName) ? (0.8, 0, 0) :
        PositiveStampNames.Contains(stampName) ? (0, 0.55, 0) :
        (0, 0.3, 0.7);

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a standard-name Stamp: a
    /// stroked border plus the stamp name as bold Helvetica, sized to fit the
    /// box (bounded by both width and height) and centered.
    /// </summary>
    private static PdfStream BuildStampAppearanceStream(
        PdfDocument document, PdfRectangle rect, string label, (double R, double G, double B) color)
    {
        double w = rect.Width, h = rect.Height;
        double borderWidth = Math.Max(1, Math.Min(w, h) * 0.04);
        double inset = borderWidth / 2;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} RG\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(inset)} {Num(inset)} {Num(w - 2 * inset)} {Num(h - 2 * inset)} re S\n");

        var unitFont = PdfFont.HelveticaBold(1);
        double widthAt1 = Math.Max(0.001, unitFont.MeasureWidth(label));
        double fontSizeByWidth = (w * 0.85) / widthAt1;
        double fontSizeByHeight = h * 0.4;
        double fontSize = Math.Max(4, Math.Min(fontSizeByWidth, fontSizeByHeight));
        var sized = PdfFont.HelveticaBold(fontSize);
        double textWidth = sized.MeasureWidth(label);
        double x = Math.Max(0, (w - textWidth) / 2);
        double y = h / 2 - fontSize * 0.35;

        sb.Append("BT\n");
        sb.Append(CultureInfo.InvariantCulture, $"/HelvB {Num(fontSize)} Tf\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} rg\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(x)} {Num(y)} Td\n");
        sb.Append(sized.EncodeString(label)).Append(" Tj\n");
        sb.Append("ET\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);

        var helvBold = new PdfDictionary();
        helvBold.SetName("Type", "Font");
        helvBold.SetName("Subtype", "Type1");
        helvBold.SetName("BaseFont", "Helvetica-Bold");
        helvBold.SetName("Encoding", "WinAnsiEncoding");

        var fonts = new PdfDictionary();
        fonts["HelvB"] = document.AddIndirectObject(helvBold);
        var resources = new PdfDictionary();
        resources["Font"] = fonts;
        stream["Resources"] = resources;

        return stream;
    }

    /// <summary>
    /// Add a Stamp annotation whose appearance is a caller-supplied raster
    /// image (e.g. a company logo) rather than one of the standard names
    /// (ISO 32000-2:2020 §12.5.6.12).
    /// </summary>
    /// <remarks>
    /// The image is embedded as an uncompressed DeviceRGB Image XObject
    /// referenced from the baked <c>/AP /N</c> Form XObject, so every
    /// ISO-conforming viewer draws the exact same pixels (#626) — deliberately
    /// no dependency on an external image codec (JPEG/PNG decoding); callers
    /// that already have decoded pixels (e.g. from SkiaSharp in the GUI layer)
    /// can pass them straight through.
    /// </remarks>
    /// <param name="document">Target document.</param>
    /// <param name="pageNumber">1-based page number.</param>
    /// <param name="rect">Annotation rectangle in PDF points (Y-up); the
    /// image is stretched to fill it.</param>
    /// <param name="rgbPixels">Top-down, row-major RGB24 pixel data: exactly
    /// <c>pixelWidth * pixelHeight * 3</c> bytes, 3 bytes (R,G,B) per pixel,
    /// no padding between rows.</param>
    /// <param name="pixelWidth">Image width in pixels.</param>
    /// <param name="pixelHeight">Image height in pixels.</param>
    /// <param name="alphaPixels">
    /// Optional 8-bit opacity, one byte per pixel in the same top-down row-major order
    /// (0 transparent, 255 opaque), written as the image's <c>/SMask</c> (ISO 32000-2
    /// §11.6.5.3) so a PNG with a transparent background, a signature above all, sits on
    /// the page instead of in a box. Null gives a fully opaque image.
    /// </param>
    public static PdfAnnotation AddImageStampAnnotation(
        this PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        byte[] rgbPixels,
        int pixelWidth,
        int pixelHeight,
        string? contents = null,
        string? author = null,
        byte[]? alphaPixels = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(rgbPixels);
        ValidateRect(rect);

        if (pixelWidth <= 0 || pixelHeight <= 0)
            throw new ArgumentException("Image dimensions must be positive.", nameof(pixelWidth));
        long expected = (long)pixelWidth * pixelHeight * 3;
        if (rgbPixels.LongLength != expected)
            throw new ArgumentException(
                $"rgbPixels must be exactly pixelWidth*pixelHeight*3 bytes ({expected}), " +
                $"got {rgbPixels.LongLength}.",
                nameof(rgbPixels));
        long expectedAlpha = (long)pixelWidth * pixelHeight;
        if (alphaPixels != null && alphaPixels.LongLength != expectedAlpha)
            throw new ArgumentException(
                $"alphaPixels must be exactly pixelWidth*pixelHeight bytes ({expectedAlpha}), " +
                $"got {alphaPixels.LongLength}.",
                nameof(alphaPixels));

        var normalized = rect.Normalize();
        var annot = NewAnnotationDict("Stamp", normalized);

        if (!string.IsNullOrWhiteSpace(contents))
            annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));

        var apStream = BuildImageStampAppearanceStream(document, normalized, rgbPixels, pixelWidth, pixelHeight, alphaPixels);
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(apStream);
        annot["AP"] = ap;

        return AttachAnnotation(document, pageNumber, annot);
    }

    /// <summary>A Stamp drawn by the caller's own form XObject (#2588).</summary>
    internal static PdfAnnotation AddStampAnnotation(
        this PdfDocument document, int pageNumber, PdfRectangle rect, PdfStream appearance, string contents)
    {
        ValidateRect(rect);
        var annot = NewAnnotationDict("Stamp", rect);
        annot.SetString("Contents", contents);
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));
        annot["AP"] = new PdfDictionary { ["N"] = document.AddIndirectObject(appearance) };
        return AttachAnnotation(document, pageNumber, annot);
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a custom image Stamp: an
    /// uncompressed DeviceRGB Image XObject, drawn full-bleed into the
    /// <c>/BBox</c> via the standard <c>cx 0 0 cy 0 0 cm /Im0 Do</c> unit-square
    /// mapping (§8.9.5.2).
    /// </summary>
    private static PdfStream BuildImageStampAppearanceStream(
        PdfDocument document, PdfRectangle rect, byte[] rgbPixels, int pixelWidth, int pixelHeight,
        byte[]? alphaPixels = null)
    {
        double w = rect.Width, h = rect.Height;

        var imageRef = PdfImageXObject.AddRgb(document, rgbPixels, pixelWidth, pixelHeight, alphaPixels);

        var sb = new StringBuilder();
        sb.Append("q\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(w)} 0 0 {Num(h)} 0 0 cm\n");
        sb.Append("/Im0 Do\n");
        sb.Append("Q\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);

        var xobjects = new PdfDictionary();
        xobjects["Im0"] = imageRef;
        var resources = new PdfDictionary();
        resources["XObject"] = xobjects;
        stream["Resources"] = resources;

        return stream;
    }

    // ── Edit / delete existing annotations (#626) ────────────────────────────

    /// <summary>
    /// Update an existing annotation's <c>/Contents</c> (comment/body text) in
    /// place. Pass <c>null</c> to remove the entry. Also refreshes <c>/M</c>
    /// (last-modified date, §12.5.2 Table 164's edit-tracking convention).
    /// </summary>
    public static void SetAnnotationContents(this PdfAnnotation annotation, string? contents)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (contents == null)
            annotation.RawDictionary.Remove("Contents");
        else
            annotation.RawDictionary.SetString("Contents", contents);
        annotation.RawDictionary.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Update an existing annotation's <c>/C</c> color in place (border/stroke
    /// color for shapes and lines, icon color for Text, background for
    /// FreeText). Does not touch <c>/IC</c> (interior fill) or repaint any
    /// existing <c>/AP</c> appearance stream — callers that need the baked
    /// pixels to match should re-author the annotation instead.
    /// </summary>
    public static void SetAnnotationColor(this PdfAnnotation annotation, double red, double green, double blue)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        ValidateColor(red, nameof(red));
        ValidateColor(green, nameof(green));
        ValidateColor(blue, nameof(blue));
        annotation.RawDictionary["C"] = new PdfArray(new PdfReal(red), new PdfReal(green), new PdfReal(blue));
        annotation.RawDictionary.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Lock or unlock an annotation (§12.5.3 Table 167): locking sets Locked and
    /// LockedContents, so neither the annotation nor its text can be changed; unlocking
    /// clears both. Every other bit of <c>/F</c> is kept, and <c>/M</c> is refreshed.
    /// Returns the <c>/F</c> value it replaced, for undo (#2508).
    /// </summary>
    public static int SetAnnotationLocked(this PdfAnnotation annotation, bool locked)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var before = annotation.RawDictionary.GetInt("F", 0);
        const int lockBits = (int)(PdfAnnotationFlags.Locked | PdfAnnotationFlags.LockedContents);
        annotation.RawDictionary.SetInt("F", locked ? before | lockBits : before & ~lockBits);
        annotation.RawDictionary.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));
        return before;
    }

    /// <summary>
    /// Update an existing annotation's <c>/CA</c> constant opacity in place
    /// (ISO 32000-2:2020 §12.5.2 Table 164). 0 is fully transparent, 1 (the
    /// default when absent) is fully opaque.
    /// </summary>
    public static void SetAnnotationOpacity(this PdfAnnotation annotation, double opacity)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (double.IsNaN(opacity) || opacity < 0 || opacity > 1)
            throw new ArgumentOutOfRangeException(nameof(opacity), "Opacity must be between 0 and 1.");
        annotation.RawDictionary.SetNumber("CA", opacity);
        annotation.RawDictionary.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Remove an annotation from a page's <c>/Annots</c> array.
    /// </summary>
    /// <remarks>
    /// The underlying indirect object stays in memory, so putting the same
    /// reference back in <c>/Annots</c> restores it. The writer saves only
    /// reachable objects, and at save every other reference to an annotation no
    /// page lists any more (a reply's <c>/IRT</c>, a structure element's
    /// <c>/OBJR</c>, the form's field tree) is cut, so the deleted annotation
    /// is not in the saved file (#2012).
    /// </remarks>
    /// <returns><c>true</c> if the annotation was found and removed;
    /// <c>false</c> if it wasn't on that page's /Annots array (already
    /// removed, or belongs to a different page).</returns>
    public static bool RemoveAnnotation(this PdfDocument document, int pageNumber, PdfAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(annotation);

        var page = document.GetPage(pageNumber);
        var annotsObj = page.Dictionary.GetOptional("Annots");
        if (annotsObj == null || document.Resolve(annotsObj) is not PdfArray annots)
            return false;

        // A /Text annotation's linked /Popup (§12.5.6.14, AddTextAnnotation's
        // withPopup:true) is a SEPARATE /Annots entry. Removing only the note
        // would leave an orphaned Popup with a dangling /Parent — collect both
        // dictionaries up front so undoing a placed sticky note removes it
        // whole, not half of it.
        var targets = new List<PdfDictionary> { annotation.RawDictionary };
        if (annotation.RawDictionary.GetOptional("Popup") is { } popupRef &&
            document.Resolve(popupRef) is PdfDictionary popup)
        {
            targets.Add(popup);
        }

        var removedAny = false;
        for (int i = annots.Count - 1; i >= 0; i--)
        {
            if (document.Resolve(annots[i]) is PdfDictionary d &&
                targets.Any(t => ReferenceEquals(t, d)))
            {
                if (annots[i] is PdfReference removedRef)
                    document.Pages.RecordRemovedAnnotation(removedRef.ObjectNum);
                annots.RemoveAt(i);
                removedAny = true;
            }
        }
        return removedAny;
    }

    // ── Reply threads (#626, ISO 32000-2 §12.5.6.2 — /IRT and /RT) ───────────

    /// <summary>
    /// Turn <paramref name="reply"/> into a reply to <paramref name="parent"/>
    /// by setting <c>/IRT</c> (in-reply-to — an indirect reference to the
    /// parent annotation) and <c>/RT</c> (reply type).
    /// </summary>
    /// <remarks>
    /// Both annotations must already be attached to <paramref name="document"/>
    /// (created through one of the <c>Add*Annotation</c> methods, or
    /// imported) — <c>/IRT</c> needs the parent's real indirect object
    /// reference, which only exists once it has been written into the
    /// document.
    /// </remarks>
    /// <param name="replyType">"R" (the default — a visible threaded reply)
    /// or "Group" (groups the annotations without implying a reply
    /// relationship, per Table 173).</param>
    /// <exception cref="InvalidOperationException"><paramref name="parent"/>
    /// is not a top-level indirect object of <paramref name="document"/>.</exception>
    public static void SetReplyTo(
        this PdfAnnotation reply, PdfDocument document, PdfAnnotation parent, string replyType = "R")
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(parent);
        if (replyType is not ("R" or "Group"))
            throw new ArgumentException("Reply type must be \"R\" or \"Group\".", nameof(replyType));

        var parentRef = document.GetReferenceTo(parent.RawDictionary)
            ?? throw new InvalidOperationException(
                "The parent annotation is not an indirect object of this document yet " +
                "— attach it first with one of the Add*Annotation methods.");

        reply.RawDictionary["IRT"] = parentRef;
        reply.RawDictionary.SetName("RT", replyType);
    }

    /// <summary>
    /// Reply to <paramref name="parent"/> with a Text annotation of its own (§12.5.6.2, #2372).
    /// Table 172 has readers show replies as a thread and not individually, so the reply sits on
    /// the parent's <c>/Rect</c> with an appearance that draws nothing.
    /// </summary>
    public static PdfAnnotation AddReply(
        this PdfDocument document, int pageNumber, PdfAnnotation parent, string contents, string? author = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(parent);
        if (string.IsNullOrWhiteSpace(contents))
            throw new ArgumentException("Annotation contents must not be empty.", nameof(contents));

        var annot = NewReplyDict(document, pageNumber, parent, contents, author);
        annot.SetInt("F", (int)(PdfAnnotationFlags.Print | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate));
        return AttachAnnotation(document, pageNumber, annot);
    }

    /// <summary>
    /// Set the review state of <paramref name="target"/> (§12.5.6.3): a hidden Text annotation with
    /// <c>/State</c> and <c>/StateModel</c>, in reply to the target, or to the state
    /// <paramref name="author"/> set on it before. Without an author no <c>/T</c> is written (#2509).
    /// </summary>
    public static PdfAnnotation SetReviewState(
        this PdfDocument document, int pageNumber, PdfAnnotation target, PdfReviewState state, string? author = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(target);

        var by = string.IsNullOrWhiteSpace(author) ? null : author;
        var parent = target;
        // States are appended, so one pass in document order follows the author's chain to its end.
        foreach (var candidate in document.GetPage(pageNumber).GetAnnotations())
            if (PdfCommentInventory.ReviewStateOf(candidate) != null && candidate.Author == by
                && document.Resolve(candidate.RawDictionary.GetOptional("IRT") ?? PdfNull.Instance) is PdfDictionary inReplyTo
                && ReferenceEquals(inReplyTo, parent.RawDictionary))
            {
                parent = candidate;
            }

        var annot = NewReplyDict(
            document, pageNumber, parent, by == null ? $"{state}" : $"{state} set by {by}", by);
        annot.SetInt("F", (int)(PdfAnnotationFlags.Hidden | PdfAnnotationFlags.Print
            | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate));
        annot.SetString("StateModel", "Review");
        annot.SetString("State", state.ToString());
        return AttachAnnotation(document, pageNumber, annot);
    }

    private static PdfDictionary NewReplyDict(
        PdfDocument document, int pageNumber, PdfAnnotation parent, string contents, string? author)
    {
        var parentRef = document.GetReferenceTo(parent.RawDictionary)
            ?? MakeIndirect(document, pageNumber, parent.RawDictionary);

        // A Text annotation may have an empty /Rect (§12.5.6.4); the reply's covers the icon it draws.
        var rect = parent.Rect.Normalize();
        if (rect.Width <= 0 || rect.Height <= 0)
            rect = new PdfRectangle(rect.Left, rect.Top - PdfAnnotation.TextIconSize, rect.Left + PdfAnnotation.TextIconSize, rect.Top);

        var annot = NewAnnotationDict("Text", rect);
        annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));
        annot.SetName("Name", "Comment");
        annot["IRT"] = parentRef;
        annot.SetName("RT", "R");

        var nothing = new PdfStream(Array.Empty<byte>());
        nothing.SetName("Type", "XObject");
        nothing.SetName("Subtype", "Form");
        nothing.SetInt("FormType", 1);
        nothing["BBox"] = PdfArray.FromRectangle(0, 0, rect.Width, rect.Height);
        nothing["Resources"] = new PdfDictionary();
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(nothing);
        annot["AP"] = ap;
        return annot;
    }

    /// <summary>Give an annotation written directly in <c>/Annots</c> the object number an <c>/IRT</c> needs.</summary>
    private static PdfReference MakeIndirect(PdfDocument document, int pageNumber, PdfDictionary annotation)
    {
        if (document.Resolve(document.GetPage(pageNumber).Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is PdfArray annots)
            for (var i = 0; i < annots.Count; i++)
                if (ReferenceEquals(annots[i], annotation))
                {
                    var reference = document.AddIndirectObject(annotation);
                    annots[i] = reference;
                    return reference;
                }

        throw new InvalidOperationException($"The annotation replied to is not on page {pageNumber}.");
    }

    /// <summary>
    /// Remove an annotation with every reply to it, state and grouped annotation
    /// (<c>/IRT</c>, directly or through another reply), as <see cref="RemoveAnnotation"/> does one.
    /// A reply left behind would lose its <c>/IRT</c> at save and turn into a stray note (#2372).
    /// </summary>
    /// <returns>Whether <paramref name="annotation"/> itself was on the page.</returns>
    public static bool RemoveAnnotationThread(this PdfDocument document, int pageNumber, PdfAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(annotation);

        var thread = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { annotation.RawDictionary };
        var others = document.GetPage(pageNumber).GetAnnotations()
            .Where(a => a.RawDictionary.GetOptional("IRT") != null).ToList();
        bool grew;
        do
        {
            grew = false;
            foreach (var other in others)
                if (document.Resolve(other.RawDictionary.GetOptional("IRT")!) is PdfDictionary parent && thread.Contains(parent))
                    grew |= thread.Add(other.RawDictionary);
        }
        while (grew);

        foreach (var other in others)
            if (!ReferenceEquals(other.RawDictionary, annotation.RawDictionary) && thread.Contains(other.RawDictionary))
                document.RemoveAnnotation(pageNumber, other);
        return document.RemoveAnnotation(pageNumber, annotation);
    }

    private static PdfAnnotation AddShapeAnnotation(
        PdfDocument document,
        int pageNumber,
        PdfRectangle rect,
        bool isEllipse,
        string? contents,
        string? author,
        double red,
        double green,
        double blue,
        double borderWidth,
        double? interiorRed,
        double? interiorGreen,
        double? interiorBlue)
    {
        ArgumentNullException.ThrowIfNull(document);
        ValidateRect(rect);
        ValidateColor(red, nameof(red));
        ValidateColor(green, nameof(green));
        ValidateColor(blue, nameof(blue));

        if (double.IsNaN(borderWidth) || double.IsInfinity(borderWidth) || borderWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(borderWidth),
                "Border width must be a finite, non-negative number of points.");

        var interiorSet = new[] { interiorRed, interiorGreen, interiorBlue }
            .Count(c => c.HasValue);
        if (interiorSet is not (0 or 3))
            throw new ArgumentException(
                "Interior color requires all three of interiorRed, interiorGreen " +
                "and interiorBlue, or none.", nameof(interiorRed));

        (double R, double G, double B)? interior = null;
        if (interiorSet == 3)
        {
            ValidateColor(interiorRed!.Value, nameof(interiorRed));
            ValidateColor(interiorGreen!.Value, nameof(interiorGreen));
            ValidateColor(interiorBlue!.Value, nameof(interiorBlue));
            interior = (interiorRed.Value, interiorGreen.Value, interiorBlue.Value);
        }

        if (borderWidth == 0 && interior == null)
            throw new ArgumentException(
                "A shape annotation with zero border width and no interior color " +
                "would be invisible. Give it a border, a fill, or both.",
                nameof(borderWidth));

        var normalized = rect.Normalize();
        var annot = NewAnnotationDict(isEllipse ? "Circle" : "Square", normalized);

        if (!string.IsNullOrWhiteSpace(contents))
            annot.SetString("Contents", contents);
        if (!string.IsNullOrWhiteSpace(author))
            annot.SetString("T", author);

        // Markup annotations carry /CreationDate (§12.5.6.2 Table 172).
        annot.SetString("CreationDate", PdfDate.Format(DateTimeOffset.UtcNow));

        annot["C"] = new PdfArray(
            new PdfReal(red), new PdfReal(green), new PdfReal(blue));
        if (interior is { } ic)
            annot["IC"] = new PdfArray(
                new PdfReal(ic.R), new PdfReal(ic.G), new PdfReal(ic.B));

        var bs = new PdfDictionary();
        bs.SetName("Type", "Border");
        bs.SetNumber("W", borderWidth);
        bs.SetName("S", "S");
        annot["BS"] = bs;

        // Baked normal appearance so third-party viewers draw the same pixels.
        var apStream = BuildShapeAppearanceStream(
            normalized, isEllipse, (red, green, blue), interior, borderWidth);
        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(apStream);
        annot["AP"] = ap;

        return AttachAnnotation(document, pageNumber, annot);
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a Square or Circle annotation
    /// (§12.5.5 appearance streams). The stream draws in a local space whose
    /// <c>/BBox</c> is <c>[0 0 w h]</c>; viewers map that box onto the
    /// annotation's <c>/Rect</c>. Geometry is inset by half the border width so
    /// the stroke lies fully inside the BBox and nothing is clipped away.
    /// </summary>
    private static PdfStream BuildShapeAppearanceStream(
        PdfRectangle rect,
        bool isEllipse,
        (double R, double G, double B) stroke,
        (double R, double G, double B)? interior,
        double borderWidth)
    {
        double w = rect.Width;
        double h = rect.Height;

        // Inset the path by half the stroke width, but never so far that the
        // shape inverts — an oversized border degrades gracefully instead of
        // producing a negative-extent rectangle.
        double inset = Math.Min(borderWidth / 2, Math.Min(w, h) / 2 * 0.999);

        var sb = new StringBuilder();
        if (interior is { } ic)
            sb.Append(CultureInfo.InvariantCulture, $"{Num(ic.R)} {Num(ic.G)} {Num(ic.B)} rg\n");
        if (borderWidth > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(stroke.R)} {Num(stroke.G)} {Num(stroke.B)} RG\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n");
        }

        if (isEllipse)
            AppendEllipsePath(sb, inset, inset, w - inset, h - inset);
        else
            sb.Append(CultureInfo.InvariantCulture, $"{Num(inset)} {Num(inset)} {Num(w - 2 * inset)} {Num(h - 2 * inset)} re\n");

        // Paint operator: fill+stroke, fill only, or stroke only.
        sb.Append(interior != null
            ? (borderWidth > 0 ? "B\n" : "f\n")
            : "S\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);
        stream["Resources"] = new PdfDictionary();
        return stream;
    }

    /// <summary>
    /// Append a four-arc cubic Bézier approximation of the ellipse inscribed
    /// in the box (x0,y0)–(x1,y1), closed with <c>h</c>. Standard circle
    /// constant κ = 4(√2−1)/3 ≈ 0.5523 — the same approximation every PDF
    /// producer uses; the radial error is under 0.02% of the radius.
    /// </summary>
    private static void AppendEllipsePath(
        StringBuilder sb, double x0, double y0, double x1, double y1)
    {
        const double Kappa = 0.5522847498307936;
        double cx = (x0 + x1) / 2;
        double cy = (y0 + y1) / 2;
        double rx = (x1 - x0) / 2;
        double ry = (y1 - y0) / 2;
        double ox = rx * Kappa;
        double oy = ry * Kappa;

        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx + rx)} {Num(cy)} m\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx + rx)} {Num(cy + oy)} {Num(cx + ox)} {Num(cy + ry)} {Num(cx)} {Num(cy + ry)} c\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx - ox)} {Num(cy + ry)} {Num(cx - rx)} {Num(cy + oy)} {Num(cx - rx)} {Num(cy)} c\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx - rx)} {Num(cy - oy)} {Num(cx - ox)} {Num(cy - ry)} {Num(cx)} {Num(cy - ry)} c\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx + ox)} {Num(cy - ry)} {Num(cx + rx)} {Num(cy - oy)} {Num(cx + rx)} {Num(cy)} c\n");
        sb.Append("h\n");
    }

    private static string Num(double value) => PdfNumberFormatter.Format(value);

    private static PdfDictionary NewAnnotationDict(string subtype, PdfRectangle rect)
    {
        var normalized = rect.Normalize();
        var annot = new PdfDictionary();
        annot.SetName("Type", "Annot");
        annot.SetName("Subtype", subtype);
        annot["Rect"] = PdfArray.FromRectangle(
            normalized.Left,
            normalized.Bottom,
            normalized.Right,
            normalized.Top);
        annot.SetInt("F", (int)PdfAnnotationFlags.Print);
        annot.SetString("NM", $"excise-{Guid.NewGuid():N}");
        annot.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));
        return annot;
    }

    internal static PdfAnnotation AttachAnnotation(PdfDocument document, int pageNumber, PdfDictionary annot)
    {
        var page = document.GetPage(pageNumber);
        var pageRef = document.GetPageReference(pageNumber);
        if (pageRef != null)
            annot["P"] = pageRef;

        var annotRef = document.AddIndirectObject(annot);
        var annots = GetOrCreateAnnotsArray(document, page.Dictionary);
        annots.Add(annotRef);

        var annotations = page.GetAnnotations();
        return annotations.LastOrDefault(a => ReferenceEquals(a.RawDictionary, annot)) ?? annotations[^1];
    }

    /// <summary>
    /// Same as <see cref="AttachAnnotation"/>, plus a linked <c>/Popup</c>
    /// (§12.5.6.14) as a SEPARATE <c>/Annots</c> entry: <c>/Parent</c> on the
    /// popup points back at the note, <c>/Popup</c> on the note points at the
    /// popup, and both carry <c>/Open</c> so an interactive viewer can show
    /// the comment window without synthesising one from just the icon.
    /// </summary>
    internal static PdfAnnotation AttachTextAnnotationWithPopup(
        PdfDocument document, int pageNumber, PdfDictionary textAnnot, bool open,
        PdfRectangle popupRect)
    {
        var page = document.GetPage(pageNumber);
        var pageRef = document.GetPageReference(pageNumber);
        if (pageRef != null)
            textAnnot["P"] = pageRef;

        var textRef = document.AddIndirectObject(textAnnot);

        // #1797: the popup's position is independent of the note's own /Rect
        // by spec design (§12.5.6.14) — excise's OWN viewer now reads it
        // (SkiaRenderer.RenderDefaultAppearance) to draw the resting card
        // wherever it was last dragged to, while textRect (the note's TRUE
        // anchor) never moves. A caller with no opinion passes textRect back
        // as popupRect — the popup starts exactly where the note is placed.
        var popupRef = AddPopup(document, textAnnot, textRef, popupRect, open, pageRef);

        var annots = GetOrCreateAnnotsArray(document, page.Dictionary);
        annots.Add(textRef);
        annots.Add(popupRef);

        return page.GetAnnotations().LastOrDefault(a => ReferenceEquals(a.RawDictionary, textAnnot))
            ?? page.GetAnnotations().First(a => ReferenceEquals(a.RawDictionary, textAnnot));
    }

    /// <summary>A new /Popup linked with its note both ways; the caller lists it in the page's /Annots.</summary>
    private static PdfObject AddPopup(
        PdfDocument document, PdfDictionary textAnnot, PdfObject textRef, PdfRectangle popupRect, bool open, PdfObject? pageRef)
    {
        var popup = NewAnnotationDict("Popup", popupRect);
        popup.SetBool("Open", open);
        popup["Parent"] = textRef;
        if (pageRef != null)
            popup["P"] = pageRef;

        var popupRef = document.AddIndirectObject(popup);
        textAnnot["Popup"] = popupRef;
        return popupRef;
    }

    private static PdfArray GetOrCreateAnnotsArray(PdfDocument document, PdfDictionary pageDict)
    {
        var annotsObj = pageDict.GetOptional("Annots");
        if (annotsObj == null)
        {
            var created = new PdfArray();
            pageDict["Annots"] = created;
            return created;
        }

        if (document.Resolve(annotsObj) is PdfArray existing)
            return existing;

        var replacement = new PdfArray();
        pageDict["Annots"] = replacement;
        return replacement;
    }

    private static void ValidateRect(PdfRectangle rect)
    {
        var normalized = rect.Normalize();
        if (normalized.Width <= 0 || normalized.Height <= 0)
            throw new ArgumentException("Annotation rectangle must have positive width and height.", nameof(rect));
    }

    private static void ValidateColor(double value, string name)
    {
        if (value is < 0 or > 1 || double.IsNaN(value))
            throw new ArgumentOutOfRangeException(name, "Color components must be between 0 and 1.");
    }
}
