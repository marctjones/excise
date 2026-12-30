// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Objects.Primitives;

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>
/// A decoded JPEG XR picture. JPEG XR, once called HD Photo or Windows Media Photo, is one of the four
/// kinds of picture an XPS document may hold.
/// </summary>
internal sealed class JpegXrPicture
{
    private readonly JpegXrHeader _header;
    private readonly JpegXrChannel[] _colors;
    private readonly JpegXrChannel? _alpha;
    private readonly bool _isPremultiplied;
    private readonly int _turn;

    private JpegXrPicture(JpegXrFile file, JpegXrHeader header, JpegXrChannel[] colors, JpegXrChannel? alpha)
    {
        (_header, _colors, _alpha) = (header, colors, alpha);
        (_isPremultiplied, _turn, Dpi) = (file.IsPremultiplied, file.Turn, file.Dpi);
    }

    public (double X, double Y)? Dpi { get; }
    public int Width => IsOnItsSide ? _header.Height : _header.Width;
    public int Height => IsOnItsSide ? _header.Width : _header.Height;

    /// <summary>The samples as the file means them, before they are turned or made into bytes.</summary>
    internal (JpegXrHeader Header, JpegXrChannel[] Colors, JpegXrChannel? Alpha) Samples => (_header, _colors, _alpha);

    private bool IsOnItsSide => _turn >= 4;

    /// <exception cref="InvalidDataException">The picture is damaged, too large or of a kind that XPS does not use.</exception>
    public static JpegXrPicture Read(byte[] bytes, CancellationToken cancellation = default)
    {
        var file = JpegXrFile.Read(bytes);
        var (header, channels) = JpegXrDecoder.Decode(file.Data, file.Image, cancellation);
        var colors = channels[..header.Plane.Channels];
        var alpha = channels.Length > colors.Length ? channels[^1] : null;
        if (alpha != null)
        {
            JpegXrSamples.FinishAlpha(alpha.Samples, header.Plane, header.Depth);
        }
        else if (file.Alpha is { } start)
        {
            var (alphaHeader, alphaChannels) = JpegXrDecoder.Decode(file.Data, start, cancellation);
            if (alphaHeader.Width != header.Width || alphaHeader.Height != header.Height || alphaHeader.Depth != header.Depth
                || alphaHeader.Margin != header.Margin || alphaHeader.Plane.Channels != 1)
                throw new InvalidDataException("The opacity of the JPEG XR picture does not fit it.");
            alpha = alphaChannels[0];
            JpegXrSamples.Finish([alpha.Samples], alphaHeader, JpegXrColor.Gray);
        }
        JpegXrSamples.Finish([.. colors.Select(channel => channel.Samples)], header, ColorOf(header));
        return new JpegXrPicture(file, header, colors, alpha);
    }

    /// <summary>
    /// The colours that come out. XPS names pictures by the format they come out in, and none of its formats
    /// is one of the kinds left out here.
    /// </summary>
    private static JpegXrColor ColorOf(JpegXrHeader header)
    {
        if (header.Plane.Color == JpegXrColor.Gray || header.Color == JpegXrColor.Gray)
            return JpegXrColor.Gray;
        var isYuv = header.Plane.Color is JpegXrColor.Yuv420 or JpegXrColor.Yuv422 or JpegXrColor.Yuv444;
        return (header.Color, header.Plane.Color) switch
        {
            (JpegXrColor.Rgb or JpegXrColor.Rgbe, _) when isYuv => header.Color,
            (JpegXrColor.Cmyk, JpegXrColor.Cmyk) => JpegXrColor.Cmyk,
            (_, JpegXrColor.Channels) => JpegXrColor.Channels,
            _ => throw new InvalidDataException("The JPEG XR picture has colours that XPS does not use."),
        };
    }

    /// <summary>The picture as a PDF image, eight bits for each colour, with the opacity as its soft mask.</summary>
    public PdfImage ToImage(PdfDocument document)
    {
        var color = ColorOf(_header);
        // Pictures of three or four plain channels name a colour profile, which this library sets aside.
        var (colorSpace, count) = color switch
        {
            JpegXrColor.Gray => ("DeviceGray", 1),
            JpegXrColor.Rgb or JpegXrColor.Rgbe => ("DeviceRGB", 3),
            JpegXrColor.Cmyk => ("DeviceCMYK", 4),
            _ => _colors.Length switch
            {
                1 => ("DeviceGray", 1),
                3 => ("DeviceRGB", 3),
                4 => ("DeviceCMYK", 4),
                _ => throw new InvalidDataException("The JPEG XR picture has more colours than Excise can tell apart."),
            },
        };

        var bytes = JpegXrSamples.ToBytes(_header, _colors[..count], _alpha != null && _isPremultiplied ? _alpha : null);
        var image = PdfImageXObject.NewImage(PdfStream.CreateCompressed(Arrange(bytes, count)), Width, Height, colorSpace);
        if (_alpha != null)
        {
            var opacity = JpegXrSamples.ToOpacity(_header, _alpha);
            if (opacity.AsSpan().ContainsAnyExcept(byte.MaxValue))
                image["SMask"] = document.AddIndirectObject(
                    PdfImageXObject.NewImage(PdfStream.CreateCompressed(Arrange(opacity, 1)), Width, Height, "DeviceGray"));
        }
        return PdfImage.FromStream(image, Width, Height);
    }

    /// <summary>Turns and mirrors the picture as the file asks.</summary>
    private byte[] Arrange(byte[] pixels, int size)
    {
        if (_turn == 0)
            return pixels;
        var mirrorsX = _turn is 2 or 3 or 5 or 7;
        var mirrorsY = _turn is 1 or 3 or 4 or 5;
        var result = new byte[pixels.Length];
        for (var y = 0; y < _header.Height; y++)
        {
            var toY = mirrorsY ? _header.Height - 1 - y : y;
            for (var x = 0; x < _header.Width; x++)
            {
                var toX = mirrorsX ? _header.Width - 1 - x : x;
                var target = IsOnItsSide ? toX * Width + toY : toY * Width + toX;
                for (var i = 0; i < size; i++)
                    result[target * size + i] = pixels[(y * _header.Width + x) * size + i];
            }
        }
        return result;
    }
}
