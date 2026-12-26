using System.Text;
using Excise.Core.Content;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Draws each form field into its page as it is seen, and takes the widgets off. Used by
/// <see cref="PdfDocument.FlattenAcroForm"/>.
/// </summary>
/// <remarks>
/// <para>Every widget is drawn where it is, from its own <c>/AP /N</c>: what a normal save writes and what is on
/// screen. A text field or combo box without one, or whose form asks for new ones (<c>/NeedAppearances</c>), gets
/// one from <see cref="FieldAppearanceRegenerator"/>, and plain Helvetica where that refuses. An answer too long
/// for its box is drawn smaller, so that none of it is cut off.</para>
/// <para>A widget nobody sees on screen (Hidden, NoView, or in a hidden layer) is removed without being drawn,
/// and a password shows as asterisks: the page would otherwise state a value the form kept to itself.</para>
/// <para>Signature fields are left as they are.</para>
/// </remarks>
internal static class AcroFormFlattener
{
    private const PdfAnnotationFlags NotSeen = PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView;
    private const int PasswordFlag = 1 << 13;
    private const int ComboFlag = 1 << 17;
    private const double SmallestTextSize = 2;

    private sealed record FieldDrawTarget(PdfField Field, PdfRectangle Rect, string? ExportValue, PdfDictionary Widget);

    /// <summary>
    /// Bake the document's AcroForm into page content and drop the catalog
    /// <c>/AcroForm</c> entry. Returns the number of non-signature fields
    /// flattened, or 0 when the document has no form.
    /// </summary>
    public static int FlattenDocument(PdfDocument document)
    {
        var form = document.GetAcroForm();
        if (form == null) return 0;

        Flatten(document, form);

        document.Catalog.Remove("AcroForm");
        return form.Fields.Count(f => f.FieldType != PdfFieldType.Signature);
    }

    public static void Flatten(PdfDocument document, PdfAcroForm form)
    {
        var needsAppearances = document.Catalog.GetOptional("AcroForm") is { } raw
            && document.Resolve(raw) is PdfDictionary dictionary && dictionary.GetBool("NeedAppearances");

        // Each page's content is rewritten once, however many fields it holds.
        var byPage = new SortedDictionary<int, List<FieldDrawTarget>>();
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var field in form.Fields)
        {
            if (field.FieldType == PdfFieldType.Signature) continue;

            removed.UnionWith(field.WidgetDictionaries);
            foreach (var target in TargetsOf(field))
            {
                if (target.Page is not int page) continue;
                if (!byPage.TryGetValue(page, out var onPage)) byPage[page] = onPage = [];
                if (IsSeen(document, target.Drawing.Widget)) onPage.Add(target.Drawing);
            }
        }

