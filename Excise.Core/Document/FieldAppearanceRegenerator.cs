using System.Globalization;
using System.Text;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// #2017: redraw the <c>/AP /N</c> of a text or combo-box widget excise did
/// NOT author in this session (every document opened from a file, including one
/// Acrobat filled), from the widget's own <c>/DA</c> and the AcroForm
/// <c>/DR</c> fonts (ISO 32000-2 12.7.4.3, the route #1508 describes).
///
/// <para>The caller has already detached the stale appearance; this only adds
/// a new one. When it refuses (returns false), the widget is left with NO
/// <c>/AP</c> and the caller sets <c>/NeedAppearances</c>: <c>/V</c> holds the
/// value, a reader that honours the flag redraws it, and nothing carries or
/// draws the old value. That is not data loss, so a refusal never throws.</para>
///
/// <para>Refused (left to the reader): list boxes (their appearance draws the
/// whole option list), rotated widgets (<c>/MK /R</c>), composite (Type0) and
/// Type3 fonts, symbolic fonts, an embedded SUBSET font (its program may lack
/// the new glyphs), a font with no widths for a character, an encoding this
/// class cannot map a character through, and a <c>/DA</c> without a font.</para>
/// </summary>
internal static class FieldAppearanceRegenerator
{
    private const int FlagMultiline = 1 << 12;
    private const int FlagPassword = 1 << 13;
    private const int FlagCombo = 1 << 17;
    private const int FlagComb = 1 << 24;
    private const int FlagRichText = 1 << 25;

    private static readonly char[] DaWhitespace = { ' ', '\t', '\r', '\n', '\f', '\0' };

    /// <summary>What to do about an answer too long for its box at the size the field asks for.</summary>
    internal enum Fit
    {
        /// <summary>Keep the size, as on screen, where the rest can be scrolled to.</summary>
        AsSet,
        /// <summary>Draw it smaller, for a page that cannot be scrolled.</summary>
        Shrink,
        /// <summary>As <see cref="Shrink"/>, but refuse an answer that is not cut off: its appearance will do.</summary>
        OnlyWhenCutOff,
    }

    internal static bool TryRegenerate(PdfDocument document, PdfField field, PdfDictionary widget, string? value,
        PdfDictionary? previousAppearanceResources, string? colorOverride = null, Fit fit = Fit.AsSet)
    {
        if (!IsRedrawable(document, field, widget) || !TryReadSize(document, widget, out var width, out var height))
            return false;

        var acroForm = ResolveDict(document, document.Catalog.GetOptional("AcroForm"));
        if (NearestDefaultAppearance(document, acroForm, widget) is not { } da
            || !TryParseDefaultAppearance(da, out var fontName, out var size, out var color))
            return false;
        var fontObject = FindFontResource(document, acroForm, widget, fontName, previousAppearanceResources);
        if (fontObject == null || !SimpleFontMetrics.TryCreate(document, fontObject, out var metrics))
            return false;

        var multiline = field.FieldType == PdfFieldType.Text && ((field.Flags & FlagMultiline) != 0 || field.IsMultiline);
        if (!metrics.TryEncode(DrawnText(document, field, widget, value, multiline), out var codes))
            return false;

        var mk = ResolveDict(document, widget.GetOptional("MK"));
        var background = ColorOperator(document, mk?.GetOptional("BG"), fill: true);
        var borderColor = ColorOperator(document, mk?.GetOptional("BC"), fill: false);
        var border = BorderStyle(document, widget);
        if (borderColor == null) border.Width = 0;

        var cells = CombCells(document, field, widget);
        var layout = new FieldTextLayout(width, height, border.Style is "B" or "I" ? 2 * border.Width : border.Width,
            metrics, InheritedInt(document, widget, "Q") ?? acroForm?.GetInt("Q", 0) ?? 0);
        if (fit != Fit.AsSet)
        {
            // A rich answer has a layout of its own, which the plain text would lose. A comb and an open size always fit.
            var asked = size;
            if (size > 0 && cells == null && codes.Length > 0) size = layout.SizeThatFits(codes, size, multiline);
            if (fit == Fit.OnlyWhenCutOff && (size == asked || (field.Flags & FlagRichText) != 0)) return false;
        }

        var content = new StringBuilder();
        AppendBackground(content, layout, background);
        AppendBorder(content, layout, border, borderColor);
        // Variable text (§12.7.4.3): everything that depends on the value sits
        // inside /Tx BMC ... EMC.
        content.Append("/Tx BMC\n");
        if (codes.Length > 0)
        {
            var placed = cells is { } count ? layout.Comb(codes, size, count)
                : multiline ? layout.Multiline(codes, size)
                : layout.SingleLine(codes, size);
            AppendText(content, layout, fontName, colorOverride ?? color, placed.Size, placed.Runs);
        }
        content.Append("EMC\n");

        var ap = new PdfDictionary();
        ap["N"] = document.AddIndirectObject(AppearanceStream(content.ToString(), width, height, fontName, fontObject));
        widget["AP"] = ap;
        return true;
    }

