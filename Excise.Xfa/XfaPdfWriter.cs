using System.Text;
using System.Xml.Linq;
using Excise.Content;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Objects.Primitives;

namespace Excise.Xfa;

/// <summary>
/// A field's value drawn apart from its page (#2028): content-stream operators in page coordinates,
/// clipped to the field box, using the page's resources. For a check button it is the mark, its
/// on appearance whatever the current state.
/// </summary>
internal sealed record XfaFieldValueDrawing(string Content, bool IsCheckMark);

/// <summary>
/// Turns laid-out pages into ordinary PDF pages: base-14 text, paths and
/// fills in one content stream per page. The existing renderer, extractor,
/// search and redaction read these pages like any others.
/// </summary>
internal sealed class XfaPdfWriter
{
    private readonly PdfDocument _document;
    private readonly XfaBudget _budget;
    private readonly XfaReport _report;
    private readonly IXfaImageDecoder? _imageDecoder;

    public XfaPdfWriter(PdfDocument document, XfaBudget budget, XfaReport report, IXfaImageDecoder? imageDecoder = null)
    {
        _document = document;
        _budget = budget;
        _report = report;
        _imageDecoder = imageDecoder;
    }

    /// <summary>
    /// The system Unicode font for this layout (#1577), made on first use. One instance
    /// per layout, so its subset holds exactly the glyphs the form's pages draw.
    /// </summary>
    private (PdfFont Font, PdfReference Resource)? FallbackFont()
    {
        if (!_fallbackTried)
        {
            _fallbackTried = true;
            _fallback = (_document.XfaFallbackEmbedding ??= new XfaFallbackEmbedding(_document)).Begin();
        }
        return _fallback;
    }

    private (PdfFont Font, PdfReference Resource)? _fallback;
    private bool _fallbackTried;

    /// <summary>Forget the fallback font of a layout that failed: no page shows it.</summary>
    public void Abandon()
    {
        if (_fallback != null)
            _document.XfaFallbackEmbedding!.Abandon();
    }

    /// <summary>
    /// With <c>separateFieldValues</c> (#2028, XFA Phase 3 S1): each field's value (text, list items,
    /// comb cells, image, a check button's mark) drawn apart from the page, keyed by form node and
    /// layout page index, for the generated widget's appearance. The page keeps borders, captions and
    /// the field chrome (decision 10). Content is in page coordinates and uses the page's resources.
    /// </summary>
    public Dictionary<(XfaFormNode Node, int Page), XfaFieldValueDrawing> FieldValues { get; } = new();

    private readonly bool _separateFieldValues;
    private readonly List<(PdfPage Page, PageContent Content)> _written = new();

    public XfaPdfWriter(
        PdfDocument document, XfaBudget budget, XfaReport report, IXfaImageDecoder? imageDecoder, bool separateFieldValues)
        : this(document, budget, report, imageDecoder)
    {
        _separateFieldValues = separateFieldValues;
    }

    /// <summary>
    /// One PDF page per laid-out page; returns them. Laid-out page <c>i</c> is written into
    /// <paramref name="reuse"/>[i] when there is one (#2029: a re-layout keeps each page dictionary, so
    /// outlines, links and annotations that point at it stay valid; its size, content and resources are
    /// replaced) and into a new page appended to the document otherwise. Without separated field values
    /// the content streams are final; with them, <see cref="Finish"/> writes them.
    /// </summary>
    public List<PdfPage> Write(IReadOnlyList<XfaPage> pages, IReadOnlyList<PdfPage>? reuse = null)
    {
        var result = new List<PdfPage>(pages.Count);
        for (int i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var pdfPage = reuse != null && i < reuse.Count
                ? Reset(reuse[i], page.Area.Width, page.Area.Height)
                : _document.Pages.AddBlank(page.Area.Width, page.Area.Height);
            var content = new PageContent(pdfPage, page.Area.Height, FallbackFont);
            foreach (var paint in page.Paints)
            {
                _budget.Tick();
                if (paint.DecorationOnly)
                {
                    DrawBorder(content, paint.Rect, XfaBorderSpec.From(paint.Box.Node.Element.Child("border")));
                }
                else if (paint.Box.Leaf is { } leaf)
                {
                    var value = _separateFieldValues && leaf.IsField
                        ? new PageContent(pdfPage, page.Area.Height, FallbackFont)
                        : null;
                    DrawLeaf(content, leaf, paint.Rect, value);
                    if (value != null)
                        FieldValues[(leaf.Node, i)] = new XfaFieldValueDrawing(value.ToString(), leaf.WidgetKind == "checkButton");
                }
            }

            _written.Add((pdfPage, content));
            if (!_separateFieldValues)
                pdfPage.SetContentStreamBytes(Encoding.Latin1.GetBytes(content.ToString()));
            result.Add(pdfPage);
        }
        if (_fallback != null)
            _document.XfaFallbackEmbedding!.Complete();
        return result;
    }

