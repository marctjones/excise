using SkiaSharp;

namespace Excise.Rendering.Transparency;

/// <summary>The blend modes of ISO 32000-2 §11.3.5, without Normal.</summary>
internal enum PdfBlendMode
{
    Multiply,
    Screen,
    Overlay,
    Darken,
    Lighten,
    ColorDodge,
    ColorBurn,
    HardLight,
    SoftLight,
    Difference,
    Exclusion,
    Hue,
    Saturation,
    Color,
    Luminosity
}

/// <summary>
/// What happens to the four inks of one pixel: blending, overprint, and taking a group's
/// backdrop back out. Arithmetic only; <see cref="PagePixels"/> holds the pixels.
/// </summary>
internal static class CmykBlending
{
    /// <summary>The PDF blend mode of <paramref name="mode"/>: null for Normal, false for a mode PDF has not.</summary>
    internal static bool TryMap(SKBlendMode mode, out PdfBlendMode? blend)
    {
        switch (mode)
        {
            case SKBlendMode.SrcOver: blend = null; return true;
            case SKBlendMode.Multiply: blend = PdfBlendMode.Multiply; return true;
            case SKBlendMode.Screen: blend = PdfBlendMode.Screen; return true;
            case SKBlendMode.Overlay: blend = PdfBlendMode.Overlay; return true;
            case SKBlendMode.Darken: blend = PdfBlendMode.Darken; return true;
            case SKBlendMode.Lighten: blend = PdfBlendMode.Lighten; return true;
            case SKBlendMode.ColorDodge: blend = PdfBlendMode.ColorDodge; return true;
            case SKBlendMode.ColorBurn: blend = PdfBlendMode.ColorBurn; return true;
            case SKBlendMode.HardLight: blend = PdfBlendMode.HardLight; return true;
            case SKBlendMode.SoftLight: blend = PdfBlendMode.SoftLight; return true;
            case SKBlendMode.Difference: blend = PdfBlendMode.Difference; return true;
            case SKBlendMode.Exclusion: blend = PdfBlendMode.Exclusion; return true;
            case SKBlendMode.Hue: blend = PdfBlendMode.Hue; return true;
            case SKBlendMode.Saturation: blend = PdfBlendMode.Saturation; return true;
            case SKBlendMode.Color: blend = PdfBlendMode.Color; return true;
            case SKBlendMode.Luminosity: blend = PdfBlendMode.Luminosity; return true;
            default:
                blend = null;
                return false;
        }
    }

    private static DeviceCmykColor Blend(
        DeviceCmykColor backdrop,
        DeviceCmykColor source,
        PdfBlendMode blend)
    {
        if (blend is PdfBlendMode.Hue or
            PdfBlendMode.Saturation or
            PdfBlendMode.Color or
            PdfBlendMode.Luminosity)
        {
            return BlendNonseparable(backdrop, source, blend);
        }

        return new DeviceCmykColor(
            1 - BlendAdditiveComponent(1 - backdrop.C, 1 - source.C, blend),
            1 - BlendAdditiveComponent(1 - backdrop.M, 1 - source.M, blend),
            1 - BlendAdditiveComponent(1 - backdrop.Y, 1 - source.Y, blend),
            1 - BlendAdditiveComponent(1 - backdrop.K, 1 - source.K, blend));
    }

    /// <summary>
    /// The color to composite for <paramref name="source"/> over <paramref name="backdrop"/>: the source
    /// itself where there is no backdrop, and in between by the backdrop's alpha (§11.3.6).
    /// </summary>
    internal static DeviceCmykColor BlendWithBackdropAlpha(
        DeviceCmykColor backdrop,
        DeviceCmykColor source,
        PdfBlendMode? mode,
        double backdropAlpha)
    {
        if (mode is not { } blend)
            return source;

        var blended = Blend(backdrop, source, blend);

        if (backdropAlpha <= 1e-9)
            return source;
        if (backdropAlpha >= 1 - 1e-9)
            return blended;

        return Lerp(source, blended, backdropAlpha);
    }

    private static DeviceCmykColor Lerp(DeviceCmykColor from, DeviceCmykColor to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new DeviceCmykColor(
            from.C + ((to.C - from.C) * t),
            from.M + ((to.M - from.M) * t),
            from.Y + ((to.Y - from.Y) * t),
            from.K + ((to.K - from.K) * t));
    }

    internal static bool IsZeroInk(DeviceCmykColor color)
        => Math.Abs(color.C) < 1e-9 &&
           Math.Abs(color.M) < 1e-9 &&
           Math.Abs(color.Y) < 1e-9 &&
           Math.Abs(color.K) < 1e-9;

