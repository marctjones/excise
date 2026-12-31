using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;

namespace Excise.Rendering.Images;

/// <summary>The colour space a picture's samples are in.</summary>
/// <param name="document">The document the picture is in.</param>
/// <param name="resolveNamed">
/// A name in the page's resources, or null for one they don't hold. The resources in force change as forms
/// are entered, so the renderer answers this.
/// </param>
internal sealed class ImageColorSpaces(PdfDocument document, Func<string, PdfColorSpace?> resolveNamed)
{
    internal PdfColorSpace Resolve(PdfObject colorSpaceObject)
    {
        if (document.Resolve(colorSpaceObject) is PdfName name)
            return resolveNamed(name.Value) ?? PdfColorSpace.Parse(name, document);

        return PdfColorSpace.Parse(colorSpaceObject, document);
    }

    internal PdfColorSpace ResolveForSamples(
        PdfStream stream,
        string fallbackColorSpace)
    {
        var colorSpaceObject = stream.GetOptional("ColorSpace");
        return colorSpaceObject != null
            ? Resolve(colorSpaceObject)
            : PdfColorSpace.FromName(fallbackColorSpace, document);
    }

    internal PdfColorSpace? TryResolveColorants(PdfStream stream)
    {
        var colorSpaceObject = stream.GetOptional("ColorSpace");
        if (colorSpaceObject == null)
            return null;

        try
        {
            var colorSpace = Resolve(colorSpaceObject);
            return DctImageDecoder.NeedsColorantSampleDecode(colorSpace) ? colorSpace : null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    internal string ResolveFamilyName(PdfStream stream)
    {
        var colorSpaceObject = stream.GetOptional("ColorSpace") ?? stream.GetOptional("CS");
        if (colorSpaceObject == null)
            return "DeviceRGB";

        try
        {
            var colorSpace = Resolve(colorSpaceObject);
            return colorSpace.Type switch
            {
                PdfColorSpaceType.DeviceGray or PdfColorSpaceType.CalGray => "DeviceGray",
                PdfColorSpaceType.DeviceCMYK => "DeviceCMYK",
                PdfColorSpaceType.DeviceRGB or PdfColorSpaceType.CalRGB or PdfColorSpaceType.Lab => "DeviceRGB",
                PdfColorSpaceType.ICCBased when colorSpace.Components == 4 => "DeviceCMYK",
                PdfColorSpaceType.ICCBased when colorSpace.Components == 1 => "DeviceGray",
                PdfColorSpaceType.ICCBased => "DeviceRGB",
                _ => document.Resolve(colorSpaceObject) is PdfName name ? name.Value : "DeviceRGB"
            };
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return document.Resolve(colorSpaceObject) is PdfName name ? name.Value : "DeviceRGB";
        }
    }

    /// <summary>
    /// #2268: the <c>/Matte</c> colour of an image's soft mask, as RGB, or null when
    /// there is none to apply. ISO 32000-2 §11.6.5.3: with <c>/Matte</c> the image
    /// samples were preblended with that colour, <c>c' = m + α(c − m)</c>, the colour
    /// is in the parent image's colour space, and the mask and image have the same
    /// dimensions. A mask whose grid differs from the image's, or a Matte with the
    /// wrong number of components, is ignored, as mutool does.
    /// </summary>
    internal (byte R, byte G, byte B)? ResolveMatte(
        PdfStream imageStream,
        PdfStream maskStream)
    {
        if (maskStream.GetOptional("Matte") is not { } matteObject ||
            document.Resolve(matteObject) is not PdfArray matte ||
            maskStream.ResolveInt(document, "Width", 0) != imageStream.ResolveInt(document, "Width", -1) ||
            maskStream.ResolveInt(document, "Height", 0) != imageStream.ResolveInt(document, "Height", -1))
        {
            return null;
        }

        try
        {
            var colorSpaceObject = imageStream.GetOptional("ColorSpace") ?? imageStream.GetOptional("CS");
            var colorSpace = colorSpaceObject != null ? Resolve(colorSpaceObject) : PdfColorSpace.DeviceRGB;
            if (matte.Count != colorSpace.Components || colorSpace.Type == PdfColorSpaceType.Indexed)
                return null;

            var values = new double[matte.Count];
            for (var i = 0; i < values.Length; i++)
            {
                if (document.Resolve(matte[i]) is not { } item || !TryGetNumber(item, out var value))
                    return null;
                values[i] = value;
            }

            var (r, g, b) = colorSpace.ToRgb(values);
            return (UnitToByte(r), UnitToByte(g), UnitToByte(b));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }

        static byte UnitToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);

        static bool TryGetNumber(PdfObject item, out double value)
        {
            switch (item)
            {
                case PdfInteger integer:
                    value = integer.Value;
                    return true;
                case PdfReal real:
                    value = real.Value;
                    return true;
                default:
                    value = 0;
                    return false;
            }
        }
    }
}