    /// <summary>
    /// A page excise laid out before, emptied for a new layout: the keys <see cref="PageCollection.AddBlank"/>
    /// writes are set as it sets them, the old content and resources go, and so do the page boxes a
    /// layout never writes (the caller refuses a page a user rotated).
    /// </summary>
    private static PdfPage Reset(PdfPage page, double width, double height)
    {
        var dict = page.Dictionary;
        var mediaBox = new PdfArray();
        mediaBox.Add(0.0);
        mediaBox.Add(0.0);
        mediaBox.Add(width);
        mediaBox.Add(height);
        dict["MediaBox"] = mediaBox;
        dict["Resources"] = new PdfDictionary();
        Clear(page);
        return page;
    }

    /// <summary>Take off a page what a new layout never writes, and its old content.</summary>
    internal static void Clear(PdfPage page)
    {
        foreach (var key in new[] { "Contents", "CropBox", "BleedBox", "TrimBox", "ArtBox", "Group", "Thumb" })
            page.Dictionary.Remove(key);
    }

    /// <summary>
    /// Write the page content streams. A separated field value no widget took
    /// (<paramref name="taken"/> says false) is drawn into its page after all, so a value is never
    /// left undrawn: the page then looks as it did before #2028.
    /// </summary>
    public void Finish(Func<(XfaFormNode Node, int Page), bool> taken)
    {
        if (!_separateFieldValues)
            return;
        for (int i = 0; i < _written.Count; i++)
        {
            var (pdfPage, content) = _written[i];
            var bytes = new StringBuilder(content.ToString());
            foreach (var ((node, page), drawing) in FieldValues)
            {
                // A check button's drawing is its mark, drawn only when on (the unseparated rule).
                if (page != i || taken((node, page)) || (drawing.IsCheckMark && !XfaValues.IsOn(node)))
                    continue;
                bytes.Append(drawing.Content);
            }
            pdfPage.SetContentStreamBytes(Encoding.Latin1.GetBytes(bytes.ToString()));
        }
    }

    private void DrawLeaf(PageContent content, XfaLeaf leaf, XfaRect rect, PageContent? separateValue = null)
    {
        if (leaf.Rotation == 0)
        {
            DrawUpright(content, leaf, rect, separateValue);
            return;
        }

        content.SaveAndTurn(rect, leaf.Rotation);
        separateValue?.SaveAndTurn(rect, leaf.Rotation);
        DrawUpright(content, leaf, leaf.Upright(rect), separateValue);
        separateValue?.Restore();
        content.Restore();
    }

    private void DrawUpright(PageContent content, XfaLeaf leaf, XfaRect rect, PageContent? separateValue)
    {
        DrawBorder(content, rect, XfaBorderSpec.From(leaf.Element.Child("border")));

        var regions = leaf.Regions(rect, _budget);

        var clip = ClipFor(leaf, rect);
        content.SaveAndClip(clip);
        // The value: on the page, or in its own drawing clipped the same way (#2028).
        var value = separateValue ?? content;
        separateValue?.SaveAndClip(clip);

        if (leaf.Caption is { } caption && regions.Caption is { } captionRect && !caption.Invisible)
        {
            var area = captionRect.Deflate(caption.Margin);
            var block = XfaText.Layout(caption.Paragraphs, area.W, true, caption.Para, caption.Font, _budget);
            DrawTextBlock(content, block, area, caption.Para);
        }

        var ui = regions.Ui;
        // A check button's border is the outline of its box or circle, drawn with the mark.
        if (leaf.Widget != null && leaf.WidgetKind != "checkButton")
            DrawBorder(content, ui, XfaBorderSpec.From(leaf.Widget.Child("border")));
        var inner = ui.Deflate(leaf.WidgetMargin);
        if (leaf.FieldBackground)
            content.Fill(inner, 0, FieldTint, FieldTintAlpha);

        XfaRect? checkBox = null;
        switch (leaf.WidgetKind)
        {
            case "checkButton":
                checkBox = DrawCheckButton(content, leaf, inner, separateValue);
                break;

            case "imageEdit":
                DrawImage(value, leaf, inner);
                break;

            case "button":
            case "signature":
            case "barcode":
                break;

            default:
                if (leaf.Shape != null)
                {
                    DrawShape(value, leaf.Shape, inner);
                }
                else if (leaf.Image != null)
                {
                    DrawImage(value, leaf, inner);
                }
                else if (leaf.ListItems.Count > 0)
                {
                    DrawList(value, leaf, inner);
                }
                else if (leaf.CombCells > 0)
                {
                    DrawComb(value, leaf, inner);
                }
                else
                {
                    var block = leaf.LayoutValueIn(inner, _budget);
                    DrawTextBlock(value, block, inner, leaf.Para);
                }
                if (leaf.Dropdown)
                    DrawDropdownArrow(content, inner, leaf.Font.Color);
                break;
        }

        separateValue?.Restore();
        content.Restore();

        // pdf.js outlines a required control (CSS :required, 1.5px red) outside its box, so
        // the outline is drawn after the clip is gone.
        if (leaf.Required && leaf.WidgetKind is not ("button" or "signature" or "imageEdit" or "barcode" or "passwordEdit"))
        {
            var box = checkBox ?? inner;
            var outline = new XfaRect(box.X - RequiredWidth / 2, box.Y - RequiredWidth / 2, box.W + RequiredWidth, box.H + RequiredWidth);
            if (checkBox != null && leaf.RoundCheck)
                content.Ellipse(outline, RequiredWidth, PdfColor.Red, null);
            else
                content.StrokeRect(outline, RequiredWidth, PdfColor.Red, null);
        }
    }

