using Excise.Objects;
using BitMiracle.LibJpeg.Classic;
using SkiaSharp;

namespace Excise.Rendering.Images.Decoding;

/// <summary>
/// The one way to a JPEG as a picture, for pages and for the picture files, stamps, TIFFs and DjVu files that
/// hold one. Excise.LibJpeg decodes it, with the same samples as libjpeg-turbo; SkiaSharp never gets a JPEG.
/// <para>What the PDF says about colours is not known here. <see cref="DctImageDecoder"/> decodes the JPEGs
/// whose dictionary changes what their samples mean.</para>
/// </summary>
internal static class JpegPictureDecoder
{
    /// <summary>What a JPEG's header says about it.</summary>
    /// <param name="CoefficientBytes">
    /// The memory a JPEG with several scans takes besides its pixels, whatever size it is decoded at; 0 for one scan.
    /// </param>
    internal readonly record struct Header(int Width, int Height, int Components, long CoefficientBytes)
    {
        public bool HasSeveralScans => CoefficientBytes > 0;

        /// <summary>The size at 1/<paramref name="denominator"/>, as libjpeg rounds it.</summary>
        public SKSizeI At(int denominator) => new(
            (Width + denominator - 1) / denominator, (Height + denominator - 1) / denominator);
    }

    /// <summary>The marker every JPEG picture starts with.</summary>
    internal static bool IsJpeg(ReadOnlySpan<byte> bytes) => bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);

    /// <summary>Null when the bytes are not a JPEG, or its header cannot be read.</summary>
    internal static Header? ReadHeader(byte[] bytes)
    {
        if (!IsJpeg(bytes))
            return null;
        return Try(bytes, static decompressor => (Header?)new Header(
            decompressor.Image_width,
            decompressor.Image_height,
            decompressor.Num_components,
            decompressor.jpeg_has_multiple_scans() ? DctImageDecoder.CoefficientBufferBytes(decompressor) : 0));
    }

    /// <summary>
    /// The picture at 1/<paramref name="denominator"/> of its size (1, 2, 4 or 8): grey for a JPEG of one
    /// component, and otherwise colour. The caller has checked the size. Null when it cannot be decoded.
    /// </summary>
    internal static SKBitmap? Decode(byte[] bytes, int denominator, CancellationToken cancellationToken)
        => Try(bytes, decompressor => ReadBitmap(decompressor, denominator, cancellationToken));

    /// <summary>The samples of a JPEG of one component, a byte each. Null for another JPEG.</summary>
    internal static (byte[] Samples, int Width, int Height)? DecodeGray(
        byte[] bytes, int denominator, CancellationToken cancellationToken)
        => Try(bytes, decompressor =>
        {
            if (decompressor.Num_components != 1)
                return null;
            Start(decompressor, denominator, J_COLOR_SPACE.JCS_GRAYSCALE, cancellationToken);
            int width = decompressor.Output_width, height = decompressor.Output_height;
            var samples = new byte[checked(width * height)];
            ReadRows(decompressor, cancellationToken, (y, row) => row.CopyTo(samples.AsSpan(y * width)));
            return ((byte[], int, int)?)(samples, width, height);
        });

    /// <summary>
    /// The picture as RGB, three bytes a pixel, for a file that is not a page's. Null when it cannot be decoded,
    /// has more than <paramref name="maxPixels"/>, or would take far more memory or time than its data can be worth.
    /// </summary>
    internal static (byte[] Rgb, int Width, int Height)? DecodeRgb(byte[] bytes, long maxPixels)
    {
        if (ReadHeader(bytes) is not { } header || (long)header.Width * header.Height > maxPixels)
            return null;
        try
        {
            DctImageDecoder.ThrowIfMultiScanCoefficientsExceed(
                "JPEG", bytes, header, 3, StreamDecodeLimits.MaxDecompressedBytes);
            return Try(bytes, decompressor =>
            {
                var isCmyk = decompressor.Num_components == 4;
                Start(decompressor, 1, isCmyk ? J_COLOR_SPACE.JCS_CMYK : J_COLOR_SPACE.JCS_RGB, CancellationToken.None);
                int width = decompressor.Output_width, height = decompressor.Output_height;
                var rgb = new byte[checked(width * height * 3)];
                ReadRows(decompressor, CancellationToken.None, (y, row) =>
                {
                    var to = rgb.AsSpan(y * width * 3, width * 3);
                    if (isCmyk)
                        CmykToRgb(row, to);
                    else
                        row.CopyTo(to);
                });
                return ((byte[], int, int)?)(rgb, width, height);
            });
        }
        catch (Exception ex) when (StreamDecodeLimits.IsResourceGuard(ex))
        {
            return null;
        }
    }

    private static T? Try<T>(byte[] bytes, Func<jpeg_decompress_struct, T?> read)
    {
        var decompressor = new jpeg_decompress_struct();
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            decompressor.jpeg_stdio_src(input);
            decompressor.jpeg_read_header(true);
            return read(decompressor);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex) && !StreamDecodeLimits.IsResourceGuard(ex))
        {
            return default;
        }
        finally
        {
            decompressor.jpeg_destroy();
        }
    }

    private static void Start(
        jpeg_decompress_struct decompressor, int denominator, J_COLOR_SPACE output, CancellationToken cancellationToken)
    {
        decompressor.Out_color_space = output;
        decompressor.Scale_num = 1;
        decompressor.Scale_denom = denominator;
        decompressor.Triangle_upsampling = true;
        LibJpegGuard.Prepare(decompressor, cancellationToken);
        decompressor.jpeg_start_decompress();
    }

    private delegate void RowReader(int y, ReadOnlySpan<byte> row);

    private static void ReadRows(
        jpeg_decompress_struct decompressor, CancellationToken cancellationToken, RowReader read)
    {
        var row = new byte[decompressor.Output_width * decompressor.Output_components];
        byte[][] rows = [row];
        for (var y = 0; y < decompressor.Output_height; y++)
        {
            if ((y & 63) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            decompressor.jpeg_read_scanlines(rows, 1);
            read(y, row);
        }
    }

    private static SKBitmap ReadBitmap(
        jpeg_decompress_struct decompressor, int denominator, CancellationToken cancellationToken)
    {
        var isBgra = SKImageInfo.PlatformColorType == SKColorType.Bgra8888;
        var (output, color) = decompressor.Num_components switch
        {
            1 => (J_COLOR_SPACE.JCS_GRAYSCALE, SKColorType.Gray8),
            4 => (J_COLOR_SPACE.JCS_CMYK, SKImageInfo.PlatformColorType),
            _ => (isBgra ? J_COLOR_SPACE.JCS_EXT_BGRA : J_COLOR_SPACE.JCS_EXT_RGBA, SKImageInfo.PlatformColorType),
        };
        Start(decompressor, denominator, output, cancellationToken);

        var bitmap = new SKBitmap(new SKImageInfo(
            decompressor.Output_width, decompressor.Output_height, color, SKAlphaType.Opaque));
        try
        {
            if (bitmap.GetPixels() == IntPtr.Zero)
                throw new InvalidOperationException("There is no memory for the picture.");
            ReadRows(decompressor, cancellationToken, (y, row) =>
            {
                var to = bitmap.GetPixelSpan(0, y)[..row.Length];
                if (output == J_COLOR_SPACE.JCS_CMYK)
                    CmykToPixels(row, to, isBgra);
                else
                    row.CopyTo(to);
            });
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A CMYK JPEG holds its inks inverted, as Adobe's programs write them, so each colour is its ink times black.
    /// Without the PDF's colour space nothing better is known.
    /// </summary>
    private static void CmykToRgb(ReadOnlySpan<byte> cmyk, Span<byte> rgb)
    {
        for (int from = 0, to = 0; from + 3 < cmyk.Length; from += 4, to += 3)
        {
            var black = cmyk[from + 3];
            rgb[to] = Times(cmyk[from], black);
            rgb[to + 1] = Times(cmyk[from + 1], black);
            rgb[to + 2] = Times(cmyk[from + 2], black);
        }
    }

    private static void CmykToPixels(ReadOnlySpan<byte> cmyk, Span<byte> pixels, bool isBgra)
    {
        int red = isBgra ? 2 : 0, blue = 2 - red;
        for (var i = 0; i + 3 < cmyk.Length; i += 4)
        {
            var black = cmyk[i + 3];
            pixels[i + red] = Times(cmyk[i], black);
            pixels[i + 1] = Times(cmyk[i + 1], black);
            pixels[i + blue] = Times(cmyk[i + 2], black);
            pixels[i + 3] = 255;
        }
    }

    /// <summary>a * b / 255, rounded.</summary>
    private static byte Times(int a, int b)
    {
        var product = (a * b) + 128;
        return (byte)((product + (product >> 8)) >> 8);
    }
}
