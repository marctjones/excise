namespace Excise.App.Models;

/// <summary>
/// An 8-bit-per-channel colour with alpha, as the view-models hold one (#2150): the type-over
/// colour kept this precision when it was an Avalonia <c>Color</c>, and a view converts it with
/// <see cref="Converters.ArgbColorToBrushConverter"/>.
/// </summary>
internal readonly record struct ArgbColor(byte A, byte R, byte G, byte B)
{
    public static ArgbColor Black { get; } = FromRgb(0, 0, 0);

    public static ArgbColor FromRgb(byte r, byte g, byte b) => new(255, r, g, b);

    public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
}
