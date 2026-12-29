using AwesomeAssertions;
using Excise.Rendering.Tests.Differential;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Graphics.PatternSpaceFixtures;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2247 — <see cref="PatternSpaceFixtures"/> against MuPDF, Ghostscript and Poppler,
/// two of which must agree with each other before their answer is the target.
/// Before the fix every fixture but <c>page-under-cm</c> drew the extended end
/// colour across the page (or the tiling cells 10x too large).
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class PatternSpaceOracleTests : IDisposable
{
    // MuPDF and Ghostscript differ by 3 levels mid-gradient.
    private const int Tolerance = 6;
    private readonly List<string> _temp = new();

    public static TheoryData<string> Fixtures() => new()
    {
        "form-under-cm", "form-cm-inside", "form-matrix", "form-tiling", "pattern-in-tiling-cell", "page-under-cm",
        "mask-under-cm", "mask-cm-after-gs", "mask-group-matrix",
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void MatchesTheReferenceRenderers(string fixture)
    {
        var bytes = Build(fixture);
        var path = Path.Combine(Path.GetTempPath(), $"excise-2247-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);

        using var references = AgreeingRenderers.Render(path, Dpi);
        using var excise = RenderWithExcise(bytes);

        foreach (var at in Points(fixture))
        {
            var (target, readings) = references.ColourAt(at.X, at.Y, Tolerance);
            var e = excise.GetPixel(at.X, at.Y);
            AgreeingRenderers.Distance(e, target).Should().BeLessThanOrEqualTo(Tolerance,
                $"{fixture} at {at}: excise {e}, {readings} (#2247)");
        }
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { } }
        GC.SuppressFinalize(this);
    }
}
