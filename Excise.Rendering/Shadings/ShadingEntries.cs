using Excise.Core.Document;
using Excise.Core.Primitives;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>Reads the entries of a shading dictionary, any of which can be an indirect object.</summary>
internal sealed class ShadingEntries(PdfDocument document)
{
    internal PdfArray? Array(PdfDictionary dictionary, string key)
        => dictionary.GetOptional(key) is { } value ? document.Resolve(value) as PdfArray : null;

    internal double[]? Numbers(PdfDictionary dictionary, string key)
    {
        if (Array(dictionary, key) is not { } array)
            return null;

        var values = new double[array.Count];
        for (var i = 0; i < array.Count; i++)
            values[i] = array.NumberAt(i, document);
        return values;
    }

    internal SKMatrix Matrix(PdfDictionary dictionary) => PdfMatrix.Read(Array(dictionary, "Matrix"), document);

    internal (bool Start, bool End) Extend(PdfDictionary shading)
    {
        if (Array(shading, "Extend") is not { } extend)
            return (false, false);

        return (
            extend.Count > 0 && document.Resolve(extend[0]) is PdfBoolean start && start.Value,
            extend.Count > 1 && document.Resolve(extend[1]) is PdfBoolean end && end.Value);
    }

    /// <summary>The /BBox with its corners in order, also when it is empty; null when there is none.</summary>
    internal SKRect? BoundingBox(PdfDictionary shading)
        => Numbers(shading, "BBox") is { Length: >= 4 } bbox
            ? new SKRect(
                (float)Math.Min(bbox[0], bbox[2]),
                (float)Math.Min(bbox[1], bbox[3]),
                (float)Math.Max(bbox[0], bbox[2]),
                (float)Math.Max(bbox[1], bbox[3]))
            : null;
}
