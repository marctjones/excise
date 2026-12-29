using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using static Excise.Core.Document.PdfAnnotationAppearances;

namespace Excise.Core.Document;

/// <summary>
/// What a comment that brings no appearance looks like, worked out from what it says of itself (#2876). The
/// page renderer draws this, and an imported comment is saved with it, so both show the same. Which kinds are
/// drawn, and how, is measured against other readers in <c>tests/annotation-synthesis-policy.json</c>.
/// Form fields are not here: their drawing on screen and their saved appearance follow different rules.
/// </summary>
/// <param name="Rect">Where <paramref name="Form"/> goes: its /BBox maps onto this (§12.5.5). It covers the comment's own /Rect.</param>
/// <param name="Form">Not part of the document, and nothing is added to the document to make it.</param>
/// <param name="TextLeftOut">Text the standard fonts can't write, which the form leaves out.</param>
internal sealed record AnnotationLook(PdfRectangle Rect, PdfStream Form, string? TextLeftOut = null)
{
    /// <summary>The text size when the comment gives none, or 0 for automatic: what mutool takes.</summary>
    internal const double DefaultTextSize = 12;

    /// <summary>Arrowheads and the like are six line widths long, with sides at 30 degrees, as Poppler and Ghostscript draw them.</summary>
    private const double Wing = 0.577;

    private static readonly ConditionalWeakTable<PdfDocument, ConcurrentDictionary<string, PdfDictionary>> Fonts = new();

    /// <summary>Null when there is nothing to draw: another kind, or one that lacks what its kind needs, such as the ends of a line.</summary>
    internal static AnnotationLook? Of(PdfDocument document, PdfAnnotation comment)
    {
        var look = comment.Subtype switch
        {
            PdfAnnotationSubtype.Text => DrawNote(comment),
            PdfAnnotationSubtype.FreeText => DrawFreeText(document, comment),
            PdfAnnotationSubtype.Square or PdfAnnotationSubtype.Circle => DrawShape(comment),
            PdfAnnotationSubtype.Line => DrawLine(comment),
            PdfAnnotationSubtype.Polygon or PdfAnnotationSubtype.PolyLine => DrawVertices(comment),
            PdfAnnotationSubtype.Ink => DrawInk(comment),
            PdfAnnotationSubtype.Highlight or PdfAnnotationSubtype.Underline
                or PdfAnnotationSubtype.Squiggly or PdfAnnotationSubtype.StrikeOut => DrawTextMarkup(document, comment),
            _ => null,
        };
        if (look != null)
            Fade(look.Form, look.Rect, comment.RawDictionary.GetNumber("CA", 1));
        return look;
    }

    /// <summary>
    /// Opacity (<c>/CA</c>), which has to be in the appearance: a reader ignores the entry when there is one
    /// (§12.5.2 Table 166). The finished comment fades as one, so a border doesn't show the fill under it,
    /// and crossing strokes don't darken each other: mutool and Poppler do the same (#1072).
    /// </summary>
    internal static void Fade(PdfStream form, PdfRectangle rect, double opacity)
    {
        if (opacity is not (>= 0 and < 1))
            return;
        var whole = new PdfStream(form.DecodedData);
        foreach (var key in new[] { "Type", "Subtype", "FormType", "BBox", "Resources" })
            whole[key] = form[key];
        var group = new PdfDictionary();
        group.SetName("S", "Transparency");
        whole["Group"] = group;

        var state = new PdfDictionary();
        state.SetNumber("CA", opacity);
        state.SetNumber("ca", opacity);
        // A highlight blends with the page, not with the group it is in.
        if (whole.GetDirectDictionaryOrNull("Resources")?.GetDirectDictionaryOrNull("ExtGState")?.GetDirectDictionaryOrNull("GS0") is { } blend)
        {
            state["BM"] = blend["BM"];
            blend.Remove("BM");
        }
        form["Resources"] = new PdfDictionary
        {
            ["ExtGState"] = new PdfDictionary { ["GSOpacity"] = state },
            ["XObject"] = new PdfDictionary { ["Fm0"] = whole },
        };
        form.DecodedData = "/GSOpacity gs\n/Fm0 Do\n"u8.ToArray();
    }