    internal static bool IsFullBlackInk(DeviceCmykColor color)
        => Math.Abs(color.C) < 1e-9 &&
           Math.Abs(color.M) < 1e-9 &&
           Math.Abs(color.Y) < 1e-9 &&
           Math.Abs(color.K - 1) < 1e-9;

    private static double BlendAdditiveComponent(double b, double s, PdfBlendMode blend)
    {
        b = Math.Clamp(b, 0, 1);
        s = Math.Clamp(s, 0, 1);
        return blend switch
        {
            PdfBlendMode.Multiply => b * s,
            PdfBlendMode.Screen => b + s - (b * s),
            PdfBlendMode.Overlay => b <= 0.5 ? 2 * b * s : 1 - (2 * (1 - b) * (1 - s)),
            PdfBlendMode.Darken => Math.Min(b, s),
            PdfBlendMode.Lighten => Math.Max(b, s),
            PdfBlendMode.ColorDodge => s >= 1 ? 1 : b <= 0 ? 0 : Math.Min(1, b / (1 - s)),
            PdfBlendMode.ColorBurn => s <= 0 ? 0 : b >= 1 ? 1 : 1 - Math.Min(1, (1 - b) / s),
            PdfBlendMode.HardLight => s <= 0.5 ? 2 * b * s : 1 - (2 * (1 - b) * (1 - s)),
            PdfBlendMode.SoftLight => SoftLight(b, s),
            PdfBlendMode.Difference => Math.Abs(b - s),
            PdfBlendMode.Exclusion => b + s - (2 * b * s),
            _ => s
        };
    }

    /// <summary>
    /// The non-separable blend modes in a DeviceCMYK space, as ISO 32000-2 §11.3.5 closes that
    /// clause: C, M and Y are complemented to R, G and B (<c>1 - c</c>), the RGB formulae run on
    /// those, and the result is complemented back. K is not blended at all: it is the BACKDROP's K
    /// for Hue, Saturation and Color and the SOURCE's K for Luminosity.
    ///
    /// <para>This used to convert all four channels to RGB through the colour-managed preview
    /// conversion and back. That cannot return the backdrop's own ink: a grey Hue-blended over pure
    /// black <c>(0 0 0 1)</c> came back as <c>(0 .11 .09 .86)</c>, a lighter, tinted patch where
    /// Ghostscript and mutool leave the black untouched, which painted the "X" Ghent GWG160 and
    /// GWG161 exist to forbid in eight cells (#1528).</para>
    /// </summary>
    private static DeviceCmykColor BlendNonseparable(
        DeviceCmykColor backdrop,
        DeviceCmykColor source,
        PdfBlendMode blend)
    {
        var backdropColor = new RgbColor(1 - backdrop.C, 1 - backdrop.M, 1 - backdrop.Y);
        var sourceColor = new RgbColor(1 - source.C, 1 - source.M, 1 - source.Y);
        var rgb = blend switch
        {
            PdfBlendMode.Hue => SetLum(SetSat(sourceColor, Sat(backdropColor)), Lum(backdropColor)),
            PdfBlendMode.Saturation => SetLum(SetSat(backdropColor, Sat(sourceColor)), Lum(backdropColor)),
            PdfBlendMode.Color => SetLum(sourceColor, Lum(backdropColor)),
            PdfBlendMode.Luminosity => SetLum(backdropColor, Lum(sourceColor)),
            _ => sourceColor
        };
        return new DeviceCmykColor(
            Math.Clamp(1 - rgb.R, 0, 1),
            Math.Clamp(1 - rgb.G, 0, 1),
            Math.Clamp(1 - rgb.B, 0, 1),
            blend == PdfBlendMode.Luminosity ? source.K : backdrop.K);
    }

    private readonly record struct RgbColor(double R, double G, double B);

    private static double Lum(RgbColor color)
        => (0.3 * color.R) + (0.59 * color.G) + (0.11 * color.B);

    private static double Sat(RgbColor color)
        => Math.Max(color.R, Math.Max(color.G, color.B)) -
           Math.Min(color.R, Math.Min(color.G, color.B));

    private static RgbColor SetLum(RgbColor color, double targetLum)
    {
        var delta = targetLum - Lum(color);
        return ClipColor(new RgbColor(color.R + delta, color.G + delta, color.B + delta));
    }