    /// <summary>A text field or a combo box that isn't rotated. A list box's appearance draws every option.</summary>
    private static bool IsRedrawable(PdfDocument document, PdfField field, PdfDictionary widget)
    {
        if (field.FieldType != PdfFieldType.Text
            && (field.FieldType != PdfFieldType.Choice || (field.Flags & FlagCombo) == 0))
            return false;

        return ResolveDict(document, widget.GetOptional("MK"))?.GetOptional("R") is not { } turn
            || !document.Resolve(turn).TryGetNumber(out var rotation)
            || ((int)Math.Round(rotation) % 360 + 360) % 360 == 0;
    }

    /// <summary>The number of cells of a comb field (§12.7.5.3), or null for one that isn't.</summary>
    private static int? CombCells(PdfDocument document, PdfField field, PdfDictionary widget)
        => field.FieldType == PdfFieldType.Text
            && (field.Flags & (FlagComb | FlagMultiline | FlagPassword)) == FlagComb
            && InheritedInt(document, widget, "MaxLen") is > 0 and var cells
                ? cells
                : null;

    // ── writing ─────────────────────────────────────────────────────────────

    private static void AppendBackground(StringBuilder content, FieldTextLayout box, string? color)
    {
        if (color != null)
            content.Append("q ").Append(color).Append(" 0 0 ").Append(Fmt(box.Width)).Append(' ').Append(Fmt(box.Height)).Append(" re f Q\n");
    }

    /// <summary>The border (§12.5.6.19 /MK, §12.5.4 /BS): a line along the bottom, or a rectangle just inside the box.</summary>
    private static void AppendBorder(
        StringBuilder content, FieldTextLayout box, (double Width, string Style, string? Dash) border, string? color)
    {
        if (border.Width <= 0) return;
        content.Append("q ").Append(color).Append(' ').Append(Fmt(border.Width)).Append(" w ");
        if (border.Style == "D" && border.Dash != null) content.Append(border.Dash).Append(" 0 d ");
        var half = border.Width / 2;
        if (border.Style == "U")
            content.Append("0 ").Append(Fmt(half)).Append(" m ").Append(Fmt(box.Width)).Append(' ').Append(Fmt(half)).Append(" l S Q\n");
        else
            content.Append(Fmt(half)).Append(' ').Append(Fmt(half)).Append(' ')
                .Append(Fmt(box.Width - border.Width)).Append(' ').Append(Fmt(box.Height - border.Width)).Append(" re S Q\n");
    }

    private static void AppendText(
        StringBuilder content, FieldTextLayout box, string fontName, string color, double size, List<PlacedText> runs)
    {
        content.Append("q\n").Append(Fmt(box.Inset)).Append(' ').Append(Fmt(box.Inset)).Append(' ')
            .Append(Fmt(Math.Max(0, box.Width - 2 * box.Inset))).Append(' ')
            .Append(Fmt(Math.Max(0, box.Height - 2 * box.Inset))).Append(" re W n\nBT\n").Append(color).Append('\n');
        content.Append(PdfNameLiteral(fontName)).Append(' ').Append(Fmt(size)).Append(" Tf\n");
        foreach (var run in runs)
            AppendShow(content, run.X, run.Y, run.Codes);
        content.Append("ET\nQ\n");
    }

    private static PdfStream AppearanceStream(string content, double width, double height, string fontName, PdfObject font)
    {
        var fonts = new PdfDictionary();
        fonts[fontName] = font;
        var resources = new PdfDictionary();
        resources["Font"] = fonts;

        var bytes = Encoding.Latin1.GetBytes(content);
        var stream = new PdfDictionary();
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        var bbox = new PdfArray();
        bbox.Add((PdfObject)new PdfReal(0));
        bbox.Add((PdfObject)new PdfReal(0));
        bbox.Add((PdfObject)new PdfReal(width));
        bbox.Add((PdfObject)new PdfReal(height));
        stream["BBox"] = bbox;
        stream["Resources"] = resources;
        stream.SetInt("Length", bytes.Length);
        return new PdfStream(stream, bytes);
    }