    /// <summary>
    /// The area a leaf may draw in: its box, widened for a <c>line</c> by half its stroke. A rule is a
    /// draw with <c>h="0in"</c> (IMM 1344's heading rules), which its own box would clip away (#1824).
    /// </summary>
    private static XfaRect ClipFor(XfaLeaf leaf, XfaRect rect)
    {
        if (leaf.Shape is not { } shape || shape.Name.LocalName != "line")
            return rect;
        double half = LineThickness(shape.ChildrenNamed("edge").FirstOrDefault()) / 2;
        return new XfaRect(rect.X - half, rect.Y - half, rect.W + 2 * half, rect.H + 2 * half);
    }

    private static double LineThickness(XElement? edge) => Math.Clamp(edge.Measure("thickness") ?? 0.5, 0, 100);

    /// <summary>
    /// pdf.js's unfocused-field background, rgba(0, 54, 255, 0.13). It is viewer chrome, not
    /// template content: pdf.js drops it when printing, and Acrobat shows a similar tint
    /// only with field highlighting on. See docs/architecture/xfa-rendering.md, decision 10.
    /// </summary>
    private static readonly PdfColor FieldTint = PdfColor.FromRgb(0, 54, 255);

    private const double FieldTintAlpha = 0.13;

    private const double RequiredWidth = 1.5;

    /// <summary>A closed drop-down's arrow: a small down-pointing triangle at the right edge.</summary>
    private static void DrawDropdownArrow(PageContent content, XfaRect area, PdfColor color)
    {
        double w = Math.Clamp(area.H * 0.5, 3, 8);
        if (area.W < w * 2 || area.H <= 0)
            return;
        double h = w / 2;
        double right = area.Right - Math.Min(3, area.W * 0.05);
        double top = area.Y + (area.H - h) / 2;
        content.Polygon(new[] { (right - w, top), (right, top), (right - w / 2, top + h) }, color);
    }

    private void DrawImage(PageContent content, XfaLeaf leaf, XfaRect area)
    {
        if (area.W <= 0 || area.H <= 0 || Picture(leaf) is not var (image, w, h))
            return;
        var placed = XfaImage.Place(area, w, h, leaf.Image.AttrOr("aspect", "fit"));
        if (placed.W > 0 && placed.H > 0)
            content.Image(image, placed);
    }

    /// <summary>
    /// A leaf's picture, in the document. A picture on every page (a page area's logo, a repeated row's) is
    /// decoded and added once for the whole layout: adding it again hashes all its pixels (#2630).
    /// </summary>
    private (PdfReference Image, double W, double H)? Picture(XfaLeaf leaf)
    {
        // Bytes takes an imageEdit's own value before the template's picture.
        object? source = leaf.WidgetKind == "imageEdit" && !string.IsNullOrWhiteSpace(leaf.Node.Value) ? leaf.Node.Value : leaf.Image;
        if (source == null)
            return null;
        if (!_pictures.TryGetValue(source, out var picture))
        {
            picture = Decode(leaf, source);
            _pictures[source] = picture;
        }
        return picture;
    }

