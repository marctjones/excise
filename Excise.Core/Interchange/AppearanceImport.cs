using System.Globalization;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Filters;
using Excise.Core.Primitives;

namespace Excise.Core.Interchange;

/// <summary>
/// How an imported comment looks (<c>/AP /N</c>, ISO 32000-2 §12.5.5): the appearance in the data file is
/// checked before it is copied, and one is drawn for a comment that has none, so every reader shows the same.
/// </summary>
internal static class AppearanceImport
{
    private const int MaxObjects = 1000;
    /// <summary>Copying recurses through references, so the nesting of all the objects together is what counts.</summary>
    private const int MaxNesting = 3000;
    private const long MaxDecodedBytes = 256L * 1024 * 1024;

    private static readonly StreamDecompressor Decompressor = new();

    /// <summary>Give a stream read from a data file its decoded data. False when it cannot be decoded.</summary>
    internal static bool TryDecode(PdfStream stream)
    {
        if (!stream.IsFiltered || stream.IsDecoded)
            return true;
        try
        {
            Decompressor.Decompress(stream);
            return true;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Decode the streams <paramref name="value"/> reaches, ready to copy. False when they are too many, too
    /// large or damaged. JPEG images stay as they are; the renderer decodes those.
    /// </summary>
    internal static bool TryPrepare(PdfObject value, PdfDocument objects)
    {
        var seen = new HashSet<int>();
        var waiting = new Queue<PdfObject>([value]);
        var nesting = 0;
        var decoded = 0L;
        while (waiting.TryDequeue(out var next))
        {
            nesting += Depth(next);
            if (nesting > MaxNesting || seen.Count > MaxObjects)
                return false;
            if (next is PdfStream stream)
            {
                if (!TryDecode(stream) && (stream.Filters.Count == 0 ? "" : stream.Filters[^1]) is not ("DCTDecode" or "DCT" or "JPXDecode"))
                    return false;
                decoded += stream.IsDecoded ? stream.DecodedData.LongLength : stream.EncodedData.LongLength;
                if (decoded > MaxDecodedBytes)
                    return false;
            }
            foreach (var number in FdfFormat.References(next))
                if (seen.Add(number))
                    waiting.Enqueue(objects.Resolve(new PdfReference(number, 0)));
        }
        return true;
    }

    private static int Depth(PdfObject value) => value switch
    {
        PdfArray array => 1 + array.Select(Depth).DefaultIfEmpty().Max(),
        PdfDictionary dictionary => 1 + dictionary.Values.Select(Depth).DefaultIfEmpty().Max(),
        _ => 0,
    };

    /// <summary>
    /// Draw a comment from what it says of itself. Nothing is drawn for one that lacks what its kind needs,
    /// such as the ends of a line.
    /// </summary>
    internal static void Draw(PdfDocument document, int pageNumber, PdfDictionary annotation)
    {
        var rect = Rect(document, annotation);
        var border = annotation.GetOptional("BS") is { } bs ? document.Resolve(bs) as PdfDictionary : null;
        var width = Math.Clamp(border?.GetNumber("W", 1) ?? 1, 0, 100);
        var colour = Colour(document, annotation, "C");
        var stroke = colour ?? (0, 0, 0);
        var interior = Colour(document, annotation, "IC");
        var isDrawn = rect.Width > 0 && rect.Height > 0;

        PdfStream? form = null;
        switch (annotation.GetNameOrNull("Subtype"))
        {
            case "Text":
                if (!isDrawn)
                    rect = new PdfRectangle(rect.Left, rect.Top - PdfAnnotation.TextIconSize, rect.Left + PdfAnnotation.TextIconSize, rect.Top);
                form = PdfAnnotationAppearances.BuildTextIconAppearanceStream(rect);
                break;
            case "Highlight":
                var quads = Quads(document, annotation, rect);
                if (quads.Count == 0)
                    return;
                rect = new PdfRectangle(
                    quads.Min(q => q.Left - PdfAnnotationAppearances.HighlightOvershoot(q)), quads.Min(q => q.Bottom),
                    quads.Max(q => q.Right + PdfAnnotationAppearances.HighlightOvershoot(q)), quads.Max(q => q.Top));
                form = PdfAnnotationAppearances.BuildHighlightAppearanceStream(rect, quads, colour ?? (1, 1, 0));
                break;
            case "Underline" or "StrikeOut" or "Squiggly":
                var lines = Quads(document, annotation, rect);
                if (lines.Count == 0)
                    return;
                (rect, form) = PdfAnnotationAuthoring.TextMarkupLook(
                    document, pageNumber, lines, annotation.GetName("Subtype"), stroke);
                break;
            case "Square" or "Circle" when isDrawn && (width > 0 || interior != null):
                form = PdfAnnotationAppearances.BuildShapeAppearanceStream(
                    rect, annotation.GetNameOrNull("Subtype") == "Circle", stroke, interior, width);
                break;
            case "Line" when Points(document, annotation, "L") is { Count: 2 } ends && ends[0] != ends[1] && width > 0:
                var styles = annotation.GetOptional("LE") is { } le && document.Resolve(le) is PdfArray { Count: 2 } both
                    ? both.Select(s => Ending((document.Resolve(s) as PdfName)?.Value)).ToArray()
                    : ["None", "None"];
                var head = Math.Max(6, width * 4);
                rect = Around(ends, width / 2 + (styles.All(s => s == "None") ? 0 : head));
                form = PdfAnnotationAppearances.BuildLineAppearanceStream(
                    rect, ends[0].X, ends[0].Y, ends[1].X, ends[1].Y, stroke, width, styles[0], styles[1], head);
                break;
            case "Polygon" or "PolyLine" when Points(document, annotation, "Vertices") is { Count: >= 2 } corners && (width > 0 || interior != null):
                rect = Around(corners, width / 2);
                form = PdfAnnotationAppearances.BuildPolyAppearanceStream(
                    rect, corners, annotation.GetNameOrNull("Subtype") == "Polygon", stroke, interior, width);
                break;
            case "Ink" when width > 0:
                var strokes = Strokes(document, annotation);
                if (strokes.Count == 0)
                    return;
                rect = Around(strokes.SelectMany(s => s), width / 2);
                form = PdfAnnotationAppearances.BuildInkAppearanceStream(rect, strokes, stroke, width);
                break;
            case "FreeText" when isDrawn:
                var size = 12.0;
                (double, double, double) ink = (0, 0, 0);
                if (annotation.GetStringOrNull("DA") is { } da)
                {
                    if (PdfField.ParseDefaultAppearanceFontSize(da) is { } given)
                        size = Math.Clamp(given, 1, 500);
                    _ = FieldAppearanceRegenerator.TryParseDefaultAppearance(da, out _, out _, out var operators);
                    ink = TextColour(operators);
                }
                form = PdfAnnotationAppearances.BuildFreeTextAppearanceStream(document, rect, annotation.GetStringOrNull("Contents") ?? "",
                    size, ink, (PdfFreeTextQuadding)Math.Clamp(annotation.GetInt("Q", 0), 0, 2), border == null ? 0 : width, colour);
                break;
            case "Stamp" when isDrawn:
                var label = annotation.GetNameOrNull("Name") is { Length: > 0 } name && !name.StartsWith('#')
                    ? annotation.Get<PdfName>("Name").Text
                    : annotation.GetStringOrNull("Subj") ?? "Stamp";
                form = PdfAnnotationAppearances.BuildStampAppearanceStream(document, rect, label, colour ?? (0.8, 0, 0));
                break;
            case "Caret" when isDrawn:
                form = Caret(rect, stroke);
                break;
        }
        if (form == null)
            return;

        Style(form, annotation.GetNumber("CA", 1), border);
        annotation["Rect"] = PdfArray.FromRectangle(rect.Left, rect.Bottom, rect.Right, rect.Top);
        annotation["AP"] = new PdfDictionary { ["N"] = document.AddIndirectObject(form) };
    }

    internal static PdfRectangle Rect(PdfDocument document, PdfDictionary annotation) =>
        annotation.GetOptional("Rect") is { } value && document.Resolve(value) is PdfArray { Count: 4 } sides
            ? new PdfRectangle(sides.NumberAt(0, document), sides.NumberAt(1, document),
                sides.NumberAt(2, document), sides.NumberAt(3, document)).Normalize()
            : default;

    /// <summary>
    /// Opacity and dashes, set before the drawing begins. They have to be in the appearance: a reader ignores
    /// <c>/CA</c> and <c>/BS</c> when there is one (§12.5.2 Table 166).
    /// </summary>
    private static void Style(PdfStream form, double opacity, PdfDictionary? border)
    {
        var start = "";
        if (border?.GetNameOrNull("S") == "D")
        {
            var dashes = border.GetDirectArrayOrNull("D") is { Count: > 0 and <= 10 } given
                ? given.Select((_, i) => Math.Max(0, given.NumberAt(i, null))).ToArray()
                : [3];
            if (dashes.Sum() > 0)
                start += string.Create(CultureInfo.InvariantCulture, $"[{string.Join(' ', dashes.Select(PdfNumberFormatter.Format))}] 0 d\n");
        }
        if (opacity is >= 0 and < 1)
        {
            var resources = form.GetDirectDictionaryOrNull("Resources") ?? new PdfDictionary();
            var states = resources.GetDirectDictionaryOrNull("ExtGState") ?? new PdfDictionary();
            var state = new PdfDictionary();
            state.SetNumber("CA", opacity);
            state.SetNumber("ca", opacity);
            states["GSOpacity"] = state;
            resources["ExtGState"] = states;
            form["Resources"] = resources;
            start += "/GSOpacity gs\n";
        }
        if (start.Length > 0)
            form.DecodedData = [.. Encoding.ASCII.GetBytes(start), .. form.DecodedData];
    }

    /// <summary>The endings Excise can draw; the others are left off the line, and kept in <c>/LE</c>.</summary>
    private static string Ending(string? style) => style is "OpenArrow" or "ClosedArrow" ? style : "None";

    private static PdfStream Caret(PdfRectangle rect, (double R, double G, double B) colour)
    {
        static string N(double v) => PdfNumberFormatter.Format(v);
        double w = rect.Width, h = rect.Height;
        var form = new PdfStream(Encoding.ASCII.GetBytes(
            $"{N(colour.R)} {N(colour.G)} {N(colour.B)} rg\n0 0 m {N(w / 2)} {N(h * 0.4)} {N(w / 2)} {N(h)} {N(w / 2)} {N(h)} c "
            + $"{N(w / 2)} {N(h)} {N(w / 2)} {N(h * 0.4)} {N(w)} 0 c h f\n"));
        form.SetName("Type", "XObject");
        form.SetName("Subtype", "Form");
        form["BBox"] = PdfArray.FromRectangle(0, 0, w, h);
        form["Resources"] = new PdfDictionary();
        return form;
    }

    private static (double R, double G, double B)? Colour(PdfDocument document, PdfDictionary annotation, string key)
    {
        if (annotation.GetOptional(key) is not { } value || document.Resolve(value) is not PdfArray c)
            return null;
        double At(int i) => Math.Clamp(c.NumberAt(i, document), 0, 1);
        return c.Count switch
        {
            1 => (At(0), At(0), At(0)),
            3 => (At(0), At(1), At(2)),
            4 => (1 - Math.Min(1, At(0) + At(3)), 1 - Math.Min(1, At(1) + At(3)), 1 - Math.Min(1, At(2) + At(3))),
            _ => null,
        };
    }

    private static (double, double, double) TextColour(string operators)
    {
        var tokens = operators.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var v = tokens[..^1].Select(t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 0, 1) : 0).ToArray();
        return (tokens[^1], v.Length) switch
        {
            ("rg", 3) => (v[0], v[1], v[2]),
            ("k", 4) => (1 - Math.Min(1, v[0] + v[3]), 1 - Math.Min(1, v[1] + v[3]), 1 - Math.Min(1, v[2] + v[3])),
            ("g", 1) => (v[0], v[0], v[0]),
            _ => (0, 0, 0),
        };
    }

    /// <summary>The marked lines: the boxes of <c>/QuadPoints</c>, or the whole comment without them.</summary>
    private static List<PdfRectangle> Quads(PdfDocument document, PdfDictionary annotation, PdfRectangle rect) =>
        (Points(document, annotation, "QuadPoints") is { Count: >= 4 } points
            ? points.Chunk(4).Where(q => q.Length == 4).Select(q => Around(q, 0))
            : [rect]).Where(q => q.Width > 0 && q.Height > 0).ToList();

    private static List<(double X, double Y)> Points(PdfDocument document, PdfDictionary annotation, string key) =>
        annotation.GetOptional(key) is { } value && document.Resolve(value) is PdfArray array ? Points(document, array) : [];

    private static List<(double X, double Y)> Points(PdfDocument document, PdfArray array) =>
        Enumerable.Range(0, array.Count / 2).Select(i => (array.NumberAt(2 * i, document), array.NumberAt(2 * i + 1, document))).ToList();

    private static List<List<(double X, double Y)>> Strokes(PdfDocument document, PdfDictionary annotation) =>
        annotation.GetOptional("InkList") is { } value && document.Resolve(value) is PdfArray list
            ? list.Select(document.Resolve).OfType<PdfArray>().Select(s => Points(document, s)).Where(s => s.Count > 0).ToList()
            : [];

    private static PdfRectangle Around(IEnumerable<(double X, double Y)> points, double pad)
    {
        var all = points.ToList();
        return new PdfRectangle(all.Min(p => p.X) - pad, all.Min(p => p.Y) - pad, all.Max(p => p.X) + pad, all.Max(p => p.Y) + pad);
    }
}