    /// <summary>Add a form to the document, with the font and the group it uses as objects of their own (§7.3.8.1).</summary>
    internal static PdfReference Save(PdfDocument document, PdfStream form)
    {
        var resources = form.GetDirectDictionaryOrNull("Resources");
        if (resources?.GetDirectDictionaryOrNull("Font") is { } fonts)
            foreach (var name in fonts.Keys.ToList())
                if (fonts[name] is PdfDictionary font)
                    fonts[name] = document.AddIndirectObject(new PdfFont(name, font.GetName("BaseFont"), 1).CreateFontDictionary());
        if (resources?.GetDirectDictionaryOrNull("XObject") is { } forms)
            foreach (var name in forms.Keys.ToList())
                if (forms[name] is PdfStream inner)
                    forms[name] = Save(document, inner);
        return document.AddIndirectObject(form);
    }

    /// <summary>
    /// A note's icon at the upper left of its /Rect, in the note's color. §12.5.6.4: its size is fixed
    /// whatever the /Rect, and its text is read in the card it opens (#2455).
    /// </summary>
    private static AnnotationLook? DrawNote(PdfAnnotation note)
    {
        var r = note.Rect.Normalize();
        var rect = Around(
            [(r.Left, r.Top - PdfAnnotation.TextIconSize), (r.Left + PdfAnnotation.TextIconSize, r.Top)], 0, r);
        return new(rect, BuildTextIconAppearanceStream(rect, note.Color));
    }

    /// <summary>
    /// A Square or Circle. Without a color of any kind there is nothing to draw with, and picking one would
    /// invent content (#889). Its interior alone is enough (#1055).
    /// </summary>
    private static AnnotationLook? DrawShape(PdfAnnotation shape)
    {
        // A stated width of 0 means no border (§12.5.4).
        var width = shape.Color == null ? 0 : Width(shape);
        if (width == 0 && shape.InteriorColor == null)
            return null;
        // §12.5.6.8 puts the border inside /Rect (#1073), where redaction looks for the comment. One too wide
        // for that keeps the shape it can.
        var rect = shape.Rect.Normalize();
        return new(rect, BuildShapeAppearanceStream(rect, shape.Subtype == PdfAnnotationSubtype.Circle,
            shape.Color ?? default, shape.InteriorColor, width, Dash(shape)));
    }

    private static AnnotationLook? DrawLine(PdfAnnotation line)
    {
        if (line.LineEndpoints is not { } l || line.Color is not { } color)
            return null;
        var width = StrokeWidth(line);
        var (start, end) = line.LineEndings ?? ("None", "None");
        var head = HeadSize(width);
        var rect = Around([(l.X1, l.Y1), (l.X2, l.Y2)],
            Reach(start, end, head, width), line.Rect.Normalize());
        return new(rect, BuildLineAppearanceStream(rect, l.X1, l.Y1, l.X2, l.Y2, color, width, start, end, head,
            line.InteriorColor, Wing, Dash(line)));
    }

    /// <summary>How far a line and its endings go past its points. A reversed arrow has its corners beyond the end.</summary>
    private static double Reach(string start, string end, double head, double width) =>
        (start, end) is ("None", "None") ? width / 2
        : start.StartsWith('R') || end.StartsWith('R') ? head * Math.Sqrt(1 + Wing * Wing) + width
        : head + width / 2;

    /// <summary>
    /// A Polygon or PolyLine. Only a Polygon has an inside to fill (#1069), and like a Square it can have an
    /// interior and no border, or a border of width 0.
    /// </summary>
    private static AnnotationLook? DrawVertices(PdfAnnotation shape)
    {
        if (shape.Vertices is not { Count: >= 2 } corners)
            return null;
        var isClosed = shape.Subtype == PdfAnnotationSubtype.Polygon;
        var width = shape.Color == null ? 0 : isClosed ? Width(shape) : StrokeWidth(shape);
        if (width == 0 && (!isClosed || shape.InteriorColor == null))
            return null;
        (string Start, string End)? endings = isClosed ? null : shape.LineEndings ?? ("None", "None");
        var head = HeadSize(width);
        var rect = Around(corners, endings is var (start, end) ? Reach(start, end, head, width) : width / 2, shape.Rect.Normalize());
        return new(rect, BuildPolyAppearanceStream(rect, corners, isClosed, shape.Color ?? default, shape.InteriorColor,
            width, Dash(shape), endings, head, Wing));
    }