    private static RgbColor ClipColor(RgbColor color)
    {
        var lum = Lum(color);
        var min = Math.Min(color.R, Math.Min(color.G, color.B));
        var max = Math.Max(color.R, Math.Max(color.G, color.B));
        var r = color.R;
        var g = color.G;
        var b = color.B;

        if (min < 0)
        {
            r = lum + (((r - lum) * lum) / (lum - min));
            g = lum + (((g - lum) * lum) / (lum - min));
            b = lum + (((b - lum) * lum) / (lum - min));
        }

        if (max > 1)
        {
            r = lum + (((r - lum) * (1 - lum)) / (max - lum));
            g = lum + (((g - lum) * (1 - lum)) / (max - lum));
            b = lum + (((b - lum) * (1 - lum)) / (max - lum));
        }

        return new RgbColor(
            Math.Clamp(r, 0, 1),
            Math.Clamp(g, 0, 1),
            Math.Clamp(b, 0, 1));
    }

    private static RgbColor SetSat(RgbColor color, double targetSat)
    {
        var channels = new[]
        {
            new ColorChannel(0, color.R),
            new ColorChannel(1, color.G),
            new ColorChannel(2, color.B)
        };
        Array.Sort(channels, static (a, b) => a.Value.CompareTo(b.Value));

        var min = channels[0];
        var mid = channels[1];
        var max = channels[2];
        if (max.Value > min.Value)
        {
            mid = mid with { Value = ((mid.Value - min.Value) * targetSat) / (max.Value - min.Value) };
            max = max with { Value = targetSat };
        }
        else
        {
            mid = mid with { Value = 0 };
            max = max with { Value = 0 };
        }
        min = min with { Value = 0 };

        var result = new double[3];
        result[min.Index] = min.Value;
        result[mid.Index] = mid.Value;
        result[max.Index] = max.Value;
        return new RgbColor(result[0], result[1], result[2]);
    }

    private readonly record struct ColorChannel(int Index, double Value);

    private static double SoftLight(double b, double s)
    {
        if (s <= 0.5)
            return b - ((1 - (2 * s)) * b * (1 - b));

        var d = b <= 0.25
            ? (((16 * b - 12) * b) + 4) * b
            : Math.Sqrt(b);
        return b + ((2 * s - 1) * (d - b));
    }

    /// <summary>
    /// OPM 1 colorant merge: components the source specifies as exactly zero
    /// leave the backdrop's colorant unchanged; nonzero components paint
    /// (replace) as usual. ISO 32000-1 §8.6.7, "nonzero overprint mode".
    /// </summary>
    internal static DeviceCmykColor MergeOverprintZeroComponents(
        DeviceCmykColor backdrop,
        DeviceCmykColor source)
        => new(
            Math.Abs(source.C) < 1e-9 ? backdrop.C : source.C,
            Math.Abs(source.M) < 1e-9 ? backdrop.M : source.M,
            Math.Abs(source.Y) < 1e-9 ? backdrop.Y : source.Y,
            Math.Abs(source.K) < 1e-9 ? backdrop.K : source.K);

    internal static bool HasZeroComponent(DeviceCmykColor color)
        => Math.Abs(color.C) < 1e-9 ||
           Math.Abs(color.M) < 1e-9 ||
           Math.Abs(color.Y) < 1e-9 ||
           Math.Abs(color.K) < 1e-9;

    /// <summary>
    /// Two inks on one pixel, one colourant at a time: what is not covered by either.
    /// The same rule the multiplicative tint transforms of real DeviceN spaces use.
    /// </summary>
    internal static DeviceCmykColor CombineInks(DeviceCmykColor a, DeviceCmykColor b)
        => new(
            1 - ((1 - a.C) * (1 - b.C)),
            1 - ((1 - a.M) * (1 - b.M)),
            1 - ((1 - a.Y) * (1 - b.Y)),
            1 - ((1 - a.K) * (1 - b.K)));