    private static void AppendShow(StringBuilder content, double x, double y, byte[] codes)
    {
        content.Append("1 0 0 1 ").Append(Fmt(x)).Append(' ').Append(Fmt(y)).Append(" Tm\n(");
        foreach (var b in codes)
        {
            switch (b)
            {
                case (byte)'(': content.Append("\\("); break;
                case (byte)')': content.Append("\\)"); break;
                case (byte)'\\': content.Append("\\\\"); break;
                default:
                    if (b < 0x20 || b > 0x7E)
                        content.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
                    else
                        content.Append((char)b);
                    break;
            }
        }
        content.Append(") Tj\n");
    }

    private static string PdfNameLiteral(string name)
    {
        var sb = new StringBuilder("/");
        foreach (var b in Encoding.UTF8.GetBytes(name))
        {
            if (b < 0x21 || b > 0x7E || "()<>[]{}/%#".Contains((char)b))
                sb.Append('#').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            else
                sb.Append((char)b);
        }
        return sb.ToString();
    }

    // ── text ────────────────────────────────────────────────────────────────

    /// <summary>The text to draw: a password as asterisks, and a field with one line without its line breaks.</summary>
    private static string DrawnText(PdfDocument document, PdfField field, PdfDictionary widget, string? value, bool multiline)
    {
        var text = DisplayText(document, field, widget, value);
        if ((field.Flags & FlagPassword) != 0)
            text = new string('*', new StringInfo(text).LengthInTextElements);
        return multiline ? text : text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
    }

    /// <summary>The text the widget shows: a combo box shows the display string of an <c>[export display]</c> option.</summary>
    private static string DisplayText(PdfDocument document, PdfField field, PdfDictionary widget, string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (field.FieldType != PdfFieldType.Choice) return value;

        var optObj = InheritedObject(document, widget, "Opt");
        if (document.Resolve(optObj ?? PdfNull.Instance) is PdfArray options)
        {
            foreach (var item in options)
            {
                if (document.Resolve(item) is PdfArray pair && pair.Count >= 2
                    && TextOf(document, pair[0]) == value && TextOf(document, pair[1]) is { } display)
                    return display;
            }
        }
        return value;
    }

    private static string? TextOf(PdfDocument document, PdfObject obj) => document.Resolve(obj) switch
    {
        PdfString s => s.Value,
        PdfName n => n.Value,
        _ => null,
    };

