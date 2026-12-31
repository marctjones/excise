using Excise.Objects.ColorSpaces;
using Excise.Rendering.Images.Decoding;
using SkiaSharp;

namespace Excise.Rendering.Transparency;

/// <summary>DeviceCMYK to RGB and back, as the page's DeviceCMYK space shows it.</summary>
internal sealed class CmykConverter(PdfColorSpace previewSpace)
{
    private readonly PdfColorSpace _previewSpace = previewSpace;
    private ImageColorConverter? _converter;
    private DeviceCmykInverse? _inverse;
    private bool _converterResolved;
    private long _lastC, _lastM, _lastY, _lastK;
    private (double R, double G, double B) _lastRgb;
    private bool _lastValid;

    /// <summary>
    /// The same conversion for another thread. One converter remembers the last color it was asked
    /// for, so it must not be shared between threads.
    /// </summary>
    internal CmykConverter ForAnotherThread() => new(_previewSpace);

    internal SKColor ToColor(DeviceCmykColor color, byte alpha = 255)
    {
        var (r, g, b) = ToRgb(color);
        return new SKColor(
            (byte)Math.Clamp(r * 255, 0, 255),
            (byte)Math.Clamp(g * 255, 0, 255),
            (byte)Math.Clamp(b * 255, 0, 255),
            alpha);
    }

    /// <summary>
    /// #1425: routes through the same cached interpolation lattice the
    /// image-decode path already uses (Excise.Rendering/ImageColorConverter,
    /// #1350/#949) instead of calling PreviewColorSpace.ToRgb -- and, for an
    /// ICC-backed (OutputIntent) preview space, PdfIccProfile.ToRgb -- fresh
    /// per pixel. Called from every DeviceCMYK transparency-group composite
    /// and blend-mode paint pixel (see <see cref="PagePixels"/>). #949 only audited the image paths;
    /// this closes the gap it left on the vector side. Falls back to the
    /// original per-call path when no lattice is available (PreviewColorSpace
    /// is never Lab-PCS or an unusual component count in practice -- DeviceCMYK
    /// is always 4 components -- but the fallback keeps this correct either way).
    /// </summary>
    internal (double R, double G, double B) ToRgb(DeviceCmykColor color)
    {
        // The preview space never changes for a context, so resolve its converter once
        // instead of a ConditionalWeakTable lookup for every pixel of every group sync.
        if (!_converterResolved)
        {
            _converter = ImageColorConverter.For(_previewSpace);
            _converterResolved = true;
        }

        var converter = _converter;
        if (converter != null)
        {
            // A group sync converts the retained backdrop pixel by pixel, and most
            // neighbours are the same ink (paper, a flat fill). Reuse the last result
            // when all four components are bit-identical, so the answer is exactly what
            // the lattice would return, never an approximation of it.
            var cBits = BitConverter.DoubleToInt64Bits(color.C);
            var mBits = BitConverter.DoubleToInt64Bits(color.M);
            var yBits = BitConverter.DoubleToInt64Bits(color.Y);
            var kBits = BitConverter.DoubleToInt64Bits(color.K);
            if (_lastValid &&
                cBits == _lastC && mBits == _lastM && yBits == _lastY && kBits == _lastK)
            {
                return _lastRgb;
            }

            Span<double> values = stackalloc double[4] { color.C, color.M, color.Y, color.K };
            var (r, g, b) = converter.ToRgb(values);
            _lastRgb = (r / 255.0, g / 255.0, b / 255.0);
            _lastC = cBits;
            _lastM = mBits;
            _lastY = yBits;
            _lastK = kBits;
            _lastValid = true;
            return _lastRgb;
        }

        return _previewSpace.ToRgb(new[] { color.C, color.M, color.Y, color.K });
    }

    /// <summary>
    /// RGB to DeviceCMYK as the inverse of this converter's own
    /// DeviceCMYK preview conversion (<see cref="ToRgb"/>), so RGB paint folded
    /// into a CMYK backdrop reads back as the colour it was painted (#2219). See
    /// <see cref="DeviceCmykInverse"/>.
    /// </summary>
    internal DeviceCmykColor FromRgb(double r, double g, double b)
    {
        if (_inverse == null)
        {
            var converter = ImageColorConverter.For(_previewSpace);
            var previewSpace = _previewSpace;
            _inverse = converter != null
                ? DeviceCmykInverse.For(converter, (c, m, y, k) =>
                {
                    Span<double> values = stackalloc double[4] { c, m, y, k };
                    var (r8, g8, b8) = converter.ToRgb(values);
                    return (r8 / 255.0, g8 / 255.0, b8 / 255.0);
                })
                : DeviceCmykInverse.For(previewSpace, (c, m, y, k) =>
                {
                    var (fr, fg, fb) = previewSpace.ToRgb(new[] { c, m, y, k });
                    return (fr, fg, fb);
                });
        }

        return _inverse.ToDeviceCmyk(r, g, b);
    }
}
