using System.Runtime.CompilerServices;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Filters.Jpx;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;
using Excise.Rendering.Resources;
using SkiaSharp;
using static Excise.Rendering.Images.ImageDictionary;
using static Excise.Rendering.Images.ImageSizes;

namespace Excise.Rendering.Images;

/// <summary>Decodes the JPEG 2000 pictures of one render, some of them ahead of their draw.</summary>
internal sealed class JpxImages(
    PdfDocument document, RenderOptions options, RenderResourceScope resourceScope, ImageColorSpaces colorSpaces,
    CancellationToken cancellationToken)
{
    internal SKBitmap? Decode(PdfStream imageStream, int sourceWidth, int sourceHeight, SKSizeI target)
    {
        var request = CreateJpxRequest(imageStream, sourceWidth, sourceHeight, target.Width, target.Height);
        resourceScope.WaitForJpxPrefetch(imageStream, cancellationToken);
        return JpxImageDecoder.Decode(request);
    }

    private JpxImageDecodeRequest CreateJpxRequest(
        PdfStream imageStream, int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        var colorSpaceObject = imageStream.GetOptional("ColorSpace");
        var colorSpace = colorSpaceObject != null
            ? colorSpaces.Resolve(colorSpaceObject)
            : PdfColorSpace.DeviceRGB;
        var jpxData = GetTerminalJpxData(imageStream);
        return new JpxImageDecodeRequest(
            jpxData,
            sourceWidth,
            sourceHeight,
            targetWidth,
            targetHeight,
            colorSpace,
            imageStream.GetOptional("SMask") != null,
            MaxExpandedSoftMaskPixels,
            cancellationToken,
            ColorSpaceFromDictionary: colorSpaceObject != null,
            HeaderColour: colorSpaceObject == null ? GetJpxHeaderColour(imageStream, jpxData) : null,
            DecodeArray: GetImageDecodeArray(document, imageStream),
            // Without /ColorSpace the component count is known only once the
            // decoder resolves the space, so it gets the whole key and takes
            // two entries per component.
            ColorKeyMask: TryGetColorKeyMask(
                document, imageStream,
                colorSpaceObject != null
                    ? colorSpace.Components
                    : imageStream.ResolveArray(document, "Mask")?.Count / 2 ?? 0),
            SMaskInData: imageStream.ResolveInt(document, "SMaskInData", 0),
            CacheOwner: options.ReleaseDecodedImageSamples ? null : imageStream,
            CacheLookup: imageStream);
    }

    /// <summary>
    /// #2355: a render that keeps samples (the viewer) starts the codec for every
    /// full-resolution JPX image the page's resources reach, at once, before it
    /// draws anything. The out-of-process codec otherwise ran one image after
    /// another on the render thread (Altona's 13: ~260 ms). Each draw waits for
    /// its own image's run and then finds the output kept (#2348), so the bytes
    /// are the codec's either way.
    /// </summary>
    internal void StartPrefetch(PdfDictionary? pageResources)
    {
        if (options.ReleaseDecodedImageSamples)
            return;

        try
        {
            var images = new List<PdfStream>();
            CollectPrefetchableJpxImages(pageResources, images,
                new HashSet<object>(ReferenceEqualityComparer.Instance), depth: 0);
            foreach (var image in images)
            {
                var width = image.ResolveInt(document, "Width", 0);
                var height = image.ResolveInt(document, "Height", 0);
                resourceScope.StartJpxPrefetch(image, CreateJpxRequest(image, width, height, width, height));
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Prefetch is only a head start; each draw decodes what it needs.
        }
    }

    private const int MaxPrefetchedJpxImages = 64;
    private const int MaxPrefetchFormDepth = 8;

    private void CollectPrefetchableJpxImages(
        PdfDictionary? resources,
        List<PdfStream> images,
        HashSet<object> seen,
        int depth)
    {
        if (resources == null || depth > MaxPrefetchFormDepth || !seen.Add(resources) ||
            resources.GetOptional("XObject") is not { } xobjectsObject ||
            document.Resolve(xobjectsObject) is not PdfDictionary xobjects)
        {
            return;
        }

        foreach (var key in xobjects.Keys)
        {
            if (images.Count >= MaxPrefetchedJpxImages)
                return;
            if (xobjects.GetOptional(key.Value) is not { } entry ||
                document.Resolve(entry) is not PdfStream stream ||
                !seen.Add(stream))
            {
                continue;
            }

            switch (stream.ResolveName(document, "Subtype"))
            {
                case "Image":
                    var filters = stream.Filters;
                    var width = stream.ResolveInt(document, "Width", 0);
                    var height = stream.ResolveInt(document, "Height", 0);
                    if (filters.Count > 0 && filters[^1] == "JPXDecode" &&
                        !stream.ResolveBool(document, "ImageMask") &&
                        width > 0 && height > 0 &&
                        (long)width * height <= JpxImageDecoder.FullResolutionMaxPixels)
                    {
                        images.Add(stream);
                    }

                    break;
                case "Form":
                    if (stream.GetOptional("Resources") is { } formResources)
                    {
                        CollectPrefetchableJpxImages(
                            document.Resolve(formResources) as PdfDictionary,
                            images, seen, depth + 1);
                    }
                    break;
            }
        }
    }

    // #2279: one header reading per image stream, so an ICC profile from a JPX
    // header is parsed once and the conversion tables keyed by its instance are
    // reused, as #1208 does for /ICCBased streams.
    private static readonly ConditionalWeakTable<
        PdfStream, JpxHeaderColourBox> JpxHeaderColours = new();

    private sealed record JpxHeaderColourBox(JpxColourInterpretation? Value);

    private JpxColourInterpretation? GetJpxHeaderColour(PdfStream imageStream, byte[] jpxData)
    {
        var owner = document;
        return JpxHeaderColours.GetValue(
            imageStream,
            _ => new JpxHeaderColourBox(JpxHeaderColourSpace.Resolve(JpxDecoder.ReadJp2Header(jpxData), owner))).Value;
    }
}
