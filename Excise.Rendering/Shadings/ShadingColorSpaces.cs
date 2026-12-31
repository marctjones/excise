using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Resources;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>The colour space a shading's colours are in.</summary>
internal sealed class ShadingColorSpaces(PdfDocument document, ActiveResources resources)
{
    internal PdfColorSpace Resolve(PdfDictionary shading)
    {
        var colorSpaceObj = shading.GetOptional("ColorSpace");
        if (colorSpaceObj == null)
            return PdfColorSpace.DeviceGray;

        try
        {
            if (colorSpaceObj is PdfName name)
                return resources.ColorSpace(name.Value) ?? PdfColorSpace.Parse(colorSpaceObj, document);

            return PdfColorSpace.Parse(colorSpaceObj, document);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return PdfColorSpace.DeviceGray;
        }
    }

    /// <summary>
    /// The resource object the shading's /ColorSpace goes through when it is a NAME, else null. What a name
    /// means depends on the resources in force (a form can have its own /DefaultRGB), so whatever is kept of a
    /// shading is kept for this object too.
    /// </summary>
    /// <returns>
    /// False when the lookup fails. <see cref="Resolve"/> turns that into DeviceGray; nothing is kept then,
    /// which leaves that behaviour as it is.
    /// </returns>
    internal bool TryGetSource(PdfDictionary shading, out PdfObject? source)
    {
        source = null;
        try
        {
            if (shading.ResolveName(document, "ColorSpace") is { } name)
                source = resources.ColorSpaceSource(name, out _);
            return true;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return false;
        }
    }

    internal static SKColor ToColor(double[] comps, PdfColorSpace colorSpace)
    {
        if (comps.Length == 0)
            return SKColors.Black;

        var (r, g, b) = colorSpace.ToRgb(comps);
        return new SKColor(
            (byte)Math.Clamp(r * 255, 0, 255),
            (byte)Math.Clamp(g * 255, 0, 255),
            (byte)Math.Clamp(b * 255, 0, 255));
    }
}
