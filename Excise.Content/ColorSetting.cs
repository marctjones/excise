using Excise.Core.Primitives;

namespace Excise.Core.Content;

/// <summary>How a <see cref="ColorSetting"/> was made.</summary>
internal enum ColorSettingKind
{
    /// <summary><c>g</c>/<c>G</c>, <c>rg</c>/<c>RG</c>, <c>k</c>/<c>K</c>: a device space and its components.</summary>
    Device,

    /// <summary><c>cs</c>/<c>CS</c>: a new colour space; <see cref="ColorSetting.Operands"/> is null.</summary>
    Space,

    /// <summary><c>sc</c>/<c>scn</c>/<c>SC</c>/<c>SCN</c>: components (and a pattern name) in the current space.</summary>
    Components,

    /// <summary>
    /// The colour an uncoloured (PaintType 2) tiling cell paints with: the tint of the
    /// pattern selection in <see cref="ColorSetting.Previous"/> (§8.7.3.3).
    /// </summary>
    Tint,
}

/// <summary>
/// One side's current colour as the content stream set it (#2386 step 6e): the operator's
/// colour-space name and operands, not a converted colour, because conversion needs the
/// renderer's colour management and the rendering intent in force at the paint (§8.6.5.8).
/// Immutable; every colour operator makes a new one, so a consumer can cache what it derives
/// by reference. <see cref="Previous"/> is the setting it replaced, which a consumer falls back
/// on when operands do not convert, as a reader keeps the old colour for a malformed one.
/// </summary>
internal sealed class ColorSetting
{
    /// <summary>The §8.6.8 initial colour of both sides: DeviceGray black.</summary>
    public static readonly ColorSetting Initial = new(ColorSettingKind.Device, "DeviceGray", [new PdfInteger(0)], null, null);

    public ColorSetting(ColorSettingKind kind, string space, PdfObject[]? operands, ColorSetting? previous, PdfDictionary? resources)
    {
        Kind = kind;
        Space = space;
        Operands = operands;
        Previous = previous?.Collapse();
        Depth = Previous == null ? 0 : Previous.Depth + 1;
        Resources = resources;
    }

    public ColorSettingKind Kind { get; }

    /// <summary>The colour-space name: a device family, a <c>/ColorSpace</c> resource name or <c>Pattern</c>.</summary>
    public string Space { get; }

    public PdfObject[]? Operands { get; }

    public ColorSetting? Previous { get; }

    /// <summary>The resources in scope when it was set, which <see cref="Space"/> resolves through.</summary>
    public PdfDictionary? Resources { get; }

    /// <summary>A consumer's derived value, cached on the setting it came from.</summary>
    internal object? Derived { get; set; }

    private int Depth { get; }

    // How many settings back a fallback may reach: one malformed operator after another is
    // already a broken stream, and an unbounded chain would keep a page's every colour alive.
    private const int MaxFallbackDepth = 8;

    // A setting a consumer has already converted, or one at the depth limit, no longer needs
    // what it replaced.
    private ColorSetting Collapse() => Previous != null && (Derived != null || Depth >= MaxFallbackDepth)
        ? new ColorSetting(Kind, Space, Operands, null, Resources) { Derived = Derived }
        : this;
}