    private (PdfReference Image, double W, double H)? Decode(XfaLeaf leaf, object source)
    {
        // A linked picture's bytes are elsewhere in the document, where they can change.
        var element = source is XElement e && e.Attr("href") is not { Length: > 0 } ? e : null;
        if (element != null && TemplatePictures.TryGetValue(element, out var known) && ReferenceEquals(known.Decoder, _imageDecoder))
        {
            if (known.Identity == null)
            {
                _report.NoteAll(known.Notes);
                return null;
            }
            if (_document.FindDrawnImage(known.Identity) is { } drawn)
                return (drawn, known.W, known.H);
        }

        var notes = new XfaReport();
        var decoded = XfaImage.Bytes(leaf, _document, notes) is { } bytes ? XfaImage.Decode(bytes, notes, _imageDecoder) : null;
        _report.NoteAll(notes);
        if (element != null)
            TemplatePictures.AddOrUpdate(element, new DecodedPicture(_imageDecoder, decoded?.Image.Identity, decoded?.W ?? 0, decoded?.H ?? 0, notes));
        return decoded is var (image, w, h) ? (_document.GetOrAddDrawnImage(image), w, h) : null;
    }

    private readonly Dictionary<object, (PdfReference Image, double W, double H)?> _pictures = new();

    // #2629: every fill draws the template's pictures again, and the template stays the same tree.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<XElement, DecodedPicture> TemplatePictures = new();

    /// <param name="Identity">The <see cref="PdfImage.Identity"/> of the picture; null when it cannot be drawn, for the reason in the notes.</param>
    private sealed record DecodedPicture(IXfaImageDecoder? Decoder, string? Identity, double W, double H, XfaReport Notes);

    private void DrawTextBlock(PageContent content, XfaTextBlock block, XfaRect area, XfaParaSpec para)
    {
        if (block.Lines.Count == 0)
            return;

        double y = area.Y + para.SpaceAbove;
        double free = area.H - block.Height;
        if (para.VAlign == "middle")
            y += free / 2;
        else if (para.VAlign == "bottom")
            y += free;

        foreach (var line in block.Lines)
        {
            _budget.Tick();
            double left = area.X + para.MarginLeft;
            double width = area.W - para.MarginLeft - para.MarginRight;
            double start = line.HAlign switch
            {
                "center" => left + (width - line.Width) / 2,
                "right" => left + width - line.Width,
                _ => left,
            };

            double baseline = y + line.Height - line.Descent;
            foreach (var run in line.Runs)
            {
                content.Text(run.Text, run.Font, start + run.X, baseline, _report);
                if (run.Font.Underline)
                    content.Line(start + run.X, baseline + run.Font.Size * 0.12, start + run.X + run.Width,
                        baseline + run.Font.Size * 0.12, Math.Max(0.5, run.Font.Size / 20), run.Font.Color, null);
            }
            y += line.Height;
        }
    }

    private void DrawComb(PageContent content, XfaLeaf leaf, XfaRect area)
    {
        var text = string.Concat(leaf.Paragraphs.SelectMany(p => p.Runs).Select(r => r.Text));
        if (text.Length == 0)
            return;
        double cell = area.W / leaf.CombCells;
        double baseline = area.Y + (area.H + leaf.Font.Size) / 2 - leaf.Font.Descent;
        for (int i = 0; i < Math.Min(text.Length, leaf.CombCells); i++)
        {
            var ch = text[i].ToString();
            double w = XfaText.Measure(ch, leaf.Font);
            content.Text(ch, leaf.Font, area.X + i * cell + (cell - w) / 2, baseline, _report);
        }
    }

    private void DrawList(PageContent content, XfaLeaf leaf, XfaRect area)
    {
        double y = area.Y;
        double lineHeight = leaf.Font.LineHeight;
        foreach (var (text, selected) in leaf.ListItems)
        {
            _budget.Tick();
            if (y >= area.Bottom)
                break;
            if (selected)
                content.Fill(new XfaRect(area.X, y, area.W, lineHeight), 0, new PdfColor(0.8, 0.85, 1.0));
            content.Text(text, leaf.Font, area.X + 1, y + (lineHeight + leaf.Font.Size) / 2 - leaf.Font.Descent, _report);
            y += lineHeight;
        }
    }

