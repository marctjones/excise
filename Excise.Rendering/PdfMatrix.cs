using Excise.Core.Document;
using Excise.Core.Primitives;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>A PDF matrix, [a b c d e f], as Skia's.</summary>
internal static class PdfMatrix
{
    /// <summary>The identity for an array that is missing or too short.</summary>
    internal static SKMatrix Read(PdfArray? array, PdfDocument document)
    {
        if (array == null || array.Count < 6)
            return new SKMatrix(1, 0, 0, 0, 1, 0, 0, 0, 1);

        return new SKMatrix(
            (float)array.NumberAt(0, document, 1),
            (float)array.NumberAt(2, document),
            (float)array.NumberAt(4, document),
            (float)array.NumberAt(1, document),
            (float)array.NumberAt(3, document, 1),
            (float)array.NumberAt(5, document),
            0,
            0,
            1);
    }

    internal static SKMatrix? Invert(SKMatrix matrix)
    {
        var det = matrix.ScaleX * matrix.ScaleY - matrix.SkewX * matrix.SkewY;
        if (Math.Abs(det) < 1e-9)
            return null;

        var invA = matrix.ScaleY / det;
        var invB = -matrix.SkewY / det;
        var invC = -matrix.SkewX / det;
        var invD = matrix.ScaleX / det;
        var invE = -(invA * matrix.TransX + invC * matrix.TransY);
        var invF = -(invB * matrix.TransX + invD * matrix.TransY);
        return new SKMatrix(invA, invC, invE, invB, invD, invF, 0, 0, 1);
    }
}
