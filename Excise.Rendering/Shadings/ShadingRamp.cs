using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>The colours of an axial or radial shading over its parameter s in [0, 1].</summary>
internal readonly record struct ShadingRamp(SKColor[] Colors, float[] Positions)
{
    /// <summary>The same ramp read from s = 1 to s = 0.</summary>
    public ShadingRamp Reversed()
    {
        var colors = new SKColor[Colors.Length];
        var positions = new float[Positions.Length];
        for (var i = 0; i < Colors.Length; i++)
        {
            colors[i] = Colors[Colors.Length - 1 - i];
            positions[i] = 1f - Positions[Positions.Length - 1 - i];
        }

        return new ShadingRamp(colors, positions);
    }
}

/// <summary>
/// ISO 32000-2 §8.7.4.5.3-4: an axial or radial shading paints its
/// parameter s on [0, 1], plus s &lt; 0 when /Extend[0] is true and s &gt; 1
/// when /Extend[1] is true, with the end colours held constant there.
/// Nothing is painted for any other s. The renderer builds its gradient
/// over the finite range [Low, High] that covers the clip, with the end
/// colours held on the extended part, and tiles it with Decal so that s
/// outside the range is transparent. One rule for every geometry and every
/// /Extend combination (#2209, #2217).
/// </summary>
internal readonly record struct ShadingParameterRange(double Low, double High)
{
    public ShadingRamp Remap(ShadingRamp ramp)
    {
        var span = High - Low;
        var colors = new List<SKColor>(ramp.Colors.Length + 2);
        var positions = new List<float>(ramp.Colors.Length + 2);
        if (Low < 0)
        {
            colors.Add(ramp.Colors[0]);
            positions.Add(0f);
        }

        for (var i = 0; i < ramp.Colors.Length; i++)
        {
            colors.Add(ramp.Colors[i]);
            positions.Add((float)((ramp.Positions[i] - Low) / span));
        }

        if (High > 1)
        {
            colors.Add(ramp.Colors[^1]);
            positions.Add(1f);
        }

        return new ShadingRamp(colors.ToArray(), positions.ToArray());
    }
}
