using System.Xml.Linq;
using Excise.Content;

namespace Excise.Xfa;

/// <summary>A rectangle in page space: top-left origin, points.</summary>
internal readonly record struct XfaRect(double X, double Y, double W, double H)
{
    public double Right => X + W;

    public double Bottom => Y + H;

    public XfaRect Deflate(XfaInsets insets)
        => new(X + insets.Left, Y + insets.Top,
            Math.Max(0, W - insets.Horizontal), Math.Max(0, H - insets.Vertical));

    public XfaRect Offset(double dx, double dy) => new(X + dx, Y + dy, W, H);

    /// <summary>This rectangle turned counterclockwise about a point, by a multiple of 90 degrees.</summary>
    public XfaRect Turn(int degrees, double aboutX, double aboutY)
    {
        double left = X - aboutX, top = Y - aboutY, right = Right - aboutX, bottom = Bottom - aboutY;
        return degrees switch
        {
            90 => new(aboutX + top, aboutY - right, H, W),
            180 => new(aboutX - right, aboutY - bottom, W, H),
            270 => new(aboutX - bottom, aboutY + left, H, W),
            _ => this,
        };
    }
}

/// <summary>A resolved <c>&lt;caption&gt;</c>.</summary>
internal sealed record XfaCaptionSpec(
    string Placement,
    double? Reserve,
    bool Invisible,
    XfaFontSpec Font,
    XfaParaSpec Para,
    XfaInsets Margin,
    IReadOnlyList<XfaParagraph> Paragraphs);

/// <summary>Where a leaf's caption and widget sit inside its box.</summary>
internal readonly record struct XfaLeafRegions(XfaRect Content, XfaRect? Caption, XfaRect Ui);

/// <summary>
/// A field or draw, resolved once: styles, caption, widget kind and display
/// text. Measurement (layout) and drawing (emission) both use it, so they
/// cannot disagree.
/// </summary>
internal sealed class XfaLeaf
{
    private XfaLeaf(XfaFormNode node)
    {
        Node = node;
        Element = node.Element;
    }

    public XfaFormNode Node { get; }

    public XElement Element { get; }

    public XfaInsets Margin { get; private init; }

    public XfaFontSpec Font { get; private init; } = XfaFontSpec.Default;

    public XfaParaSpec Para { get; private init; } = XfaParaSpec.Default;

    /// <summary>The widget element inside <c>&lt;ui&gt;</c> (<c>textEdit</c>, <c>checkButton</c>...).</summary>
    public XElement? Widget { get; private init; }

    public string WidgetKind { get; private init; } = "textEdit";

    public XfaInsets WidgetMargin { get; private init; }

    public XfaCaptionSpec? Caption { get; private init; }

    public bool Wrap { get; private init; }

    /// <summary>The text the widget shows, as paragraphs.</summary>
    public IReadOnlyList<XfaParagraph> Paragraphs { get; private init; } = Array.Empty<XfaParagraph>();

    /// <summary>The <c>&lt;image&gt;</c> value of a draw or an <c>imageEdit</c> field (#1575).</summary>
    public XElement? Image { get; private init; }

    /// <summary>A draw's shape value (<c>rectangle</c>, <c>line</c>, <c>arc</c>).</summary>
    public XElement? Shape { get; private init; }

    public double CheckSize { get; private init; }

    /// <summary>For list boxes: every item's display text, and which are selected.</summary>
    public IReadOnlyList<(string Text, bool Selected)> ListItems { get; private init; } = Array.Empty<(string, bool)>();

    /// <summary>Comb cell count for a comb text field; 0 otherwise.</summary>
    public int CombCells { get; private init; }

    /// <summary>
    /// <c>rotate</c>: how far the object is turned counterclockwise about its anchor point, 0, 90, 180 or
    /// 270 (#2676). Everything else here is worked out as if it stood upright.
    /// </summary>
    public int Rotation { get; private init; }

    /// <summary>The box the object has before it is turned, over the same centre as the box it fills on the page.</summary>
    public XfaRect Upright(XfaRect placed)
        => placed.Turn((360 - Rotation) % 360, placed.X + placed.W / 2, placed.Y + placed.H / 2);

