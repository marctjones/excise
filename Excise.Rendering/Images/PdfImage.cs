using Excise.Objects.Primitives;
using SkiaSharp;

namespace Excise.Rendering.Images;

/// <summary>A picture on the page: its stream, and what the stream's dictionary says about its samples.</summary>
/// <param name="ColorSpace">The device family its colour space belongs to, such as DeviceRGB.</param>
internal sealed record PdfImage(PdfStream Stream, int Width, int Height, int BitsPerComponent, string ColorSpace);

/// <summary>What decoding a picture has to know about its draw.</summary>
/// <param name="DeviceWidth">The device pixels it covers, never more than its samples.</param>
/// <param name="DeviceHeight">See <paramref name="DeviceWidth"/>.</param>
/// <param name="Window">The part of that size the draw can show, or null for all of it.</param>
/// <param name="FillColor">The colour a stencil is painted in.</param>
/// <param name="FillAlpha">See <paramref name="FillColor"/>.</param>
internal readonly record struct ImageDecodeTarget(
    int DeviceWidth, int DeviceHeight, SKRectI? Window, SKColor FillColor, float FillAlpha);

/// <summary>What the graphics state says about the draw of a picture.</summary>
/// <param name="Ctm">The transform its content stream set.</param>
/// <param name="FillColor">The colour a stencil is painted in.</param>
/// <param name="FillAlpha">See <paramref name="FillColor"/>.</param>
/// <param name="InType3Glyph">It is part of a Type 3 font's glyph.</param>
/// <param name="GoesStraightToPage">
/// It lands on the page bitmap as decoded: no soft mask, no DeviceCMYK backdrop, no clip made from it.
/// </param>
/// <param name="NeedsEverySample">
/// A transfer function changes the colours next. It may treat them as numbers of a palette, so none may be averaged.
/// </param>
internal readonly record struct ImagePaintState(
    SKMatrix Ctm, SKColor FillColor, float FillAlpha, bool InType3Glyph, bool GoesStraightToPage, bool NeedsEverySample);

/// <summary>The colorants a DeviceCMYK page keeps beside its pixels, which a picture has to change too.</summary>
internal interface IDeviceCmykImageTarget
{
    /// <summary>What is drawn now changes them directly. It can change while one picture is drawn.</summary>
    bool WritesDirectly { get; }

    /// <summary>Paints the picture into them, with the canvas's matrix and clip. Nothing when they aren't kept.</summary>
    void CompositeImage(SKBitmap image, int imageWidth, int imageHeight, SKPaint imagePaint);
}