    /// <summary>
    /// Remove a NON-isolated transparency group's initial backdrop from the
    /// group's accumulated colour, per ISO 32000-1/-2 <b>§11.4.4</b> "Group
    /// compositing computations" — <b>#1504</b>.
    ///
    /// <para>⚠️ #1504's title and body cite this as §11.4.6. That is wrong in
    /// BOTH editions: §11.4.6 is "Knockout groups" in ISO 32000-1:2008 and in
    /// ISO 32000-2:2020 alike, and the result formula below is §11.4.4 in
    /// both. Checked against the clause text rather than restated (#936).</para>
    ///
    /// <para>The elements of a non-isolated group are composited onto a
    /// backdrop that INCLUDES the group's initial backdrop, so the blend modes
    /// used inside the group have something to act on. The group's result must
    /// therefore have that backdrop taken back out before the result is itself
    /// composited onto the same backdrop, or the backdrop is counted twice.
    /// The clause's result formula is</para>
    ///
    /// <code>
    /// C = Cn + (Cn - C0) * (a0 / agn - a0)     f = fgn     a = agn
    /// </code>
    ///
    /// <para>where <c>Cn</c> is the accumulated colour after the last group
    /// element (backdrop included), <c>C0</c>/<c>a0</c> are the initial
    /// backdrop's colour and alpha, and <c>agn</c> is the group alpha — the
    /// accumulated alpha of the group's elements ONLY. The clause gives the
    /// same operation more intuitively as an inverse Normal composite,
    /// <c>C = (Cn - phi*C0) / (1 - phi)</c> with backdrop fraction
    /// <c>phi = (1 - agn) * a0 / Union(a0, agn)</c>; the form used here is the
    /// spec's own simplification of it.</para>
    ///
    /// <para><b>Why <c>a0</c> is derived and <c>C0</c> is read.</b> The child's
    /// accumulated alpha is <c>an = Union(a0, agn)</c>, so
    /// <c>a0 = (an - agn) / (1 - agn)</c>. Deriving it rather than reading the
    /// parent's alpha is not a shortcut — it is what makes this correct for the
    /// pixels <see cref="PagePixels"/>'s group sync rewrote.
    /// That sync folds Skia-RGB paint inside the child (text, gray/RGB fills,
    /// fills carrying their own <c>/SMask</c>) into the child backdrop at the
    /// group bitmap's own alpha, i.e. at <c>agn</c> with a colour that never
    /// included the seed. For those pixels the derivation yields
    /// <c>a0 = 0</c> and removal correctly does nothing, where reading the
    /// parent's <c>a0</c> would subtract a backdrop that is not in there.
    /// <c>C0</c> still comes from the seed source, which is the only place the
    /// seeded colour survives.</para>
    ///
    /// <para><b>Numerical behaviour at small <c>agn</c>.</b> The factor grows
    /// like <c>a0/agn</c>, so the 1/255 quantisation of <c>Cn</c> is amplified
    /// by up to 255x — but this colour is then composited at <c>agn</c>, so the
    /// error reaching the page is <c>agn * 0.004 * a0/agn = 0.004 * a0</c>, one
    /// quantisation step, independent of <c>agn</c>. No epsilon floor is
    /// needed and none is used; a floor would silently reinstate the double
    /// count. <c>agn</c> cannot be zero here: the caller has already skipped
    /// the pixel when the composite alpha is zero, and that alpha has
    /// <c>agn</c> as a factor. The clamps are for the gamut, not the algebra —
    /// removal legitimately extrapolates, and a component may land outside
    /// [0,1] when the true source colour sits on the gamut edge.</para>
    ///
    /// <para>Pure arithmetic and <c>internal</c> so the spec property can be
    /// pinned without a renderer: compose per §11.4.4 and remove, and the
    /// group's own source colour comes back —
    /// <c>NonIsolatedGroupBackdropRemovalTests</c>.</para>
    /// </summary>
    internal static DeviceCmykColor RemoveInitialBackdrop(
        DeviceCmykColor accumulated,
        double accumulatedAlpha,
        double groupAlpha,
        DeviceCmykColor initial)
    {
        // agn == 1 leaves the factor at a0 - a0 = 0 (an opaque group hides its
        // backdrop entirely) and makes the a0 derivation 0/0. Nothing to do.
        // agn <= 0 cannot reach the caller (the composite alpha has agn as a
        // factor and a zero composite alpha skips the pixel), but a direct
        // caller could, and 0 group alpha means 0 group contribution.
        if (groupAlpha >= 1 || groupAlpha <= 0)
            return accumulated;

        // Byte rounding can put `an` a step below `agn` on a pixel that was
        // never seeded, so clamp rather than trusting the subtraction's sign.
        var backdropAlpha = Math.Clamp((accumulatedAlpha - groupAlpha) / (1 - groupAlpha), 0, 1);
        if (backdropAlpha <= 0)
            return accumulated;

        var factor = (backdropAlpha / groupAlpha) - backdropAlpha;
        if (factor <= 0)
            return accumulated;

        return new DeviceCmykColor(
            Math.Clamp(accumulated.C + ((accumulated.C - initial.C) * factor), 0, 1),
            Math.Clamp(accumulated.M + ((accumulated.M - initial.M) * factor), 0, 1),
            Math.Clamp(accumulated.Y + ((accumulated.Y - initial.Y) * factor), 0, 1),
            Math.Clamp(accumulated.K + ((accumulated.K - initial.K) * factor), 0, 1));
    }
}