    /// <summary>
    /// Ink, as straight lines between its points. The spec leaves the curve to the producer, and lines through
    /// the stated points invent least (§12.5.6.13).
    /// </summary>
    private static AnnotationLook? DrawInk(PdfAnnotation ink)
    {
        if (ink.InkStrokes is not { Count: > 0 } strokes || ink.Color is not { } color)
            return null;
        var width = StrokeWidth(ink);
        var rect = Around(strokes.SelectMany(s => s).ToList(), width / 2, ink.Rect.Normalize());
        return new(rect, BuildInkAppearanceStream(rect, strokes, color, width, Dash(ink)));
    }

    /// <summary>
    /// A Highlight, Underline, StrikeOut or Squiggly without a color is black, except the Highlight. mutool and
    /// Poppler paint that black too, which hides the text it should draw attention to and looks like a redaction
    /// that was never made. The spec is silent, so it is yellow, as in PDFium.
    /// </summary>
    private static AnnotationLook? DrawTextMarkup(PdfDocument document, PdfAnnotation markup)
    {
        var lines = MarkedLines(document, markup).Where(l => l.Rect.Width >= 0.5 && l.Rect.Height >= 0.5).ToList();
        if (lines.Count == 0)
            return null;
        var cover = markup.Rect.Normalize();
        if (markup.Subtype == PdfAnnotationSubtype.Highlight)
        {
            var ends = lines.SelectMany(l =>
            {
                var over = l.Cross * 0.2;
                return new[] { l.At(-over, 0), l.At(l.Along + over, l.Cross) };
            }).ToList();
            var rect = Around(ends, 0, cover);
            return new(rect, BuildHighlightAppearanceStream(rect, lines, markup.Color ?? (1, 1, 0)));
        }
        var (area, form) = BuildTextMarkupAppearance(
            lines, markup.Subtype.ToString(), markup.Color ?? default, MarkupLine.InsideBox, cover);
        return new(area, form);
    }

    /// <summary>
    /// The marked lines, each with the way its text reads: from the first point of its quad to the second, as
    /// mutool, Poppler and Ghostscript take it. An order of points that no reader writes counts as upright.
    /// </summary>
    private static IEnumerable<MarkedLine> MarkedLines(PdfDocument document, PdfAnnotation markup)
    {
        if (markup.QuadPoints is not { Count: > 0 } boxes
            || document.Resolve(markup.RawDictionary.GetOptional("QuadPoints") ?? PdfNull.Instance) is not PdfArray points)
            return [new MarkedLine(markup.Rect.Normalize())];
        return boxes.Select((box, i) =>
        {
            double At(int n) => points.NumberAt(8 * i + n, document);
            double dx = At(2) - At(0), dy = At(3) - At(1);
            // From the edge of the first two points to the edge of the last two.
            double downY = At(5) + At(7) - At(1) - At(3);
            if (box.Height > box.Width && Math.Abs(dy) > Math.Abs(dx))
                return new MarkedLine(box, 0, Math.Sign(dy));
            return dx < 0 && Math.Abs(dx) > Math.Abs(dy) && downY > 0 ? new MarkedLine(box, -1) : new MarkedLine(box);
        });
    }