    // ── /DA ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// The font name and size of the last <c>Tf</c> in <paramref name="da"/>, and
    /// its colour operators (<c>g</c>, <c>rg</c>, <c>k</c>; black when none).
    /// Anything else in a <c>/DA</c> is ignored.
    /// </summary>
    internal static bool TryParseDefaultAppearance(string da, out string fontName, out double size, out string colorOps)
    {
        fontName = string.Empty;
        size = 0;
        colorOps = "0 g";
        var tokens = da.Split(DaWhitespace, StringSplitOptions.RemoveEmptyEntries);
        var found = false;
        string? color = null;
        for (var i = 0; i < tokens.Length; i++)
        {
            switch (tokens[i])
            {
                case "Tf" when i >= 2 && tokens[i - 2].StartsWith('/')
                    && double.TryParse(tokens[i - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s):
                    fontName = DecodeName(tokens[i - 2][1..]);
                    size = Math.Abs(s);
                    found = fontName.Length > 0;
                    break;
                case "g" when Operands(tokens, i, 1) is { } g: color = g + " g"; break;
                case "rg" when Operands(tokens, i, 3) is { } rg: color = rg + " rg"; break;
                case "k" when Operands(tokens, i, 4) is { } k: color = k + " k"; break;
            }
        }
        if (color != null) colorOps = color;
        return found;
    }

    private static string? Operands(string[] tokens, int op, int count)
    {
        if (op < count) return null;
        var values = new string[count];
        for (var j = 0; j < count; j++)
        {
            if (!double.TryParse(tokens[op - count + j], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                return null;
            values[j] = Fmt(Math.Clamp(v, 0, 1));
        }
        return string.Join(' ', values);
    }

    private static string DecodeName(string raw)
    {
        if (raw.IndexOf('#') < 0) return raw;
        var bytes = new List<byte>();
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '#' && i + 2 < raw.Length
                && byte.TryParse(raw.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.Add((byte)raw[i]);
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>The <c>/DA</c> of the widget, a field above it, or the form.</summary>
    private static string? NearestDefaultAppearance(PdfDocument document, PdfDictionary? acroForm, PdfDictionary widget)
        => InheritedString(document, widget, "DA")
            ?? (acroForm?.GetOptional("DA") is { } formDa ? (document.Resolve(formDa) as PdfString)?.Value : null);

    /// <summary>The <c>/DA</c> font: AcroForm <c>/DR /Font</c>, else the old appearance's own resources (#1508).</summary>
    private static PdfObject? FindFontResource(PdfDocument document, PdfDictionary? acroForm, PdfDictionary widget,
        string fontName, PdfDictionary? previousAppearanceResources)
    {
        foreach (var resources in new[]
                 {
                     ResolveDict(document, acroForm?.GetOptional("DR")),
                     ResolveDict(document, widget.GetOptional("DR")),
                     previousAppearanceResources,
                 })
        {
            if (resources == null) continue;
            if (ResolveDict(document, resources.GetOptional("Font")) is { } fonts && fonts.TryGetValue(fontName, out var font))
                return font;
        }
        return null;
    }

    // ── widget geometry and border ──────────────────────────────────────────

    private static (double Width, string Style, string? Dash) BorderStyle(PdfDocument document, PdfDictionary widget)
    {
        var width = 1.0;
        var style = "S";
        string? dash = null;
        if (ResolveDict(document, widget.GetOptional("BS")) is { } bs)
        {
            if (bs.GetOptional("W") is { } w && document.Resolve(w).TryGetNumber(out var bw)) width = Math.Max(0, bw);
            style = bs.GetNameOrNull("S") ?? "S";
            if (style == "D")
            {
                var parts = new List<string>();
                if (document.Resolve(bs.GetOptional("D") ?? PdfNull.Instance) is PdfArray d)
                    foreach (var item in d)
                        if (document.Resolve(item).TryGetNumber(out var n) && n >= 0) parts.Add(Fmt(n));
                dash = "[" + (parts.Count > 0 ? string.Join(' ', parts) : "3") + "]";
            }
        }
        else if (document.Resolve(widget.GetOptional("Border") ?? PdfNull.Instance) is PdfArray border && border.Count >= 3
                 && document.Resolve(border[2]).TryGetNumber(out var legacy))
        {
            width = Math.Max(0, legacy);
        }
        return (width, style, dash);
    }

    private static string? ColorOperator(PdfDocument document, PdfObject? colorObj, bool fill)
    {
        if (document.Resolve(colorObj ?? PdfNull.Instance) is not PdfArray color) return null;
        var values = new List<string>();
        foreach (var item in color)
        {
            if (!document.Resolve(item).TryGetNumber(out var v)) return null;
            values.Add(Fmt(Math.Clamp(v, 0, 1)));
        }
        var op = values.Count switch
        {
            1 => fill ? "g" : "G",
            3 => fill ? "rg" : "RG",
            4 => fill ? "k" : "K",
            _ => null,
        };
        return op == null ? null : string.Join(' ', values) + " " + op;
    }

    /// <summary>The width and height of <c>/Rect</c>; false when it is missing, malformed or empty.</summary>
    private static bool TryReadSize(PdfDocument document, PdfDictionary widget, out double width, out double height)
    {
        width = height = 0;
        if (document.Resolve(widget.GetOptional("Rect") ?? PdfNull.Instance) is not PdfArray array || array.Count < 4)
            return false;
        var v = new double[4];
        for (var i = 0; i < 4; i++)
            if (!document.Resolve(array[i]).TryGetNumber(out v[i]) || !double.IsFinite(v[i]))
                return false;
        width = Math.Abs(v[2] - v[0]);
        height = Math.Abs(v[3] - v[1]);
        return width > 0 && height > 0;
    }

    // ── inheritance (§12.7.4.4) ─────────────────────────────────────────────

    private static PdfObject? InheritedObject(PdfDocument document, PdfDictionary widget, string key)
    {
        var current = widget;
        for (var depth = 0; depth < 64 && current != null; depth++)
        {
            if (current.GetOptional(key) is { } value) return value;
            current = ResolveDict(document, current.GetOptional("Parent"));
        }
        return null;
    }

    private static string? InheritedString(PdfDocument document, PdfDictionary widget, string key)
        => document.Resolve(InheritedObject(document, widget, key) ?? PdfNull.Instance) is PdfString s ? s.Value : null;

    private static int? InheritedInt(PdfDocument document, PdfDictionary widget, string key)
        => InheritedObject(document, widget, key) is { } obj && document.Resolve(obj).TryGetNumber(out var n)
            ? (int)n
            : null;

    private static PdfDictionary? ResolveDict(PdfDocument document, PdfObject? obj)
        => obj == null ? null : document.Resolve(obj) as PdfDictionary;

    private static string Fmt(double value) => PdfNumberFormatter.Format(value);
}
