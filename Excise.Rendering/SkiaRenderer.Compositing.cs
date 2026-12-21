using Excise.Core.ColorSpaces;
using SkiaSharp;

namespace Excise.Rendering;

// #2386 step 6f: compositing (constant alpha, blend mode, overprint, rendering intent) is the
// walker's. The walker also decides what a transparency group and a tiling cell start with.
// _state's copy serves only content the renderer still runs without a walker (step 6h).
internal partial class RenderContext
{
    /// <summary>How the next form's walker frame starts (consumed by RenderFormXObjectInner).</summary>
    private enum WalkedFormEntry
    {
        Form,

        /// <summary>A transparency group (§11.6.6): Normal, alpha 1, no soft mask inside.</summary>
        TransparencyGroup,

        /// <summary>The current soft mask's group: as a transparency group, in the gs-time CTM and text state.</summary>
        SoftMaskGroup,
    }

    private WalkedFormEntry _walkedFormEntry;

    /// <summary>Render <paramref name="formStream"/> as a transparency group's content.</summary>
    private void RenderFormXObjectAsGroup(Excise.Core.Primitives.PdfStream formStream, WalkedFormEntry entry = WalkedFormEntry.TransparencyGroup)
    {
        _walkedFormEntry = entry;
        try
        {
            RenderFormXObject(formStream);
        }
        finally
        {
            _walkedFormEntry = WalkedFormEntry.Form;
        }
    }

    // While a stroke pattern paints, the fill slots hold the stroke's (RenderStrokePattern).
    private float CurrentFillAlpha => _walker is { } w
        ? (float)(_strokePatternPaint != null ? w.StrokeAlpha : w.FillAlpha)
        : 1;

    // Drawing that is not content (a synthesized appearance) has no walker: §8.4.1 initial values.
    private float CurrentStrokeAlpha => _walker is { } w ? (float)w.StrokeAlpha : 1;
    private SKBlendMode CurrentBlendMode => _walker is { } w ? MapBlendMode(w.BlendMode) : SKBlendMode.SrcOver;
    private bool CurrentFillOverprint => _walker?.FillOverprint ?? false;
    private bool CurrentStrokeOverprint => _walker?.StrokeOverprint ?? false;
    private int CurrentOverprintMode => _walker?.OverprintMode ?? 0;
    private PdfRenderingIntent CurrentRenderingIntent => _walker?.RenderingIntent ?? default;

    /// <summary>
    /// The compositing a form group or image is invoked under (§11.6.6), read from the walker
    /// at the invocation: it applies once, to the finished group, not inside it.
    /// </summary>
    private sealed record InvocationCompositing(
        Excise.Core.Primitives.PdfObject? SoftMask,
        float FillAlpha,
        SKBlendMode BlendMode,
        (SKMatrix DeviceMatrix, SKMatrix? UserTransform)? SoftMaskSpace);

    private InvocationCompositing CaptureInvocation() =>
        new(CurrentSoftMask, CurrentFillAlpha, CurrentBlendMode, CurrentSoftMaskSpace());

    /// <summary>What the renderer captured when the <c>gs</c> set a soft mask: the canvas then, and whose canvas.</summary>
    private sealed record SoftMaskCapture(SKMatrix DeviceMatrix, RenderContext Owner);

    // A stroke pattern's mask is applied once, to the finished stroke (RenderStrokePattern).
    private Excise.Core.Primitives.PdfObject? CurrentSoftMask => _walker is { } w
        ? (_strokePatternPaint != null ? null : w.SoftMask?.Mask)
        : null;

    /// <summary>
    /// The current soft mask's gs-time device matrix and user transform, when this context's
    /// canvas captured it; null otherwise (§11.6.5.1).
    /// </summary>
    private (SKMatrix DeviceMatrix, SKMatrix? UserTransform)? CurrentSoftMaskSpace()
    {
        return _walker is { } w && _strokePatternPaint == null
            && w.SoftMask is { Derived: SoftMaskCapture capture } mask && ReferenceEquals(capture.Owner, this)
            ? (capture.DeviceMatrix, ToSkMatrix(mask.Ctm))
            : null;
    }

    /// <summary>Record where the walker's newly set soft mask was set: this canvas, now.</summary>
    private void CaptureWalkedSoftMask()
    {
        if (_walker?.SoftMask is { Derived: null } mask)
            mask.Derived = new SoftMaskCapture(_canvas.TotalMatrix, this);
    }
}