    /// <summary>The widget region of the object placed in <paramref name="placed"/>, as it is on the page.</summary>
    public XfaRect UiOnPage(XfaRect placed, XfaBudget budget)
        => Regions(Upright(placed), budget).Ui.Turn(Rotation, placed.X + placed.W / 2, placed.Y + placed.H / 2);

    public bool IsField => Node.Kind == XfaNodeKind.Field;

    /// <summary>
    /// <c>validate nullTest="error"</c>. pdf.js marks the widget HTML-required and its
    /// stylesheet outlines every required control in red (#1825).
    /// </summary>
    public bool Required { get; private init; }

    /// <summary>
    /// The field shows pdf.js's unfocused-field tint: text-like edits and choice lists that
    /// the form lets the user type into (#1825).
    /// </summary>
    public bool FieldBackground { get; private init; }

    /// <summary>
    /// A check button drawn as a circle: <c>shape="round"</c>, or, with no <c>shape</c>, a
    /// member of an <c>exclGroup</c>, which pdf.js renders as a radio button (IRCC's forms
    /// rely on this). An explicit <c>shape="square"</c> keeps the spec's square.
    /// </summary>
    public bool RoundCheck { get; private init; }

    /// <summary>A choice list shown as a closed drop-down, which carries an arrow.</summary>
    public bool Dropdown { get; private init; }

    public static XfaLeaf From(XfaFormNode node, XfaReport report, XfaFormFonts? formFonts = null)
    {
        var e = node.Element;
        var font = XfaFontSpec.From(e.Child("font"), formFonts);
        if (XfaColor.TryParse(node.Scripted[XfaScriptProperty.TextColor], out var scriptColor))
            font = font with { Color = scriptColor };
        var para = XfaParaSpec.From(e.Child("para"));
        var widget = e.Child("ui")?.Elements().FirstOrDefault(w => w.Name.LocalName is not ("extras" or "picture"));
        var kind = widget?.Name.LocalName ?? "textEdit";
        bool isField = node.Kind == XfaNodeKind.Field;

        var paragraphs = new List<XfaParagraph>();
        var listItems = new List<(string, bool)>();
        XElement? shape = null;
        XElement? image = null;

        switch (kind)
        {
            case "checkButton":
            case "button":
            case "signature":
                break;

            case "imageEdit":
                image = XfaImage.ValueImage(e);
                break;

            case "barcode":
                // A blank form's barcodes hold nothing yet, so nothing is missing from the page.
                if (!string.IsNullOrEmpty(node.Value))
                    report.Note("barcodes not drawn");
                break;

            case "passwordEdit":
                {
                    var mask = widget.AttrOr("passwordChar", "*");
                    var length = node.Value?.Length ?? 0;
                    if (length > 0 && mask.Length > 0)
                        paragraphs = XfaText.PlainParagraphs(string.Concat(Enumerable.Repeat(mask[..1], Math.Min(length, 256))), font);
                    break;
                }

            case "choiceList":
                {
                    var (_, selected) = ChoiceDisplay(node, node.Value);
                    var open = widget.AttrOr("open", "userControl");
                    if (open is "always" or "multiSelect")
                    {
                        var values = SelectedValues(node.Value);
                        listItems = XfaValues.ChoiceItems(node).Select(i => (i.Display, values.Contains(i.Save))).ToList();
                    }
                    else if (selected != null)
                    {
                        paragraphs = XfaText.PlainParagraphs(selected, font);
                    }
                    break;
                }

            default:
                if (node.RichValue != null)
                    paragraphs = XfaRichText.Paragraphs(node.RichValue, font, null);
                else
                    paragraphs = XfaText.PlainParagraphs(isField ? XfaFieldPictures.Display(e, node.Value) : node.Value, font);

                if (!isField)
                {
                    shape = e.Child("value")?.Elements()
                        .FirstOrDefault(v => v.Name.LocalName is "rectangle" or "line" or "arc");
                    image = XfaImage.ValueImage(e);
                }
                break;
        }

        bool wrap = kind switch
        {
            "textEdit" => widget == null
                ? !isField
                : widget.AttrOr("multiLine", isField ? "0" : "1") == "1",
            _ => false,
        };
        if (node.RichValue != null && kind == "textEdit" && widget?.Attr("multiLine") == null)
            wrap = true;

        int comb = 0;
        if (kind == "textEdit" && widget?.Child("comb") is { } combElement)
            comb = Math.Clamp(combElement.IntAttr("numberOfCells", 0), 0, 1000);

        return new XfaLeaf(node)
        {
            Margin = XfaInsets.From(e.Child("margin")),
            Font = font,
            Para = para,
            Widget = widget,
            WidgetKind = kind,
            WidgetMargin = XfaInsets.From(widget?.Child("margin")),
            Caption = CaptionFrom(e.Child("caption"), node.Scripted[XfaScriptProperty.Caption], font, para, isButton: kind == "button"),
            Wrap = wrap,
            Paragraphs = paragraphs,
            Shape = shape,
            Image = image,
            CheckSize = Math.Clamp(widget.Measure("size", "pt") ?? 10, 1, 200),
            ListItems = listItems,
            CombCells = comb,
            Rotation = RotationOf(e),
            Required = isField && e.Child("validate")?.Attr("nullTest") == "error",
            FieldBackground = isField && ShowsFieldBackground(e, kind),
            RoundCheck = kind == "checkButton"
                && (widget?.Attr("shape") ?? (e.Parent?.Name.LocalName == "exclGroup" ? "round" : "square")) == "round",
            Dropdown = isField && kind == "choiceList" && widget.AttrOr("open", "userControl") is not ("always" or "multiSelect"),
        };
    }