    /// <summary>
    /// A FreeText: /C behind it, a border in the text's color, and its text wrapped to the box (§12.5.6.6).
    /// Without a /DA the text is black Helvetica, as in mutool, Poppler and Ghostscript.
    /// </summary>
    private static AnnotationLook? DrawFreeText(PdfDocument document, PdfAnnotation note)
    {
        var rect = note.Rect.Normalize();
        var (family, size, color) = TextStyle(document, note.RawDictionary.GetStringOrNull("DA"));
        var text = note.Contents?.Replace('\t', ' ');
        var font = new PdfFont("Helv", family, size);
        var isWritable = string.IsNullOrEmpty(text) || font.CanEncodeFully(text.Replace("\r", "").Replace("\n", ""));
        var form = BuildFreeTextAppearanceStream(rect, isWritable ? text : null, font,
            Fonts.GetOrCreateValue(document).GetOrAdd(family, _ => font.CreateFontDictionary()),
            color, (PdfFreeTextQuadding)Math.Clamp(note.RawDictionary.GetInt("Q", 0), 0, 2), Width(note), note.Color, Dash(note));
        return new(rect, form, isWritable ? null : text);
    }

    private static (string Font, double Size, (double R, double G, double B) Color) TextStyle(PdfDocument document, string? da)
    {
        if (da == null)
            return (PdfFont.StandardFonts.Helvetica, DefaultTextSize, default);
        _ = FieldAppearanceRegenerator.TryParseDefaultAppearance(da, out var name, out var size, out var operators);
        return (StandardFont(document, name), size > 0 ? Math.Clamp(size, 1, 500) : DefaultTextSize, PdfField.TextColor(operators));
    }

    /// <summary>
    /// The standard font closest to the one /DA names. The name is a resource of the form (§12.7.4.3), and what
    /// it stands for decides; without one, the usual short names (Helv, TiRo, Cour) do.
    /// </summary>
    private static string StandardFont(PdfDocument document, string name)
    {
        PdfDictionary? In(PdfDictionary? from, string key) =>
            from?.GetOptional(key) is { } value ? document.Resolve(value) as PdfDictionary : null;
        var font = In(In(In(In(document.Catalog, "AcroForm"), "DR"), "Font"), name)?.GetNameOrNull("BaseFont") ?? name;
        bool Has(params string[] parts) => parts.Any(p => font.Contains(p, StringComparison.OrdinalIgnoreCase));
        var bold = Has("Bold", "HeBo", "TiBo", "CoBo", "HeBI", "TiBI", "CoBI");
        var italic = Has("Italic", "Oblique", "HeOb", "TiIt", "CoOb", "HeBI", "TiBI", "CoBI");
        return Has("Cour", "CoBo", "CoOb", "CoBI")
            ? "Courier" + Style("Oblique", "")
            : Has("Times", "TiRo", "TiBo", "TiIt", "TiBI") ? "Times" + Style("Italic", "-Roman") : "Helvetica" + Style("Oblique", "");
        string Style(string slanted, string plain) =>
            (bold, italic) switch { (true, true) => "-Bold" + slanted, (true, _) => "-Bold", (_, true) => "-" + slanted, _ => plain };
    }

    private static double Width(PdfAnnotation comment) => Math.Clamp(comment.BorderWidth ?? 1, 0, 100);

    /// <summary>For a kind that is only its stroke, a stated width of 0 is still a line: without it nothing would show.</summary>
    private static double StrokeWidth(PdfAnnotation comment) => Width(comment) is > 0 and var width ? width : 1;

    private static double HeadSize(double lineWidth) => Math.Max(6, lineWidth * 6);

    /// <summary>
    /// The dash operator of the comment's border, or nothing for a solid one (§12.5.4, #1073). The pattern is in
    /// points. A dashed /BS without /D takes [3], and /Border has its pattern in the fourth place.
    /// </summary>
    private static string Dash(PdfAnnotation comment)
    {
        var hasStyle = comment.RawDictionary.GetOptional("BS") != null;
        if (hasStyle ? comment.BorderStyle != "D" : comment.BorderDashPattern is not { Count: > 0 })
            return "";
        var dashes = comment.BorderDashPattern is { Count: > 0 and <= 10 } given ? given.Where(d => d >= 0).ToArray() : [3];
        return dashes.Sum() > 0
            ? string.Create(CultureInfo.InvariantCulture, $"[{string.Join(' ', dashes.Select(PdfNumberFormatter.Format))}] 0 d\n")
            : "";
    }
}
