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
    }

    private WalkedFormEntry _walkedFormEntry;

    /// <summary>Render <paramref name="formStream"/> as a transparency group's content.</summary>
    private void RenderFormXObjectAsGroup(Excise.Core.Primitives.PdfStream formStream)
    {
        _walkedFormEntry = WalkedFormEntry.TransparencyGroup;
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
        : _state.FillAlpha;

    private float CurrentStrokeAlpha => _walker is { } w ? (float)w.StrokeAlpha : _state.StrokeAlpha;
    private SKBlendMode CurrentBlendMode => _walker is { } w ? MapBlendMode(w.BlendMode) : _state.BlendMode;
    private bool CurrentFillOverprint => _walker?.FillOverprint ?? _state.FillOverprint;
    private bool CurrentStrokeOverprint => _walker?.StrokeOverprint ?? _state.StrokeOverprint;
    private int CurrentOverprintMode => _walker?.OverprintMode ?? _state.OverprintMode;
    private PdfRenderingIntent CurrentRenderingIntent => _walker?.RenderingIntent ?? _state.RenderingIntent;
}
