using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;
using Excise.Rendering.Resources;
using SkiaSharp;
using static Excise.Rendering.Images.ImageDictionary;
using static Excise.Rendering.Images.ImageSizes;
using static Excise.Rendering.Images.SoftMaskSamples;

namespace Excise.Rendering.Images;

/// <summary>Decodes the image soft masks (<c>/SMask</c>) of one render, each once a size.</summary>
internal sealed class SoftMaskDecoder(
    PdfDocument document, RenderOptions options, RenderResourceScope resourceScope, CancellationToken cancellationToken)
{
    internal SoftMaskAlpha? GetSoftMaskData(
        PdfObject maskObj,
        PdfStream maskStream,
        int maskWidth,
        int maskHeight,
        int targetWidth,
        int targetHeight)
    {
        if (resourceScope.TryGetSoftMask(
                maskObj,
                maskStream,
                targetWidth,
                targetHeight,
                out var maskData))
        {
            return maskData;
        }

        resourceScope.NoteImageSampleRead(maskStream);
        try
        {
            maskData = DecodeSoftMaskData(maskStream, maskWidth, maskHeight, targetWidth, targetHeight);
        }
        catch (PdfParseException ex) when (ex.IsResourceGuard)
        {
            // #2104: treated like any other undecodable mask, but reported.
            options.Diagnostics?.Add($"recovered malformation: {ex.Message} — soft mask not applied (#2104)");
            maskData = null;
        }

        resourceScope.CacheSoftMask(maskObj, maskStream, targetWidth, targetHeight, maskData);
        resourceScope.ReleaseImageSamplesEarly(maskStream);
        return maskData;
    }

    private SoftMaskAlpha? DecodeSoftMaskData(
        PdfStream maskStream,
        int width,
        int height,
        int targetWidth,
        int targetHeight)
    {
        (targetWidth, targetHeight) = ClampBudgetedImageTargetSize(width, height, targetWidth, targetHeight);

        var filters = maskStream.Filters;
        if (IsTerminalDctFilter(filters))
        {
            using var maskBitmap = EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(
                GetTerminalDctData(maskStream, filters),
                GetDecodeSize(width, height, targetWidth, targetHeight),
                cancellationToken));
            if (maskBitmap != null)
                return new SoftMaskAlpha(
                    ExtractSoftMaskAlpha(maskBitmap, targetWidth, targetHeight, document, maskStream),
                    targetWidth,
                    targetHeight);

            return null;
        }

        if (filters.Contains("JPXDecode"))
        {
            // #2287: a JPX soft mask takes the JPX image path (codec, resolution
            // reduction, size guard, sample step) as DeviceGray, the only space a
            // soft mask has (ISO 32000-2 §11.6.5.2); its /Decode is applied below
            // with every other soft mask's.
            using var maskBitmap = JpxImageDecoder.Decode(new JpxImageDecodeRequest(
                GetTerminalJpxData(maskStream),
                width,
                height,
                targetWidth,
                targetHeight,
                PdfColorSpace.DeviceGray,
                HasExternalSoftMask: false,
                MaxExpandedSoftMaskPixels,
                cancellationToken));
            if (maskBitmap != null)
                return new SoftMaskAlpha(ExtractSoftMaskAlpha(maskBitmap, targetWidth, targetHeight, document, maskStream), targetWidth, targetHeight);

            return null;
        }

        var bitsPerComponent = maskStream.ResolveInt(document, "BitsPerComponent", 8);
        if (bitsPerComponent == 8)
        {
            var data = maskStream.DecodedDataOrEmpty;
            if (data.LongLength < (long)width * height)
                return null;

            var alpha = targetWidth < width || targetHeight < height
                ? AverageEightBitSoftMask(
                    data, width, height, targetWidth, targetHeight,
                    CreateSoftMaskDecodeTable(document, maskStream, bitsPerComponent), cancellationToken)
                : CreateSoftMaskAlpha<byte>(data, width, height, targetWidth, targetHeight, document, maskStream);
            return new SoftMaskAlpha(alpha, targetWidth, targetHeight);
        }

        if (bitsPerComponent == 1)
        {
            var data = maskStream.DecodedDataOrEmpty;
            if (data.Length == 0)
                return null;

            var decodeTable = CreateSoftMaskDecodeTable(document, maskStream, bitsPerComponent);
            if (targetWidth < width || targetHeight < height)
            {
                return new SoftMaskAlpha(
                    AverageOneBitSoftMask(data, width, height, targetWidth, targetHeight, decodeTable, cancellationToken),
                    targetWidth,
                    targetHeight);
            }

            var columns = CreateTargetToSourceMap(targetWidth, width);
            var alpha = new byte[targetWidth * targetHeight];
            var dst = 0;
            for (int y = 0; y < targetHeight; y++)
            {
                var sourceY = MapTargetToSource(y, targetHeight, height);
                for (int x = 0; x < targetWidth; x++)
                {
                    alpha[dst++] = decodeTable[StencilMask.ReadOneBitImageSample(data, width, columns[x], sourceY)];
                }
            }
            return new SoftMaskAlpha(alpha, targetWidth, targetHeight);
        }

        return null;
    }
}