    /// <summary>The specification allows multiples of 90 only; any other angle is ignored.</summary>
    private static int RotationOf(XElement element)
    {
        var degrees = element.IntAttr("rotate", 0) % 360;
        return degrees % 90 == 0 ? (degrees + 360) % 360 : 0;
    }

    /// <summary>
    /// pdf.js tints text inputs and selects with rgba(0,54,255,0.13) on screen. The tint is
    /// dropped for an input or textarea (not a select) when the field or any ancestor has
    /// <c>access</c> nonInteractive, readOnly or protected. Password fields have no pdf.js
    /// rendition, so they get no tint either.
    /// </summary>
    private static bool ShowsFieldBackground(XElement field, string kind)
    {
        if (kind == "choiceList")
            return true;
        if (kind is not ("textEdit" or "numericEdit" or "dateTimeEdit"))
            return false;
        for (var e = field; e != null; e = e.Parent)
        {
            if (e.Attr("access") is "nonInteractive" or "readOnly" or "protected")
                return false;
        }
        return true;
    }

    private static XfaCaptionSpec? CaptionFrom(XElement? caption, string? set, XfaFontSpec fieldFont, XfaParaSpec fieldPara, bool isButton)
    {
        if (caption == null || caption.TakesNoSpace())
            return null;

        var font = caption.Child("font") is { } f ? XfaFontSpec.From(f, fieldFont.FormFonts) : fieldFont;
        var value = caption.Child("value");
        List<XfaParagraph> paragraphs = new();
        if (set != null)
        {
            paragraphs = XfaText.PlainParagraphs(set, font);
        }
        else if (value != null)
        {
            var exData = value.Child("exData");
            if (exData != null && XfaRichText.FindXhtmlBody(exData) is { } body)
                paragraphs = XfaRichText.Paragraphs(body, font, null);
            else if (value.Child("text") is { } text)
                paragraphs = XfaText.PlainParagraphs(text.Value, font);
            else if (exData != null)
                paragraphs = XfaText.PlainParagraphs(exData.Value, font);
        }

        var reserve = caption.Measure("reserve");
        return new XfaCaptionSpec(
            caption.AttrOr("placement", "left"),
            reserve > 0 ? reserve : null,
            caption.Presence() == "invisible",
            font,
            caption.Child("para") is { } p ? XfaParaSpec.From(p)
                // A button's label is centred on the button unless the template says otherwise.
                : isButton && IsDefaultPara(fieldPara) ? XfaParaSpec.Default with { HAlign = "center", VAlign = "middle" }
                : fieldPara,
            XfaInsets.From(caption.Child("margin")),
            paragraphs);
    }

