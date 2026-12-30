using Excise.Content;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>
/// The fill or stroke colour of the current walk, as the renderer converts it.
/// The hidden-content sink asks this; it does not convert colour itself.
/// </summary>
internal sealed class WalkColour(PdfDocument document)
{
    private readonly PdfDocument _document = document;

    internal FillColour? Fill(ContentStreamWalker walker) => ColorOf(walker, walker.FillColor);

    internal FillColour? Stroke(ContentStreamWalker walker) => ColorOf(walker, walker.StrokeColor);

    // A setting is this walk's own, so what it converts to is kept on it.
    private FillColour? ColorOf(ContentStreamWalker walker, ColorSetting setting)
    {
        if (setting.Derived is Converted known)
            return known.Color;
        var converted = new Converted(Convert(walker, setting));
        // The initial colour is shared by every walk and by the renderer.
        if (!ReferenceEquals(setting, ColorSetting.Initial))
            setting.Derived = converted;
        return converted.Color;
    }

    private sealed record Converted(FillColour? Color);

    /// <summary>As the renderer converts it; null when that takes more than the setting says (a pattern, a space that cannot be read).</summary>
    private FillColour? Convert(ContentStreamWalker walker, ColorSetting setting)
    {
        if (setting.Kind == ColorSettingKind.Tint || setting.Space == "Pattern")
            return null;
        try
        {
            var space = Space(walker, setting);
            var values = setting.Operands?.Select(o => _document.Resolve(o).TryGetNumber(out var n) ? n : 0).ToArray()
                // §8.6.8: a new space starts at its initial colour.
                ?? space.Type switch
                {
                    Excise.Objects.ColorSpaces.PdfColorSpaceType.Separation or Excise.Objects.ColorSpaces.PdfColorSpaceType.DeviceN =>
                        Enumerable.Repeat(1.0, space.Components).ToArray(),
                    Excise.Objects.ColorSpaces.PdfColorSpaceType.DeviceCMYK => [0, 0, 0, 1],
                    _ => new double[space.Components],
                };
            if (!space.IsUsable || space.Type is Excise.Objects.ColorSpaces.PdfColorSpaceType.Pattern or Excise.Objects.ColorSpaces.PdfColorSpaceType.Unknown
                || values.Length < space.Components)
                return null;
            var (r, g, b) = space.ToRgb(values);
            return new FillColour(Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null; // text in a colour we cannot read counts as visible
        }
    }

    private Excise.Objects.ColorSpaces.PdfColorSpace Space(ContentStreamWalker walker, ColorSetting setting)
    {
        if (setting.Kind != ColorSettingKind.Device && setting.Space is not ("DeviceGray" or "DeviceRGB" or "DeviceCMYK"))
        {
            var entry = setting.Resources?.ResolveDictionary(_document, "ColorSpace") is { } own
                ? own.GetOptional(setting.Space) : null;
            entry ??= walker.ResolveResource("ColorSpace", setting.Space);
            if (entry != null)
                return Excise.Objects.ColorSpaces.PdfColorSpace.Parse(entry, _document);
        }
        return Excise.Objects.ColorSpaces.PdfColorSpace.FromName(setting.Space, _document);
    }
}