        foreach (var (pageNumber, targets) in byPage)
        {
            var page = document.GetPage(pageNumber);
            if (targets.Count > 0) AppendFieldDrawing(document, page, targets, needsAppearances);
            RemoveWidgetAnnotations(document, page, removed);
        }
        foreach (var field in form.Fields)
            if (field.FieldType != PdfFieldType.Signature) EmptyValues(document, field);
    }

    /// <summary>
    /// A tagged file's structure tree still names each widget, so the widget is saved after it is off its page.
    /// It must not keep an answer the page does not show.
    /// </summary>
    private static void EmptyValues(PdfDocument document, PdfField field)
    {
        foreach (var part in field.WidgetDictionaries.Append(field.RawDictionary))
        {
            var current = part;
            for (var depth = 0; depth < 64 && current != null; depth++)
            {
                foreach (var key in new[] { "V", "DV", "RV", "AP" }) current.Remove(key);
                current = current.ResolveDictionary(document, "Parent");
            }
        }
    }

    private static IEnumerable<(int? Page, FieldDrawTarget Drawing)> TargetsOf(PdfField field)
    {
        if (field.Widgets.Count > 0)
            return field.Widgets.Select(w =>
                (w.PageNumber, new FieldDrawTarget(field, w.Rect, w.ExportValue, w.Dictionary ?? field.RawDictionary)));
        return field.Rect is { } rect
            ? [(field.PageNumber, new FieldDrawTarget(field, rect, ExportValue: null, field.RawDictionary))]
            : [];
    }

    private static bool IsSeen(PdfDocument document, PdfDictionary widget) =>
        ((PdfAnnotationFlags)widget.GetInt("F", 0) & NotSeen) == 0
        && (widget.GetOptional("OC") is not { } layer || OptionalContentVisibility.IsVisibleByDefault(document, layer));

    /// <summary>
    /// Stamp each widget's normal appearance (by <c>/AS</c> for a state dictionary) into the page
    /// content at its <c>/Rect</c>, with the same §12.5.5 mapping a pushbutton gets in
    /// <see cref="Flatten"/>. The widgets themselves are left to the caller. Used to bake generated
    /// XFA widgets into their page before redaction (#2028, decision 17), and to fix signature pictures in
    /// place (#2589).
    /// </summary>
    internal static void StampWidgetAppearances(PdfDocument document, PdfPage page, IReadOnlyList<PdfDictionary> widgets)
    {
        if (widgets.Count == 0)
            return;
        var sb = ClosedOffContent(page);
        foreach (var widget in widgets)
        {
            if (TryGetNumbers(document, document.Resolve(widget.GetOptional("Rect") ?? PdfNull.Instance) as PdfArray, 4, out var r))
            {
                var rect = new PdfRectangle(Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3]));
                StampWidgetAppearance(document, page, sb, widget, rect);
            }
        }
        page.SetContentStreamBytes(Encoding.Latin1.GetBytes(sb.ToString()));
    }

    /// <summary>The page's content, ended so that nothing it leaves on changes what is drawn after it.</summary>
    private static StringBuilder ClosedOffContent(PdfPage page)
    {
        PageContentIsolation.Isolate(page, always: true);
        var existing = page.GetContentStreamBytes();
        var sb = new StringBuilder(Encoding.Latin1.GetString(existing));
        if (existing.Length > 0 && existing[^1] != (byte)'\n') sb.Append('\n');
        return sb;
    }

    private static void AppendFieldDrawing(
        PdfDocument document, PdfPage page, List<FieldDrawTarget> targets, bool needsAppearances)
    {
        var sb = ClosedOffContent(page);
        foreach (var target in targets)
        {
            switch (target.Field.FieldType)
            {
                // A pushbutton has no value: all it shows is its appearance (#962).
                case PdfFieldType.Button when target.Field.IsPushButton:
                    StampWidgetAppearance(document, page, sb, target.Widget, target.Rect);
                    break;
                case PdfFieldType.Button:
                    DrawToggle(document, page, sb, target);
                    break;
                default:
                    DrawAnswer(document, page, sb, target, needsAppearances);
                    break;
            }
        }
        page.SetContentStreamBytes(Encoding.Latin1.GetBytes(sb.ToString()));
    }

    /// <summary>A check box or radio button: the state it is in, or an X where the file draws no states.</summary>
    private static void DrawToggle(PdfDocument document, PdfPage page, StringBuilder sb, FieldDrawTarget target)
    {
        var value = target.Field.Value;
        var isOn = !string.IsNullOrEmpty(value) && ShouldDrawButtonMark(target.Field, target, value);
        if (NormalAppearance(document, target.Widget) is not { } normal)
        {
            if (isOn) DrawCheckmark(sb, target.Rect, EnsureHelveticaResource(page));
            return;
        }
        // Without /AS, the state the value names. Never just any state: that could tick an empty box.
        if (normal is not PdfStream && target.Widget.GetNameOrNull("AS") == null)
        {
            var on = ((PdfDictionary)normal).Keys.FirstOrDefault(k => k.Value != "Off");
            if (!isOn || on == null) return;
            target.Widget["AS"] = on;
        }
        // On, in a state the file has no drawing for.
        if (!StampWidgetAppearance(document, page, sb, target.Widget, target.Rect)
            && isOn && target.Widget.GetNameOrNull("AS") != "Off")
            DrawCheckmark(sb, target.Rect, EnsureHelveticaResource(page));
    }

    /// <summary>A text field, a combo box or a list.</summary>
    private static void DrawAnswer(
        PdfDocument document, PdfPage page, StringBuilder sb, FieldDrawTarget target, bool needsAppearances)
    {
        var (field, widget) = (target.Field, target.Widget);
        var isPassword = field.FieldType == PdfFieldType.Text && (field.Flags & PasswordFlag) != 0;
        var isList = field.FieldType == PdfFieldType.Choice && (field.Flags & ComboFlag) == 0;
        var shown = field.DisplayText ?? field.Value;
        var hasAppearance = NormalAppearance(document, widget) is PdfStream;

        // An appearance is what the user sees, unless the form asks for new ones, or it cuts the answer off. A
        // password's could spell it out. A list's draws the whole list, which only the file can.
        var redraw = isPassword || !hasAppearance || needsAppearances
            ? FieldAppearanceRegenerator.Fit.Shrink
            : FieldAppearanceRegenerator.Fit.OnlyWhenCutOff;
        var isRedrawn = !(isList && hasAppearance) && FieldAppearanceRegenerator.TryRegenerate(
            document, field, widget, shown, AppearanceResources(document, widget),
            field.IsDisplayedRed ? "1 0 0 rg" : null, redraw);
        if ((isRedrawn || (hasAppearance && !isPassword && (isList || !needsAppearances)))
            && StampWidgetAppearance(document, page, sb, widget, target.Rect))
            return;

        if (string.IsNullOrEmpty(shown)) return;
        if (isPassword) shown = new string('*', new System.Globalization.StringInfo(shown).LengthInTextElements);
        DrawText(sb, target.Rect, shown, EnsureHelveticaResource(page), field.DefaultAppearanceFontSize ?? 10.0,
            Quadding(document, widget), field.IsDisplayedRed);
    }

    private static PdfObject? NormalAppearance(PdfDocument document, PdfDictionary widget) =>
        widget.ResolveDictionary(document, "AP")?.GetOptional("N") is { } normal
        && document.Resolve(normal) is PdfDictionary appearance ? appearance : null;

    private static PdfDictionary? AppearanceResources(PdfDocument document, PdfDictionary widget) =>
        NormalAppearance(document, widget) is PdfStream stream ? stream.ResolveDictionary(document, "Resources") : null;

    /// <summary><c>/Q</c>: 0 left, 1 centred, 2 right. From the widget, its field or the form.</summary>
    private static int Quadding(PdfDocument document, PdfDictionary widget)
    {
        var current = widget;
        for (var depth = 0; depth < 64 && current != null; depth++)
        {
            if (current.GetOptional("Q") is { } own && document.Resolve(own).TryGetNumber(out var q)) return (int)q;
            current = current.ResolveDictionary(document, "Parent");
        }
        return document.Catalog.ResolveDictionary(document, "AcroForm")?.GetInt("Q", 0) ?? 0;
    }

    /// <summary>
    /// Stamp a widget's /AP /N form XObject into the page content, mapped
    /// onto the widget rectangle by the §12.5.5 algorithm: transform the
    /// appearance /BBox through its /Matrix, then scale/translate that
    /// bounding box onto /Rect. The raw /N entry (normally an indirect
    /// reference) goes into the page's XObject resources unchanged, so the
    /// stream is shared, not copied.
    /// </summary>
    /// <returns>Whether there was an appearance to stamp.</returns>
    private static bool StampWidgetAppearance(
        PdfDocument document, PdfPage page, StringBuilder sb, PdfDictionary widget, PdfRectangle rect)
    {
        var rawAp = widget.GetOptional("AP");
        if (rawAp == null || document.Resolve(rawAp) is not PdfDictionary ap)
            return false;

        var rawAppearance = ap.GetOptional("N");
        var resolved = rawAppearance == null ? null : document.Resolve(rawAppearance);

        // /N may be a state subdictionary instead of a stream (checkbox-style
        // appearances). Pushbuttons normally carry a single stream; when a
        // state dict shows up anyway, follow /AS, else take the first entry.
        if (resolved is PdfDictionary states && resolved is not PdfStream)
        {
            var stateName = widget.GetNameOrNull("AS");
            rawAppearance = stateName != null ? states.GetOptional(stateName) : states.Values.FirstOrDefault();
            resolved = rawAppearance == null ? null : document.Resolve(rawAppearance);
        }

        if (resolved is not PdfStream appearance || rawAppearance == null)
            return false;

        // §12.5.5 Algorithm 8.1: the page draws `A cm`, then `Do` applies the form's /Matrix.
        if (!AppearanceMapping.TryMap(document, appearance, rect, out _, out var a))
            return false;
        // An annotation's appearance is drawn without /Subtype, a form XObject is not. Text without its own
        // fonts finds them in the form's /DR, which goes with the form.
        if (!appearance.ContainsKey("Subtype"))
            appearance.SetName("Subtype", "Form");
        if (!appearance.ContainsKey("Resources")
            && document.Catalog.ResolveDictionary(document, "AcroForm")?.GetOptional("DR") is { } formResources)
            appearance["Resources"] = formResources;
        var (sx, sy, ox, oy) = a;

        var name = AddXObjectResource(document, page, rawAppearance);

        sb.Append("q\n");
        sb.Append(PdfNumberFormatter.Format(sx)).Append(" 0 0 ")
          .Append(PdfNumberFormatter.Format(sy)).Append(' ')
          .Append(PdfNumberFormatter.Format(ox)).Append(' ')
          .Append(PdfNumberFormatter.Format(oy)).Append(" cm\n");
        sb.Append('/').Append(name).Append(" Do\n");
        sb.Append("Q\n");
        return true;
    }

    private static bool TryGetNumbers(PdfDocument document, PdfArray? array, int count, out double[] values)
        => AppearanceMapping.TryGetNumbers(document, array, count, out values);

    private static string AddXObjectResource(PdfDocument document, PdfPage page, PdfObject appearance)
    {
        var resources = page.Resources;
        if (resources == null)
        {
            resources = new PdfDictionary();
            page.Dictionary["Resources"] = resources;
        }

        var rawXObjects = resources.GetOptional("XObject");
        if (rawXObjects == null || document.Resolve(rawXObjects) is not PdfDictionary xobjects)
        {
            xobjects = new PdfDictionary();
            resources["XObject"] = xobjects;
        }

        var counter = 0;
        string name;
        do { name = $"FlatAP{counter++}"; } while (xobjects.ContainsKey(name));

        xobjects[name] = appearance;
        return name;
    }

    private static string EnsureHelveticaResource(PdfPage page)
    {
        // PdfPage.AddFont already de-dupes by base font name, so calling it
        // twice for the same font is a no-op the second time.
        return page.AddFont(PdfFont.Helvetica(10));
    }

    private static bool ShouldDrawButtonMark(PdfField field, FieldDrawTarget target, string value)
    {
        if (string.Equals(value, "Off", StringComparison.OrdinalIgnoreCase))
            return false;

        if (field.ButtonExportValues.Count <= 1)
            return true;

        return string.Equals(target.ExportValue, value, StringComparison.Ordinal);
    }

    private static void DrawText(
        StringBuilder sb, PdfRectangle rect, string value, string fontResourceName, double fontSize, int quadding, bool isRed)
    {
        // One line per line of the answer, top-down, wrapped at the box and in a size at which they all fit.
        value = value.Replace("\r\n", "\n").Replace('\r', '\n');
        var width = Math.Max(1, rect.Width - 4);
        int Fitting(double size) => Math.Max(1, (int)Math.Floor(Math.Max(1, rect.Height - 4) / (size * 1.2)));
        var font = PdfFont.Helvetica(fontSize);
        var lines = WrapLines(value, font, width);
        while (fontSize > SmallestTextSize
               && (lines.Count > Fitting(fontSize) || lines.Exists(line => font.MeasureWidth(line) > width)))
        {
            fontSize = Math.Max(SmallestTextSize, fontSize - 0.5);
            font = PdfFont.Helvetica(fontSize);
            lines = WrapLines(value, font, width);
        }
        var leading = fontSize * 1.2;

        var firstY = rect.Top - fontSize;     // top-aligned baseline
        if (firstY < rect.Bottom + 2.0)
            firstY = rect.Bottom + 2.0;       // single-line: sit just above the bottom edge

        sb.Append("q\n");
        sb.Append(PdfNumberFormatter.Format(rect.Left)).Append(' ')
          .Append(PdfNumberFormatter.Format(rect.Bottom)).Append(' ')
          .Append(PdfNumberFormatter.Format(rect.Width)).Append(' ')
          .Append(PdfNumberFormatter.Format(rect.Height))
          .Append(" re W n\n");
        sb.Append("BT\n");
        sb.Append('/').Append(fontResourceName).Append(' ')
          .Append(PdfNumberFormatter.Format(fontSize))
          .Append(" Tf\n");
        sb.Append(isRed ? "1 0 0 rg\n" : "0 g\n");

        double x = 0, y = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var room = width - font.MeasureWidth(lines[i]);
            var nextX = rect.Left + 2.0 + quadding switch { 1 => room / 2, 2 => room, _ => 0 };
            var nextY = firstY - i * leading;
            sb.Append(PdfNumberFormatter.Format(nextX - x)).Append(' ')
              .Append(PdfNumberFormatter.Format(nextY - y)).Append(" Td\n");
            sb.Append(font.EncodeString(lines[i])).Append(" Tj\n");
            (x, y) = (nextX, nextY);
        }

        sb.Append("ET\n");
        sb.Append("Q\n");
    }

    private static List<string> WrapLines(string value, PdfFont font, double width)
    {
        var lines = new List<string>();
        foreach (var paragraph in value.Split('\n'))
        {
            var line = paragraph;
            while (line.Length > 1 && font.MeasureWidth(line) > width)
            {
                var fits = 1;
                while (fits < line.Length && font.MeasureWidth(line[..(fits + 1)]) <= width) fits++;
                var breakAt = line.LastIndexOf(' ', fits);
                if (breakAt <= 0) breakAt = fits;
                lines.Add(line[..breakAt].TrimEnd());
                line = line[breakAt..].TrimStart();
            }
            lines.Add(line);
        }
        return lines;
    }

    private static void DrawCheckmark(StringBuilder sb, PdfRectangle rect, string fontResourceName)
    {
        // Draw a black "X" sized to the rect. Keeps things simple and font-
        // independent enough for MVP — Acrobat normally uses ZapfDingbats but
        // most readers will render an "X" in Helvetica fine.
        var size = Math.Max(2.0, Math.Min(rect.Width, rect.Height) * 0.7);
        var x = rect.Left + (rect.Width - size * 0.5) * 0.5;
        var y = rect.Bottom + (rect.Height - size) * 0.5;

        sb.Append("q\n");
        sb.Append("BT\n");
        sb.Append('/').Append(fontResourceName).Append(' ')
          .Append(PdfNumberFormatter.Format(size)).Append(" Tf\n");
        sb.Append("0 g\n");
        sb.Append(PdfNumberFormatter.Format(x)).Append(' ')
          .Append(PdfNumberFormatter.Format(y)).Append(" Td\n");
        sb.Append("(X) Tj\n");
        sb.Append("ET\n");
        sb.Append("Q\n");
    }

    private static void RemoveWidgetAnnotations(PdfDocument document, PdfPage page, HashSet<PdfDictionary> widgets)
    {
        var annotsObj = page.Dictionary.GetOptional("Annots");
        if (annotsObj == null) return;
        if (document.Resolve(annotsObj) is not PdfArray annots) return;

        for (int i = annots.Count - 1; i >= 0; i--)
        {
            var resolved = document.Resolve(annots[i]);
            if (resolved is PdfDictionary annotDict && widgets.Contains(annotDict))
                annots.RemoveAt(i);
        }
        page.InvalidateTextExtractionCache();   // a widget's appearance is page text
    }
}