    private static bool IsDefaultPara(XfaParaSpec para) => ReferenceEquals(para, XfaParaSpec.Default);

    private static (List<string> Display, string? Selected) ChoiceDisplay(XfaFormNode node, string? value)
    {
        var items = XfaValues.ChoiceItems(node);
        var display = items.Select(i => i.Display).ToList();

        if (string.IsNullOrEmpty(value))
            return (display, null);

        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Save == value)
                return (display, items[i].Display);
        }
        return (display, value);
    }

    private static HashSet<string> SelectedValues(string? value)
        => string.IsNullOrEmpty(value)
            ? new HashSet<string>(StringComparer.Ordinal)
            : value.Replace("\r\n", "\n").Split('\n').ToHashSet(StringComparer.Ordinal);

    private XfaTextBlock ValueBlock(double width, bool wrap, XfaBudget budget)
    {
        if (ListItems.Count > 0)
        {
            var paragraphs = ListItems.Select(i => XfaText.PlainParagraphs(i.Text.Length == 0 ? " " : i.Text, Font)[0]).ToList();
            return XfaText.Layout(paragraphs, width, false, XfaParaSpec.Default, Font, budget);
        }
        return XfaText.Layout(Paragraphs, width, wrap, Para, Font, budget);
    }

    public XfaTextBlock LayoutValue(double width, XfaBudget budget) => ValueBlock(width, Wrap, budget);

    /// <summary>The narrowest a label is set to make it fit its box.</summary>
    private const int MinFitPercent = 85;

    /// <summary>
    /// The value laid out to be drawn in <paramref name="area"/>. A label's author sized its box to the
    /// text, so when a stand-in font wraps it to more lines than the box holds, the label is set narrower,
    /// just enough to fit; otherwise the box cuts its lines off (#2668). Fields keep their width.
    /// </summary>
    public XfaTextBlock LayoutValueIn(XfaRect area, XfaBudget budget)
    {
        var block = LayoutValue(area.W, budget);
        double margins = Para.MarginLeft + Para.MarginRight;
        bool Fits(XfaTextBlock b) => b.Lines.Count <= 1 || b.Height <= area.H + 0.5;
        if (Fits(block) || !Wrap || area.W <= margins || Element.Name.LocalName != "draw"
            || !block.Lines.Any(line => line.Runs.Any(run => run.Font.IsStandIn)))
        {
            return block;
        }

        for (int percent = 99; percent >= MinFitPercent; percent--)
        {
            // Narrowing the text is the same as widening the line, so it is laid out once per step.
            double scale = percent / 100.0;
            var wider = LayoutValue((area.W - margins) / scale + margins, budget);
            if (Fits(wider))
                return wider.Narrowed(scale);
        }
        return block;
    }

    public XfaTextBlock LayoutCaption(double width, bool wrap, XfaBudget budget)
        => Caption == null
            ? XfaTextBlock.Empty
            : XfaText.Layout(Caption.Paragraphs, width, wrap, Caption.Para, Caption.Font, budget);

    private bool CaptionIsSide => Caption != null && Caption.Placement is "left" or "right" or "inline";

    private bool CaptionIsStacked => Caption != null && Caption.Placement is "top" or "bottom";

    /// <summary>The natural (or fixed) size of this leaf.</summary>
    public (double W, double H) Measure(double? forcedWidth, double available, XfaBudget budget)
    {
        var minW = Math.Max(0, Element.Measure("minW") ?? 0);
        var maxW = Element.Measure("maxW");
        var minH = Math.Max(0, Element.Measure("minH") ?? 0);
        var maxH = Element.Measure("maxH");

        double? captionReserve = null;
        if (Caption != null)
        {
            if (Caption.Reserve is { } r)
            {
                captionReserve = r;
            }
            else if (CaptionIsSide)
            {
                captionReserve = LayoutCaption(0, false, budget).Width + Caption.Margin.Horizontal;
            }
        }

        double w;
        if ((forcedWidth ?? Element.Measure("w")) is { } fixedW)
        {
            w = Math.Max(0, fixedW);
        }
        else
        {
            double content = WidgetKind == "checkButton"
                ? CheckSize
                : ValueBlock(0, false, budget).Width;
            double natural = content + WidgetMargin.Horizontal + Margin.Horizontal
                + (CaptionIsSide ? captionReserve ?? 0 : 0);
            if (CaptionIsStacked)
                natural = Math.Max(natural, LayoutCaption(0, false, budget).Width + Caption!.Margin.Horizontal + Margin.Horizontal);
            w = Math.Max(minW, maxW is { } mw && mw > 0 ? Math.Min(natural, mw) : natural);
            if (Wrap && available > 0 && w > available)
                w = Math.Max(minW, available);
        }

        if (Element.Measure("h") is { } fixedH)
            return (w, Math.Max(0, fixedH));

        double contentWidth = w - Margin.Horizontal;
        double sideReserve = CaptionIsSide ? captionReserve ?? 0 : 0;
        double valueWidth = Math.Max(0, contentWidth - sideReserve - WidgetMargin.Horizontal);

        double valueHeight;
        if (WidgetKind == "checkButton")
        {
            valueHeight = CheckSize;
        }
        else
        {
            valueHeight = ValueBlock(valueWidth, Wrap, budget).GrownHeight;
            if (valueHeight == 0 && IsField)
                valueHeight = Font.Extent;
        }

        double body = valueHeight + WidgetMargin.Vertical;
        if (CaptionIsSide)
        {
            var cap = LayoutCaption(Math.Max(0, sideReserve - Caption!.Margin.Horizontal), true, budget);
            body = Math.Max(body, cap.GrownHeight + Caption.Margin.Vertical);
        }
        else if (CaptionIsStacked)
        {
            body += captionReserve
                ?? LayoutCaption(Math.Max(0, contentWidth - Caption!.Margin.Horizontal), true, budget).GrownHeight
                   + Caption!.Margin.Vertical;
        }

        double h = body + Margin.Vertical;
        h = Math.Max(minH, maxH is { } mh && mh > 0 ? Math.Min(h, mh) : h);
        return (w, h);
    }

    /// <summary>Split a placed box into caption and widget regions.</summary>
    public XfaLeafRegions Regions(XfaRect box, XfaBudget budget)
    {
        var content = box.Deflate(Margin);
        if (Caption == null)
            return new XfaLeafRegions(content, null, content);

        // A push button's caption is its face: it covers the whole widget.
        if (WidgetKind == "button")
            return new XfaLeafRegions(content, content, content);

        double reserve;
        if (Caption.Reserve is { } r)
            reserve = r;
        else if (CaptionIsSide)
            reserve = LayoutCaption(0, false, budget).Width + Caption.Margin.Horizontal;
        else
            reserve = LayoutCaption(Math.Max(0, content.W - Caption.Margin.Horizontal), true, budget).GrownHeight
                + Caption.Margin.Vertical;

        reserve = Math.Max(0, reserve);
        switch (Caption.Placement)
        {
            case "right":
                {
                    reserve = Math.Min(reserve, content.W);
                    var cap = new XfaRect(content.Right - reserve, content.Y, reserve, content.H);
                    return new XfaLeafRegions(content, cap, content with { W = content.W - reserve });
                }
            case "top":
                {
                    reserve = Math.Min(reserve, content.H);
                    var cap = content with { H = reserve };
                    return new XfaLeafRegions(content, cap, new XfaRect(content.X, content.Y + reserve, content.W, content.H - reserve));
                }
            case "bottom":
                {
                    reserve = Math.Min(reserve, content.H);
                    var cap = new XfaRect(content.X, content.Bottom - reserve, content.W, reserve);
                    return new XfaLeafRegions(content, cap, content with { H = content.H - reserve });
                }
            default:
                {
                    reserve = Math.Min(reserve, content.W);
                    var cap = content with { W = reserve };
                    return new XfaLeafRegions(content, cap, new XfaRect(content.X + reserve, content.Y, content.W - reserve, content.H));
                }
        }
    }
}
