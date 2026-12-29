using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Everything in an annotation that says where it is: <c>/Rect</c> and, for the kinds that have them, the
/// ends of a line, the corners of a shape and the points of a drawing (ISO 32000-2 §12.5.6). They move
/// together, or a reader that draws the shape itself, or lets it be edited, puts it back where it was.
/// The appearance needs no change: a reader fits it to <c>/Rect</c> (§12.5.5).
/// </summary>
/// <remarks>Plain numbers, so it holds no document and can undo a move after a save reopened the file.</remarks>
internal sealed class AnnotationGeometry
{
    /// <summary>Entries that are x and y in turn, or arrays of such arrays.</summary>
    private static readonly string[] PointEntries = ["L", "CL", "Vertices", "InkList", "Path"];

    private readonly IReadOnlyDictionary<string, double[][]> _points;
    /// <summary>The entries of <see cref="_points"/> that are arrays of arrays.</summary>
    private readonly IReadOnlySet<string> _nested;

    private AnnotationGeometry(
        PdfRectangle rect, PdfRectangle? card, IReadOnlyDictionary<string, double[][]> points, IReadOnlySet<string> nested)
    {
        Rect = rect;
        Card = card;
        _points = points;
        _nested = nested;
    }

    internal PdfRectangle Rect { get; }

    /// <summary>Where a note's card is: the <c>/Rect</c> of its <c>/Popup</c>. Null without one.</summary>
    internal PdfRectangle? Card { get; }

    /// <summary>
    /// <paramref name="rect"/> moved onto <paramref name="page"/>'s /MediaBox, for a note placed near an
    /// edge or dragged past one (#1794). It is never resized: one larger than the page sticks out at the
    /// right and the top.
    /// </summary>
    internal static PdfRectangle KeepOnPage(PdfRectangle rect, PdfPage page)
    {
        var box = page.MediaBox.Normalize();
        var width = rect.Right - rect.Left;
        var height = rect.Top - rect.Bottom;

        var left = Math.Clamp(rect.Left, box.Left, Math.Max(box.Left, box.Right - width));
        var bottom = Math.Clamp(rect.Bottom, box.Bottom, Math.Max(box.Bottom, box.Top - height));

        return new PdfRectangle(left, bottom, left + width, bottom + height);
    }

    /// <summary>Read from the annotation as it is now, not as it was when parsed.</summary>
    internal static AnnotationGeometry Read(PdfDocument document, PdfAnnotation annotation)
    {
        var dictionary = annotation.RawDictionary;
        var points = new Dictionary<string, double[][]>();
        var nested = new HashSet<string>();
        foreach (var key in PointEntries)
        {
            if (dictionary.GetOptional(key) is not { } value || document.Resolve(value) is not PdfArray array)
                continue;
            var parts = array.Select(document.Resolve).ToList();
            if (parts.Count > 0 && parts.All(p => p is PdfArray))
            {
                nested.Add(key);
                points[key] = parts.Select(p => Numbers(document, (PdfArray)p)).ToArray();
            }
            else
            {
                points[key] = [Numbers(document, array)];
            }
        }

        var rect = dictionary.GetOptional("Rect") is { } r && document.Resolve(r) is PdfArray { Count: 4 } sides
                   && Numbers(document, sides) is { Length: 4 } n
            ? new PdfRectangle(n[0], n[1], n[2], n[3]).Normalize()
            : annotation.Rect.Normalize();
        var card = annotation.Subtype == PdfAnnotationSubtype.Text ? annotation.PopupRect?.Normalize() : null;
        return new AnnotationGeometry(rect, card, points, nested);
    }

    private static double[] Numbers(PdfDocument document, PdfArray array) =>
        array.Select(document.Resolve).Select(v => v switch
        {
            PdfInteger i => i.Value,
            PdfReal r => r.Value,
            _ => 0.0, // what a reader makes of a value that is not a number
        }).ToArray();

    internal AnnotationGeometry MovedBy(double dx, double dy) => Map((x, y) => (x + dx, y + dy));

    /// <summary>Moved by no more than it takes to lie inside <paramref name="box"/>; the lower left corner wins when it is too large.</summary>
    internal AnnotationGeometry MovedInto(PdfRectangle box)
    {
        var (dx, dy) = Into(Rect, box);
        var moved = dx == 0 && dy == 0 ? this : MovedBy(dx, dy);
        if (moved.Card is not { } card)
            return moved;
        (dx, dy) = Into(card, box);
        return new AnnotationGeometry(
            moved.Rect, new PdfRectangle(card.Left + dx, card.Bottom + dy, card.Right + dx, card.Top + dy), moved._points, moved._nested);
    }

    private static (double X, double Y) Into(PdfRectangle rect, PdfRectangle box) => (
        Math.Clamp(rect.Left, box.Left, Math.Max(box.Left, box.Right - rect.Width)) - rect.Left,
        Math.Clamp(rect.Bottom, box.Bottom, Math.Max(box.Bottom, box.Top - rect.Height)) - rect.Bottom);

    /// <summary>Turned clockwise by a multiple of 90 degrees about the origin.</summary>
    internal AnnotationGeometry Turned(int degrees) => Map((x, y) => Turn(x, y, degrees));

    internal static (double X, double Y) Turn(double x, double y, int degrees) => degrees switch
    {
        90 => (y, -x),
        180 => (-x, -y),
        270 => (-y, x),
        _ => (x, y),
    };

    private AnnotationGeometry Map(Func<double, double, (double X, double Y)> to)
    {
        PdfRectangle Box(PdfRectangle r)
        {
            var (a, b) = (to(r.Left, r.Bottom), to(r.Right, r.Top));
            return new PdfRectangle(a.X, a.Y, b.X, b.Y).Normalize();
        }

        double[] Pairs(double[] values)
        {
            var mapped = (double[])values.Clone();
            for (var i = 0; i + 1 < mapped.Length; i += 2)
                (mapped[i], mapped[i + 1]) = to(mapped[i], mapped[i + 1]);
            return mapped;
        }

        return new AnnotationGeometry(
            Box(Rect), Card is { } card ? Box(card) : null,
            _points.ToDictionary(e => e.Key, e => e.Value.Select(Pairs).ToArray()), _nested);
    }

    /// <summary>Write the place into an annotation. The card is not written: it is another object.</summary>
    internal void ApplyTo(PdfDictionary annotation)
    {
        annotation["Rect"] = PdfArray.FromRectangle(Rect.Left, Rect.Bottom, Rect.Right, Rect.Top);
        foreach (var (key, parts) in _points)
            annotation[key] = _nested.Contains(key)
                ? new PdfArray(parts.Select(p => (PdfObject)Array(p)).ToArray())
                : Array(parts[0]);

        static PdfArray Array(double[] values) => new(values.Select(v => (PdfObject)new PdfReal(v)).ToArray());
    }

    /// <summary>Put a placed annotation here, and date the change (<c>/M</c>).</summary>
    internal void MoveTo(PdfAnnotation annotation)
    {
        ApplyTo(annotation.RawDictionary);
        annotation.RawDictionary.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));
    }
}
