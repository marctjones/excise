using System.Text;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;

namespace Excise.Interchange;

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
    /// Give a comment the look it has on the page without one (<see cref="AnnotationLook"/>), so every reader
    /// shows the same. Nothing is saved for one that lacks what its kind needs, such as the ends of a line, or
    /// whose text the standard fonts can't write: other readers draw that themselves, as Excise does.
    /// </summary>
    internal static void Draw(PdfDocument document, PdfDictionary annotation)
    {
        var subtype = annotation.ResolveName(document, "Subtype");
        // A shape without a color draws nothing on the page. The person asked for this comment, so it is black.
        if (subtype is "Line" or "Square" or "Circle" or "Polygon" or "PolyLine" or "Ink"
            && annotation.GetOptional("C") == null && annotation.GetOptional("IC") == null)
            annotation["C"] = new PdfArray(new PdfInteger(0), new PdfInteger(0), new PdfInteger(0));
        if (PdfAnnotationParser.ParseOne(document, annotation, null) is not { } comment)
            return;

        var look = subtype is "Stamp" or "Caret" ? StampOrCaret(document, comment) : AnnotationLook.Of(document, comment);
        if (look is not { TextLeftOut: null })
            return;
        annotation["Rect"] = PdfArray.FromRectangle(look.Rect.Left, look.Rect.Bottom, look.Rect.Right, look.Rect.Top);
        annotation["AP"] = new PdfDictionary { ["N"] = AnnotationLook.Save(document, look.Form) };
    }

    /// <summary>
    /// The page renderer leaves these two out: a stamp's picture is each reader's own art, and most readers
    /// draw no caret (rows <c>stamp.no-ap</c> and the like of the synthesis policy). An imported one has to show.
    /// </summary>
    private static AnnotationLook? StampOrCaret(PdfDocument document, PdfAnnotation comment)
    {
        var rect = comment.Rect.Normalize();
        if (rect.Width <= 0 || rect.Height <= 0)
            return null;
        var raw = comment.RawDictionary;
        var form = comment.Subtype == PdfAnnotationSubtype.Caret
            ? Caret(rect, comment.Color ?? default)
            : PdfAnnotationAppearances.BuildStampAppearanceStream(document, rect,
                comment.IconName is { Length: > 0 } name && !name.StartsWith('#') ? raw.Get<PdfName>("Name").Text : raw.ResolveString(document, "Subj") ?? "Stamp",
                comment.Color ?? (0.8, 0, 0));
        AnnotationLook.Fade(form, rect, raw.ResolveNumber(document, "CA", 1));
        return new(rect, form);
    }

    internal static PdfRectangle Rect(PdfDocument document, PdfDictionary annotation) =>
        annotation.ResolveArray(document, "Rect") is { Count: 4 } sides
            ? new PdfRectangle(sides.NumberAt(0, document), sides.NumberAt(1, document),
                sides.NumberAt(2, document), sides.NumberAt(3, document)).Normalize()
            : default;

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
}