    /// <summary>
    /// Draw a check button's box (or circle) and mark; returns the box. With
    /// <paramref name="separateMark"/> the mark goes there whatever the state (it is the widget's on
    /// appearance, #2028); otherwise it is drawn on the page when the button is on.
    /// </summary>
    private XfaRect DrawCheckButton(PageContent content, XfaLeaf leaf, XfaRect area, PageContent? separateMark)
    {
        var widget = leaf.Widget!;
        double size = Math.Min(leaf.CheckSize, Math.Max(1, Math.Min(area.W, area.H)));
        var box = new XfaRect(area.X, area.Y + (area.H - size) / 2, size, size);
        bool round = leaf.RoundCheck;

        // No border element: a thin black outline. A border element supplies the fill and
        // the edge (its first edge; a box has one outline); a hidden border draws none.
        var borderElement = widget.Child("border");
        var border = XfaBorderSpec.From(borderElement);
        if (border?.FillApproximated == true)
            _report.Note("gradient and pattern fills drawn as their base colour");
        PdfColor? fill = border?.Fill;
        var edge = borderElement == null ? new XfaEdgeSpec(true, 0.5, PdfColor.Black, "solid") : border?.Edges[0];
        double width = edge is { Visible: true } ? edge.Thickness : 0;
        var stroke = edge?.Color ?? PdfColor.Black;
        if (round)
        {
            content.Ellipse(box, width, stroke, fill);
        }
        else
        {
            if (fill is { } f)
                content.Fill(box, 0, f);
            content.StrokeRect(box, width, stroke, edge != null ? DashFor(edge.Stroke, edge.Thickness) : null);
        }

        if (separateMark != null)
            content = separateMark;
        else if (!XfaValues.IsOn(leaf.Node))
            return box;

        var mark = widget.AttrOr("mark", "default");
        if (mark == "default")
            mark = round ? "circle" : "check";
        var color = leaf.Font.Color;
        var inset = new XfaRect(box.X + size * 0.2, box.Y + size * 0.2, size * 0.6, size * 0.6);
        switch (mark)
        {
            case "circle":
                content.Ellipse(inset, 0, color, color);
                break;
            case "square":
                content.Fill(inset, 0, color);
                break;
            case "diamond":
                content.Polygon(new[]
                {
                    (inset.X + inset.W / 2, inset.Y), (inset.Right, inset.Y + inset.H / 2),
                    (inset.X + inset.W / 2, inset.Bottom), (inset.X, inset.Y + inset.H / 2),
                }, color);
                break;
            default:
                {
                    var glyph = mark switch { "cross" => "8", "star" => "H", _ => "4" };
                    var font = new XfaFontSpec("ZapfDingbats", size * 0.8, false, false, false, color);
                    double w = XfaText.Measure(glyph, font);
                    content.Text(glyph, font, box.X + (size - w) / 2, box.Y + size * 0.78, _report);
                    break;
                }
        }
        return box;
    }

