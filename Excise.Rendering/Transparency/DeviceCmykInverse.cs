using System.Runtime.CompilerServices;

namespace Excise.Rendering.Transparency;

/// <summary>
/// RGB to DeviceCMYK as the inverse of a given CMYK-to-RGB forward conversion, so
/// that <c>forward(inverse(rgb)) ≈ rgb</c> wherever the forward can reach the colour
/// (#2219). The renderer folds RGB paint into a retained CMYK backdrop (group and page
/// syncs, overprint backdrops, image composites, paper colour) and reads it back through
/// the forward; with <c>k = 1 - max(r, g, b)</c> that round trip drifted, and
/// <c>0.2 0.6 0.3 rg</c> painted in a DeviceCMYK group came back 25 levels too blue.
///
/// <para><b>Neutrals.</b> An exact grey (r = g = b) folds to K alone, K = 1 - g: ISO
/// 32000-2 §10.4.2's DeviceGray-to-DeviceCMYK conversion, and what mutool and Ghostscript
/// draw for <c>0 g</c> or <c>0.5 g</c> painted in a DeviceCMYK group, opaque or at
/// <c>/ca 0.5</c>. A pixel cannot say whether it was DeviceGray or an RGB grey (which the
/// references colour-manage instead); gray is the common case and the one they agree on.
/// Within <see cref="NeutralBlendLevels"/> levels of chroma the result blends into the
/// solve, so neighbouring colours get no seam.</para>
///
/// <para><b>Black generation.</b> RGB-to-CMYK has one degree of freedom too many. K is
/// pulled toward the K-only ramp of the forward itself: the K whose ramp colour has the
/// same lightest channel as the target (100% grey-component replacement). A colour on
/// that ramp, such as <c>0 0 0 1 k</c>'s (35, 31, 32), therefore folds back to K alone.</para>
///
/// <para><b>Solve.</b> A bounded Levenberg-Marquardt solve over C, M, Y and K that
/// minimises CIELAB distance with lightness counted twice, plus a small penalty on K's
/// distance from the ramp rule. The Jacobian comes from forward differences one lattice
/// cell wide, because the renderer's forward returns bytes. A colour outside the
/// forward's gamut (saturated sRGB is outside SWOP) keeps its lightness and hue and
/// gives up chroma, as the references' colour management does.</para>
///
/// <para>Results are cached per 24-bit RGB value in a fixed-size direct-mapped table, and
/// the instance is shared per forward converter, so render threads reuse each other's
/// solves and memory stays bounded however many colours a page has.</para>
/// </summary>
internal sealed class DeviceCmykInverse
{
    internal delegate (double R, double G, double B) Forward(double c, double m, double y, double k);

    private const int RampSteps = 64;
    private const int MaxIterations = 24;
    private const int CacheBits = 18;
    internal const int NeutralBlendLevels = 2;
    private const double LightnessWeight = 2;
    private const double KRuleWeight = 1e-4;
    private const double DifferenceStep = 1.0 / 16;
    // Residuals are CIELAB / 100, so this is ΔE 0.3: under a byte step of sRGB.
    private const double ConvergedError = 0.003;

    private const int NodeSteps = 8;
    private const int NodeCount = (NodeSteps + 1) * (NodeSteps + 1) * (NodeSteps + 1) * (NodeSteps + 1);

    private static readonly ConditionalWeakTable<object, DeviceCmykInverse> Shared = new();

    private readonly Forward _forward;
    private readonly double[] _rampLightest = new double[RampSteps + 1];
    private readonly Lazy<float[]> _nodes;
    // Slot = (rgb + 1) << 40 | four 10-bit inks; 0 is empty. One 64-bit word per slot, so
    // a read never sees half of another thread's write.
    private readonly ulong[] _cache = new ulong[1 << CacheBits];

