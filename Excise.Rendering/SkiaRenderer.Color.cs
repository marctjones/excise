using Excise.Core.ColorSpaces;
using Excise.Core.Content;
using Excise.Core.Primitives;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

// #2386 step 6e: colour is the walker's. The walker records each side's colour as the stream
// set it (a ColorSetting); the renderer converts it here and caches the result on the setting,
// so a q/Q, a form or a tiling cell that restores an earlier setting restores its colour too.
// _state's colour fields serve only content the renderer still runs without a walker (step 6h).
internal partial class RenderContext
{
    /// <summary>What a <see cref="ColorSetting"/> converts to, under the intent it was converted with.</summary>
    private sealed record DerivedColor(
        SKColor Color,
        DeviceCmykColor? Cmyk,
        string? PatternName,
        ColorOperandSource? Source,
        PdfRenderingIntent Intent);

    private static readonly DerivedColor InitialColor =
        new(SKColors.Black, new DeviceCmykColor(0, 0, 0, 1), null, null, default);

    // While a stroke pattern paints, the fill slots hold the stroke's colour (RenderStrokePattern);
    // _strokePatternPaint marks it until the cell it paints is entered.
    private DerivedColor? WalkedFill => _walker is { } w
        ? Derive(_strokePatternPaint != null ? w.StrokeColor : w.FillColor)
        : null;

    private DerivedColor? WalkedStroke => _walker is { } w ? Derive(w.StrokeColor) : null;

    private SKColor CurrentFillColor => WalkedFill?.Color ?? _state.FillColor;
    private SKColor CurrentStrokeColor => WalkedStroke?.Color ?? _state.StrokeColor;
    private DeviceCmykColor? CurrentFillDeviceCmyk => WalkedFill is { } d ? d.Cmyk : _state.FillDeviceCmyk;
    private DeviceCmykColor? CurrentStrokeDeviceCmyk => WalkedStroke is { } d ? d.Cmyk : _state.StrokeDeviceCmyk;
    private string? CurrentFillPatternName => WalkedFill is { } d ? d.PatternName : _state.FillPatternName;
    private string? CurrentStrokePatternName => WalkedStroke is { } d ? d.PatternName : _state.StrokePatternName;
    private ColorOperandSource? CurrentFillColorSource => WalkedFill is { } d ? d.Source : _state.FillColorSource;
    private ColorOperandSource? CurrentStrokeColorSource => WalkedStroke is { } d ? d.Source : _state.StrokeColorSource;

    private string CurrentFillColorSpace => _walker is { } w
        ? (_strokePatternPaint != null ? w.StrokeColor : w.FillColor).Space
        : _state.FillColorSpace;

    private string CurrentStrokeColorSpace => _walker?.StrokeColor.Space ?? _state.StrokeColorSpace;

    /// <summary>Convert the walker's current colours now, while the resources they were set under are in scope.</summary>
    private void DeriveWalkedColors()
    {
        if (_walker is not { } w)
            return;
        Derive(w.FillColor);
        Derive(w.StrokeColor);
    }

    private DerivedColor Derive(ColorSetting setting)
    {
        if (ReferenceEquals(setting, ColorSetting.Initial))
            return InitialColor;

        var intent = _state.RenderingIntent;
        if (setting.Derived is DerivedColor cached && cached.Intent == intent)
            return cached;

        var derived = Convert(setting, intent);
        setting.Derived = derived;
        return derived;
    }

    // The conversions the renderer's own colour operators made before step 6e.
    private DerivedColor Convert(ColorSetting setting, PdfRenderingIntent intent)
    {
        var operands = setting.Operands ?? [];
        var previous = setting.Previous != null ? Derive(setting.Previous) : InitialColor;
        switch (setting.Kind)
        {
            case ColorSettingKind.Device when setting.Space == "DeviceGray":
                return new(GrayToColor(Number(operands, 0)), null, null, null, intent);
            case ColorSettingKind.Device when setting.Space == "DeviceRGB":
                return new(RgbToColor(Number(operands, 0), Number(operands, 1), Number(operands, 2)), null, null, null, intent);
            case ColorSettingKind.Device:
                var cmyk = new DeviceCmykColor(Number(operands, 0), Number(operands, 1), Number(operands, 2), Number(operands, 3));
                return new(DeviceCmykToColor(cmyk), cmyk, null, null, intent);

            case ColorSettingKind.Space when IsPatternColorSpace(setting.Space):
                // §8.6.8 (Table 73): a Pattern space starts with a pattern that paints nothing (#2428).
                return previous with { PatternName = NoPattern, Intent = intent };

            case ColorSettingKind.Space:
                {
                    // §8.6.8: selecting a space also selects its initial colour (#2433).
                    var initial = InitialColorOperands(setting.Space);
                    var color = initial != null ? ParseColorFromOperands(initial, setting.Space) : null;
                    return color.HasValue
                        ? new(color.Value, TryParseDeviceCmykOperands(initial!, setting.Space), null,
                            new ColorOperandSource(setting.Space, initial!, color.Value), intent)
                        : previous with { PatternName = null, Intent = intent };
                }

            case ColorSettingKind.Components when IsPatternColorSpace(setting.Space):
                {
                    var name = operands.OfType<PdfName>().FirstOrDefault()?.Value;
                    var tint = ParsePatternTintColor(operands, setting.Space);
                    return tint.HasValue
                        ? new(tint.Value, null, name, new ColorOperandSource(setting.Space, operands, tint.Value), intent)
                        : previous with { Cmyk = null, PatternName = name, Intent = intent };
                }

            case ColorSettingKind.Components:
                {
                    var color = ParseColorFromOperands(operands, setting.Space);
                    return color.HasValue
                        ? new(color.Value, TryParseDeviceCmykOperands(operands, setting.Space), null,
                            new ColorOperandSource(setting.Space, operands, color.Value), intent)
                        : previous with { PatternName = null, Intent = intent };
                }

            default: // Tint: the selection's colour, painted by an uncoloured cell (§8.7.3.3).
                return new(previous.Color, null, null, null, intent);
        }
    }

    /// <summary>
    /// The operands of a colour space's §8.6.8 initial colour: black in the device families
    /// (DeviceCMYK 0 0 0 1), a tint of 1.0 in Separation and DeviceN, and 0.0 in every other
    /// component (index 0 for Indexed), which the conversion clamps into a space's /Range.
    /// Null for a space that does not resolve.
    /// </summary>
    private PdfObject[]? InitialColorOperands(string spaceName)
    {
        var space = ResolveColorSpace(spaceName);
        if (space == null || space.Type is PdfColorSpaceType.Pattern or PdfColorSpaceType.Unknown)
            return null;

        var count = Math.Max(1, space.Components);
        var operands = new PdfObject[count];
        for (var i = 0; i < count; i++)
        {
            var value = space.Type switch
            {
                PdfColorSpaceType.Separation or PdfColorSpaceType.DeviceN => 1.0,
                PdfColorSpaceType.DeviceCMYK when i == 3 => 1.0,
                _ => 0.0,
            };
            operands[i] = new PdfReal(value);
        }
        return operands;
    }
}