    private void DrawShape(PageContent content, XElement shape, XfaRect area)
    {
        var edge = shape.ChildrenNamed("edge").FirstOrDefault();
        bool visible = edge == null || edge.Presence() == "visible";
        double thickness = LineThickness(edge);
        var color = XfaColor.Of(edge, PdfColor.Black);
        string? dash = DashFor(edge.AttrOr("stroke", "solid"), thickness);

        switch (shape.Name.LocalName)
        {
            case "line":
                {
                    if (!visible || thickness <= 0)
                        return;
                    if (area.W < 0.01 || area.H < 0.01)
                        content.Line(area.X, area.Y, area.Right, area.Bottom, thickness, color, dash);
                    else if (shape.AttrOr("slope", "\\") == "/")
                        content.Line(area.X, area.Bottom, area.Right, area.Y, thickness, color, dash);
                    else
                        content.Line(area.X, area.Y, area.Right, area.Bottom, thickness, color, dash);
                    break;
                }

            case "arc":
                {
                    var fillElement = shape.Child("fill");
                    PdfColor? fill = fillElement != null && fillElement.Presence() == "visible"
                        ? XfaColor.Of(fillElement, PdfColor.White)
                        : null;
                    if (fill != null && XfaBorderSpec.IsApproximatedFill(fillElement))
                        _report.Note("gradient and pattern fills drawn as their base colour");
                    var bounds = area;
                    if (shape.AttrOr("circular", "0") == "1")
                    {
                        double d = Math.Min(area.W, area.H);
                        bounds = new XfaRect(area.X + (area.W - d) / 2, area.Y + (area.H - d) / 2, d, d);
                    }
                    double start = double.TryParse(shape.Attr("startAngle"), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 0;
                    double sweep = double.TryParse(shape.Attr("sweepAngle"), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var sw) ? sw : 360;
                    if (Math.Abs(sweep) >= 360)
                        content.Ellipse(bounds, visible ? thickness : 0, color, fill);
                    else
                        content.Arc(bounds, start, sweep, visible ? thickness : 0, color);
                    break;
                }

            default:
                DrawBorder(content, area, XfaBorderSpec.From(shape));
                break;
        }
    }

    private static string? DashFor(string stroke, double thickness)
    {
        var t = PdfNumberFormatter.Format(Math.Max(thickness, 0.5));
        var t3 = PdfNumberFormatter.Format(Math.Max(thickness, 0.5) * 3);
        return stroke switch
        {
            "dashed" => $"[{t3} {t3}] 0",
            "dotted" => $"[{t} {t}] 0",
            "dashDot" => $"[{t3} {t} {t} {t}] 0",
            "dashDotDot" => $"[{t3} {t} {t} {t} {t} {t}] 0",
            _ => null,
        };
    }

    private void DrawBorder(PageContent content, XfaRect rect, XfaBorderSpec? border)
    {
        if (border == null)
            return;
        if (border.FillApproximated)
            _report.Note("gradient and pattern fills drawn as their base colour");

        if (border.Fill is { } fill)
            content.Fill(rect, border.Radius, fill);

        if (!border.HasVisibleEdge)
            return;

        var edges = border.Edges;
        bool uniform = edges.All(e => e == edges[0]);
        if (uniform)
        {
            var e = edges[0];
            double offset = border.Hand switch { "right" => e.Thickness / 2, "left" => -e.Thickness / 2, _ => 0 };
            var r = new XfaRect(rect.X + offset, rect.Y + offset, Math.Max(0, rect.W - 2 * offset), Math.Max(0, rect.H - 2 * offset));
            if (border.Radius > 0)
                content.RoundedRect(r, border.Radius, e.Thickness, e.Color, DashFor(e.Stroke, e.Thickness));
            else
                content.StrokeRect(r, e.Thickness, e.Color, DashFor(e.Stroke, e.Thickness));
            return;
        }

        // top, right, bottom, left
        void Side(XfaEdgeSpec e, double x1, double y1, double x2, double y2)
        {
            if (e.Visible && e.Thickness > 0)
                content.Line(x1, y1, x2, y2, e.Thickness, e.Color, DashFor(e.Stroke, e.Thickness));
        }

        double Off(XfaEdgeSpec e) => border.Hand switch { "right" => e.Thickness / 2, "left" => -e.Thickness / 2, _ => 0 };
        Side(edges[0], rect.X, rect.Y + Off(edges[0]), rect.Right, rect.Y + Off(edges[0]));
        Side(edges[1], rect.Right - Off(edges[1]), rect.Y, rect.Right - Off(edges[1]), rect.Bottom);
        Side(edges[2], rect.X, rect.Bottom - Off(edges[2]), rect.Right, rect.Bottom - Off(edges[2]));
        Side(edges[3], rect.X + Off(edges[3]), rect.Y, rect.X + Off(edges[3]), rect.Bottom);
    }

    /// <summary>
    /// A page's content stream under construction. Callers use top-left page
    /// coordinates; this class flips them to PDF's bottom-left space.
    /// </summary>
    private sealed class PageContent
    {
        private const double Kappa = 0.5522847498;

        private readonly StringBuilder _sb = new();
        private readonly PdfPage _page;
        private readonly double _pageHeight;
        private readonly Dictionary<string, string> _fontNames = new(StringComparer.Ordinal);
        private readonly Func<(PdfFont Font, PdfReference Resource)?> _fallbackFont;

        public PageContent(PdfPage page, double pageHeight, Func<(PdfFont Font, PdfReference Resource)?> fallbackFont)
        {
            _page = page;
            _pageHeight = pageHeight;
            _fallbackFont = fallbackFont;
        }

        public override string ToString() => _sb.ToString();

        private static string F(double v) => PdfNumberFormatter.Format(v);

        private double Y(double top) => _pageHeight - top;

        private void Emit(string line) => _sb.Append(line).Append('\n');

        private static string Rgb(PdfColor c) => $"{F(c.R)} {F(c.G)} {F(c.B)}";

        public void SaveAndClip(XfaRect r)
        {
            Emit("q");
            Emit($"{F(r.X)} {F(Y(r.Bottom))} {F(r.W)} {F(r.H)} re W n");
        }

        /// <summary>Turn what follows counterclockwise about the centre of <paramref name="r"/>, by a multiple of 90 degrees.</summary>
        public void SaveAndTurn(XfaRect r, int degrees)
        {
            var (cos, sin) = degrees switch { 90 => (0, 1), 180 => (-1, 0), 270 => (0, -1), _ => (1, 0) };
            double x = r.X + r.W / 2, y = Y(r.Y + r.H / 2);
            Emit("q");
            Emit($"{cos} {sin} {-sin} {cos} {F(x - cos * x + sin * y)} {F(y - sin * x - cos * y)} cm");
        }

        public void Restore() => Emit("Q");

        public void Text(string text, XfaFontSpec spec, double x, double baseline, XfaReport report)
        {
            if (string.IsNullOrEmpty(text) || spec.Size <= 0)
                return;

            var font = spec.ToPdfFont();
            if (spec.FormFont is { } own && own.CanDraw(text))
            {
                Run(text, new PdfFont("F1", own.BaseFont, spec.Size), spec.Size, spec.HorizontalScale, spec.Color, x, baseline, own.Resource);
                return;
            }
            if (font.CanEncodeFully(text))
            {
                Run(text, font, spec.Size, spec.DrawnScale(text, font), spec.Color, x, baseline);
                return;
            }

            // #1577: what base-14 cannot draw goes to the system fallback font, segment by
            // segment, advancing by the widths layout measured (XfaFontSpec.Width).
            foreach (var (segment, fallback) in XfaFallbackFont.Segments(text, font))
            {
                if (fallback && _fallbackFont() is { } unicode)
                {
                    Run(segment, unicode.Font, spec.Size, spec.HorizontalScale, spec.Color, x, baseline, unicode.Resource);
                    x += XfaFallbackFont.Width(segment, spec.Size) * spec.HorizontalScale;
                }
                else
                {
                    if (!font.CanEncodeFully(segment))
                        report.Note("text outside the WinAnsi character set shown as '?'");
                    Run(segment, font, spec.Size, spec.DrawnScale(segment, font), spec.Color, x, baseline);
                    x += spec.BaseWidth(segment, font);
                }
            }
        }

        private void Run(string text, PdfFont font, double size, double widthScale, PdfColor color, double x, double baseline, PdfObject? resource = null)
        {
            if (!_fontNames.TryGetValue(font.BaseFont, out var name))
            {
                name = resource != null ? _page.AddFontResource(resource) : _page.AddFont(font);
                _fontNames[font.BaseFont] = name;
            }

            Emit("BT");
            Emit($"/{name} {F(size)} Tf");
            // Tz is text state and survives ET, so every run sets its own.
            Emit($"{F(widthScale * 100)} Tz");
            Emit($"{Rgb(color)} rg");
            Emit($"{F(x)} {F(Y(baseline))} Td");
            Emit($"{font.EncodeString(text)} Tj");
            Emit("ET");
        }

        public void Image(PdfReference image, XfaRect r)
        {
            var name = _page.AddImageResource(image);
            Emit("q");
            Emit($"{F(r.W)} 0 0 {F(r.H)} {F(r.X)} {F(Y(r.Bottom))} cm");
            Emit($"/{name} Do");
            Emit("Q");
        }

        public void Line(double x1, double y1, double x2, double y2, double width, PdfColor color, string? dash)
        {
            Emit("q");
            Emit($"{F(width)} w {Rgb(color)} RG");
            if (dash != null)
                Emit($"{dash} d");
            Emit($"{F(x1)} {F(Y(y1))} m {F(x2)} {F(Y(y2))} l S");
            Emit("Q");
        }

        public void StrokeRect(XfaRect r, double width, PdfColor color, string? dash)
        {
            if (width <= 0)
                return;
            Emit("q");
            Emit($"{F(width)} w {Rgb(color)} RG");
            if (dash != null)
                Emit($"{dash} d");
            Emit($"{F(r.X)} {F(Y(r.Bottom))} {F(r.W)} {F(r.H)} re S");
            Emit("Q");
        }

        public void Fill(XfaRect r, double radius, PdfColor color, double? alpha = null)
        {
            Emit("q");
            if (alpha is { } a)
                Emit($"/{_page.AddOpacityState(null, a)} gs");
            Emit($"{Rgb(color)} rg");
            if (radius > 0)
                RoundedPath(r, radius);
            else
                Emit($"{F(r.X)} {F(Y(r.Bottom))} {F(r.W)} {F(r.H)} re");
            Emit("f");
            Emit("Q");
        }

        public void RoundedRect(XfaRect r, double radius, double width, PdfColor color, string? dash)
        {
            Emit("q");
            Emit($"{F(width)} w {Rgb(color)} RG");
            if (dash != null)
                Emit($"{dash} d");
            RoundedPath(r, radius);
            Emit("S");
            Emit("Q");
        }

        private void RoundedPath(XfaRect r, double radius)
        {
            radius = Math.Min(radius, Math.Min(r.W, r.H) / 2);
            double k = radius * Kappa;
            double x0 = r.X, x1 = r.Right, y0 = Y(r.Y), y1 = Y(r.Bottom);
            Emit($"{F(x0 + radius)} {F(y0)} m");
            Emit($"{F(x1 - radius)} {F(y0)} l");
            Emit($"{F(x1 - radius + k)} {F(y0)} {F(x1)} {F(y0 - radius + k)} {F(x1)} {F(y0 - radius)} c");
            Emit($"{F(x1)} {F(y1 + radius)} l");
            Emit($"{F(x1)} {F(y1 + radius - k)} {F(x1 - radius + k)} {F(y1)} {F(x1 - radius)} {F(y1)} c");
            Emit($"{F(x0 + radius)} {F(y1)} l");
            Emit($"{F(x0 + radius - k)} {F(y1)} {F(x0)} {F(y1 + radius - k)} {F(x0)} {F(y1 + radius)} c");
            Emit($"{F(x0)} {F(y0 - radius)} l");
            Emit($"{F(x0)} {F(y0 - radius + k)} {F(x0 + radius - k)} {F(y0)} {F(x0 + radius)} {F(y0)} c");
            Emit("h");
        }

        public void Ellipse(XfaRect r, double width, PdfColor stroke, PdfColor? fill)
        {
            if (width <= 0 && fill == null)
                return;
            double cx = r.X + r.W / 2, cy = Y(r.Y + r.H / 2);
            double rx = r.W / 2, ry = r.H / 2, kx = rx * Kappa, ky = ry * Kappa;
            Emit("q");
            if (width > 0)
                Emit($"{F(width)} w {Rgb(stroke)} RG");
            if (fill is { } f)
                Emit($"{Rgb(f)} rg");
            Emit($"{F(cx + rx)} {F(cy)} m");
            Emit($"{F(cx + rx)} {F(cy + ky)} {F(cx + kx)} {F(cy + ry)} {F(cx)} {F(cy + ry)} c");
            Emit($"{F(cx - kx)} {F(cy + ry)} {F(cx - rx)} {F(cy + ky)} {F(cx - rx)} {F(cy)} c");
            Emit($"{F(cx - rx)} {F(cy - ky)} {F(cx - kx)} {F(cy - ry)} {F(cx)} {F(cy - ry)} c");
            Emit($"{F(cx + kx)} {F(cy - ry)} {F(cx + rx)} {F(cy - ky)} {F(cx + rx)} {F(cy)} c");
            Emit(fill != null && width > 0 ? "b" : fill != null ? "f" : "S");
            Emit("Q");
        }

        /// <summary>An elliptical arc; angles in degrees, counter-clockwise from 3 o'clock.</summary>
        public void Arc(XfaRect r, double startDegrees, double sweepDegrees, double width, PdfColor color)
        {
            if (width <= 0 || sweepDegrees == 0)
                return;
            double cx = r.X + r.W / 2, cy = Y(r.Y + r.H / 2);
            double rx = r.W / 2, ry = r.H / 2;
            int segments = (int)Math.Ceiling(Math.Abs(sweepDegrees) / 90);
            double step = sweepDegrees / segments * Math.PI / 180;
            double a = startDegrees * Math.PI / 180;

            Emit("q");
            Emit($"{F(width)} w {Rgb(color)} RG");
            Emit($"{F(cx + rx * Math.Cos(a))} {F(cy + ry * Math.Sin(a))} m");
            for (int i = 0; i < segments; i++)
            {
                double b = a + step;
                double k = 4.0 / 3.0 * Math.Tan((b - a) / 4);
                double x1 = cx + rx * (Math.Cos(a) - k * Math.Sin(a));
                double y1 = cy + ry * (Math.Sin(a) + k * Math.Cos(a));
                double x2 = cx + rx * (Math.Cos(b) + k * Math.Sin(b));
                double y2 = cy + ry * (Math.Sin(b) - k * Math.Cos(b));
                Emit($"{F(x1)} {F(y1)} {F(x2)} {F(y2)} {F(cx + rx * Math.Cos(b))} {F(cy + ry * Math.Sin(b))} c");
                a = b;
            }
            Emit("S");
            Emit("Q");
        }

        public void Polygon(IReadOnlyList<(double X, double Y)> points, PdfColor fill)
        {
            if (points.Count < 3)
                return;
            Emit("q");
            Emit($"{Rgb(fill)} rg");
            Emit($"{F(points[0].X)} {F(Y(points[0].Y))} m");
            for (int i = 1; i < points.Count; i++)
                Emit($"{F(points[i].X)} {F(Y(points[i].Y))} l");
            Emit("h f");
            Emit("Q");
        }
    }
}