    internal DeviceCmykInverse(Forward forward)
    {
        _forward = forward;
        for (var i = 0; i <= RampSteps; i++)
        {
            var (r, g, b) = forward(0, 0, 0, i / (double)RampSteps);
            _rampLightest[i] = Math.Max(r, Math.Max(g, b));
        }

        _nodes = new Lazy<float[]>(BuildNodes, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    // The forward at every node of a 9^4 CMYK grid, for a start point near the global
    // solution: Gauss-Newton alone cannot leave a channel the forward clamps at 0
    // (dR/dC = 0 under heavy cyan), and stalls there.
    private float[] BuildNodes()
    {
        var nodes = new float[NodeCount * 3];
        var index = 0;
        for (var c = 0; c <= NodeSteps; c++)
            for (var m = 0; m <= NodeSteps; m++)
                for (var y = 0; y <= NodeSteps; y++)
                    for (var k = 0; k <= NodeSteps; k++)
                    {
                        var (r, g, b) = Measure(c / (double)NodeSteps, m / (double)NodeSteps, y / (double)NodeSteps, k / (double)NodeSteps);
                        nodes[index++] = (float)r;
                        nodes[index++] = (float)g;
                        nodes[index++] = (float)b;
                    }

        return nodes;
    }

    private void NearestNode(double r, double g, double b, double kRule, Span<double> x)
    {
        var nodes = _nodes.Value;
        var best = 0;
        var bestDistance = double.PositiveInfinity;
        for (var i = 0; i < NodeCount; i++)
        {
            var dr = nodes[i * 3] - r;
            var dg = nodes[(i * 3) + 1] - g;
            var db = nodes[(i * 3) + 2] - b;
            var dk = (i % (NodeSteps + 1)) / (double)NodeSteps - kRule;
            var distance = (dr * dr) + (dg * dg) + (db * db) + (KRuleWeight * dk * dk);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        const int n = NodeSteps + 1;
        x[3] = (best % n) / (double)NodeSteps;
        x[2] = (best / n % n) / (double)NodeSteps;
        x[1] = (best / (n * n) % n) / (double)NodeSteps;
        x[0] = (best / (n * n * n)) / (double)NodeSteps;
    }

    /// <summary>
    /// The inverse shared by every caller with the same forward <paramref name="owner"/>
    /// (the preview colour space's converter); built on first use.
    /// </summary>
    internal static DeviceCmykInverse For(object owner, Forward forward)
        => Shared.GetValue(owner, _ => new DeviceCmykInverse(forward));

    internal DeviceCmykColor ToDeviceCmyk(double r, double g, double b)
    {
        var r8 = ToByte(r);
        var g8 = ToByte(g);
        var b8 = ToByte(b);

        // Paper carries no ink, whatever the forward draws for it.
        if (r8 == 255 && g8 == 255 && b8 == 255)
            return new DeviceCmykColor(0, 0, 0, 0);

        var key = (r8 << 16) | (g8 << 8) | b8;
        var slot = (int)(((uint)key * 2654435761u) >> (32 - CacheBits));
        var entry = Volatile.Read(ref _cache[slot]);
        if (entry >> 40 == (ulong)key + 1)
            return Unpack(entry);

        var chroma = Math.Max(r8, Math.Max(g8, b8)) - Math.Min(r8, Math.Min(g8, b8));
        var neutral = new DeviceCmykColor(0, 0, 0, 1 - (((r8 + g8 + b8) / 3.0) / 255));
        DeviceCmykColor result;
        if (chroma == 0)
        {
            result = neutral;
        }
        else
        {
            result = Solve(r8 / 255.0, g8 / 255.0, b8 / 255.0);
            if (chroma < NeutralBlendLevels)
            {
                var w = 1 - (chroma / (double)NeutralBlendLevels);
                result = new DeviceCmykColor(
                    (w * neutral.C) + ((1 - w) * result.C),
                    (w * neutral.M) + ((1 - w) * result.M),
                    (w * neutral.Y) + ((1 - w) * result.Y),
                    (w * neutral.K) + ((1 - w) * result.K));
            }
        }

        entry = (((ulong)key + 1) << 40) | Pack(result);
        Volatile.Write(ref _cache[slot], entry);

        // Return the packed value so a cached and an uncached call agree exactly.
        return Unpack(entry);
    }

    /// <summary>
    /// The K whose K-only ramp colour has <paramref name="lightest"/> as its lightest
    /// channel; 1 when the target is darker than the forward's K = 1.
    /// </summary>
    internal double KRule(double lightest)
    {
        var ramp = _rampLightest;
        if (lightest >= ramp[0])
            return 0;
        for (var i = 1; i <= RampSteps; i++)
        {
            if (lightest >= ramp[i])
            {
                var span = ramp[i - 1] - ramp[i];
                var t = span > 1e-12 ? (ramp[i - 1] - lightest) / span : 0;
                return (i - 1 + t) / RampSteps;
            }
        }

        return 1;
    }

    private DeviceCmykColor Solve(double r, double g, double b)
    {
        var lightest = Math.Max(r, Math.Max(g, b));
        var kRule = KRule(lightest);
        var (tL, tA, tB) = Weighted(ToLab(r, g, b));
        Span<double> best = stackalloc double[4];
        Span<double> x = stackalloc double[4];
        var bestCost = double.PositiveInfinity;
        var bestError = double.PositiveInfinity;

        // Three starts: the undercolour formula at the rule's K (neutrals and most
        // colours converge from here), the nearest node of the forward's own grid, and
        // the plain k = 1 - max(r, g, b) formula this replaced, so a solve never ends
        // further from the target than it did. A start runs only when the ones before it
        // did not reach the target.
        for (var start = 0; start < 3 && bestError > ConvergedError; start++)
        {
            switch (start)
            {
                case 0:
                    Undercolour(r, g, b, kRule, x);
                    break;
                case 1:
                    NearestNode(tL, tA, tB, kRule, x);
                    break;
                default:
                    Undercolour(r, g, b, 1 - Math.Max(r, Math.Max(g, b)), x);
                    break;
            }

            var (cost, error) = Refine(x, tL, tA, tB, kRule);
            if (cost < bestCost)
            {
                bestCost = cost;
                bestError = error;
                x.CopyTo(best);
            }
        }

        return new DeviceCmykColor(best[0], best[1], best[2], best[3]);
    }

    private static void Undercolour(double r, double g, double b, double k, Span<double> x)
    {
        var white = 1 - k;
        if (white > 1e-6)
        {
            x[0] = Math.Clamp((white - r) / white, 0, 1);
            x[1] = Math.Clamp((white - g) / white, 0, 1);
            x[2] = Math.Clamp((white - b) / white, 0, 1);
        }
        else
        {
            x[0] = x[1] = x[2] = 0;
        }

        x[3] = Math.Clamp(k, 0, 1);
    }

    /// <summary>
    /// Bounded Levenberg-Marquardt from <paramref name="x"/>, in place. A component at
    /// a bound whose step points out of the box is held there and the rest solved
    /// without it; clamping the full step instead stalls against the bound.
    /// </summary>
    private (double Cost, double Error) Refine(Span<double> x, double r, double g, double b, double kRule)
    {
        Span<double> residual = stackalloc double[3];
        Span<double> trialResidual = stackalloc double[3];
        Span<double> trial = stackalloc double[4];
        Span<double> jacobian = stackalloc double[12];
        Span<double> normal = stackalloc double[16];
        Span<double> gradient = stackalloc double[4];
        Span<double> step = stackalloc double[4];
        Span<bool> held = stackalloc bool[4];

        var cost = Evaluate(x, r, g, b, kRule, residual);
        var damping = 1e-3;
        for (var iteration = 0; iteration < MaxIterations; iteration++)
        {
            if (MaxAbs(residual) <= ConvergedError)
                break;

            var previousCost = cost;

            // Forward differences, stepped inward at the upper bound.
            for (var j = 0; j < 4; j++)
            {
                x.CopyTo(trial);
                var h = trial[j] + DifferenceStep <= 1 ? DifferenceStep : -DifferenceStep;
                trial[j] += h;
                var (tr, tg, tb) = Measure(trial[0], trial[1], trial[2], trial[3]);
                jacobian[j] = (tr - r - residual[0]) / h;
                jacobian[4 + j] = (tg - g - residual[1]) / h;
                jacobian[8 + j] = (tb - b - residual[2]) / h;
            }

            // Normal equations: (JᵀJ + w e_K e_Kᵀ) and Jᵀr + w (K - Krule) e_K.
            for (var i = 0; i < 4; i++)
            {
                gradient[i] = (jacobian[i] * residual[0]) + (jacobian[4 + i] * residual[1]) + (jacobian[8 + i] * residual[2]);
                for (var j = 0; j < 4; j++)
                {
                    normal[(i * 4) + j] = (jacobian[i] * jacobian[j]) +
                        (jacobian[4 + i] * jacobian[4 + j]) +
                        (jacobian[8 + i] * jacobian[8 + j]);
                }
            }

            normal[15] += KRuleWeight;
            gradient[3] += KRuleWeight * (x[3] - kRule);

            var improved = false;
            for (var attempt = 0; attempt < 8 && !improved; attempt++)
            {
                held.Clear();
                var solved = false;
                for (var pass = 0; pass < 4; pass++)
                {
                    solved = SolveDamped(normal, gradient, damping, held, step);
                    if (!solved)
                        break;

                    var newlyHeld = false;
                    for (var j = 0; j < 4; j++)
                    {
                        var target = x[j] - step[j];
                        if (!held[j] && ((x[j] <= 0 && target < 0) || (x[j] >= 1 && target > 1)))
                        {
                            held[j] = true;
                            newlyHeld = true;
                        }
                    }

                    if (!newlyHeld)
                        break;
                }

                if (solved)
                {
                    for (var j = 0; j < 4; j++)
                        trial[j] = held[j] ? x[j] : Math.Clamp(x[j] - step[j], 0, 1);

                    var trialCost = Evaluate(trial, r, g, b, kRule, trialResidual);
                    if (trialCost < cost)
                    {
                        trial.CopyTo(x);
                        trialResidual.CopyTo(residual);
                        cost = trialCost;
                        damping = Math.Max(damping / 10, 1e-9);
                        improved = true;
                        continue;
                    }
                }

                damping *= 10;
            }

            // Stop once a step buys less than 1% (an out-of-gamut target, at the
            // nearest colour the forward reaches).
            if (!improved || previousCost - cost < previousCost * 0.01)
                break;
        }

        return (cost, MaxAbs(residual));
    }

    // The solve minimises CIELAB distance, as an ICC colorimetric conversion does, so a
    // colour outside the forward's gamut lands where mutool and Ghostscript put it
    // (sRGB (0, 128, 255) on SWOP: (68, 119, 188)), not at the nearest RGB triple.
    private (double L, double A, double B) Measure(double c, double m, double y, double k)
    {
        var (r, g, b) = _forward(c, m, y, k);
        return Weighted(ToLab(r, g, b));
    }

    // Lightness counts LightnessWeight times: out of gamut, a reference CMM keeps
    // lightness and hue and gives up chroma.
    private static (double L, double A, double B) Weighted((double L, double A, double B) lab)
        => (lab.L * LightnessWeight, lab.A, lab.B);

    /// <summary>sRGB (0..1) to CIELAB (D65) / 100.</summary>
    internal static (double L, double A, double B) ToLab(double r, double g, double b)
    {
        var lr = Linear(r);
        var lg = Linear(g);
        var lb = Linear(b);
        var x = ((0.4124 * lr) + (0.3576 * lg) + (0.1805 * lb)) / 0.95047;
        var y = (0.2126 * lr) + (0.7152 * lg) + (0.0722 * lb);
        var z = ((0.0193 * lr) + (0.1192 * lg) + (0.9505 * lb)) / 1.08883;
        var fx = F(x);
        var fy = F(y);
        var fz = F(z);
        return ((1.16 * fy) - 0.16, 5 * (fx - fy), 2 * (fy - fz));

        static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : ((24389.0 / 27 * t) + 16) / 116;
    }

    private double Evaluate(ReadOnlySpan<double> x, double r, double g, double b, double kRule, Span<double> residual)
    {
        var (fr, fg, fb) = Measure(x[0], x[1], x[2], x[3]);
        residual[0] = fr - r;
        residual[1] = fg - g;
        residual[2] = fb - b;
        var kOff = x[3] - kRule;
        return (residual[0] * residual[0]) + (residual[1] * residual[1]) + (residual[2] * residual[2]) +
            (KRuleWeight * kOff * kOff);
    }

    // Solve (A + λ diag(A)) s = g by Gaussian elimination with partial pivoting; a held
    // component gets s = 0.
    private static bool SolveDamped(
        ReadOnlySpan<double> a,
        ReadOnlySpan<double> g,
        double damping,
        ReadOnlySpan<bool> held,
        Span<double> s)
    {
        Span<double> m = stackalloc double[20];
        for (var i = 0; i < 4; i++)
        {
            for (var j = 0; j < 4; j++)
                m[(i * 5) + j] = held[i] || held[j] ? (i == j ? 1 : 0) : a[(i * 4) + j];
            if (!held[i])
                m[(i * 5) + i] += damping * (a[(i * 4) + i] + 1e-6);
            m[(i * 5) + 4] = held[i] ? 0 : g[i];
        }

        for (var col = 0; col < 4; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < 4; row++)
            {
                if (Math.Abs(m[(row * 5) + col]) > Math.Abs(m[(pivot * 5) + col]))
                    pivot = row;
            }

            if (Math.Abs(m[(pivot * 5) + col]) < 1e-15)
                return false;

            if (pivot != col)
            {
                for (var j = 0; j < 5; j++)
                    (m[(col * 5) + j], m[(pivot * 5) + j]) = (m[(pivot * 5) + j], m[(col * 5) + j]);
            }

            for (var row = col + 1; row < 4; row++)
            {
                var factor = m[(row * 5) + col] / m[(col * 5) + col];
                for (var j = col; j < 5; j++)
                    m[(row * 5) + j] -= factor * m[(col * 5) + j];
            }
        }

        for (var row = 3; row >= 0; row--)
        {
            var sum = m[(row * 5) + 4];
            for (var j = row + 1; j < 4; j++)
                sum -= m[(row * 5) + j] * s[j];
            s[row] = sum / m[(row * 5) + row];
        }

        return true;
    }

    private static double MaxAbs(ReadOnlySpan<double> values)
        => Math.Max(Math.Abs(values[0]), Math.Max(Math.Abs(values[1]), Math.Abs(values[2])));

    private static int ToByte(double value)
        => (int)Math.Round(Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 1) * 255);

    private static ulong Pack(DeviceCmykColor color)
        => (To10(color.C) << 30) | (To10(color.M) << 20) | (To10(color.Y) << 10) | To10(color.K);

    private static DeviceCmykColor Unpack(ulong packed)
        => new(
            ((packed >> 30) & 1023) / 1023.0,
            ((packed >> 20) & 1023) / 1023.0,
            ((packed >> 10) & 1023) / 1023.0,
            (packed & 1023) / 1023.0);

    private static ulong To10(double value)
        => (ulong)Math.Round(Math.Clamp(value, 0, 1) * 1023);
}
