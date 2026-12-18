using AwesomeAssertions;
using Excise.Rendering.Differential;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Graphics.PatternSpaceFixtures;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2247 — <see cref="PatternSpaceFixtures"/> against MuPDF and Ghostscript,
/// which must agree with each other before their answer is the target.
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
    public void MatchesMuPdfAndGhostscript(string fixture)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "ghostscript not installed");

        var bytes = Build(fixture);
        var path = Path.Combine(Path.GetTempPath(), $"excise-2247-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        using var gs = GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi);
        using var excise = RenderWithExcise(bytes);
        mutool.Should().NotBeNull();
        gs.Should().NotBeNull();

        foreach (var at in Points(fixture))
        {
            var m = mutool!.GetPixel(at.X, at.Y);
            var g = gs!.GetPixel(at.X, at.Y);
            Distance(m, g).Should().BeLessThanOrEqualTo(Tolerance,
                $"{fixture} at {at}: MuPDF {m} and Ghostscript {g} must agree before they are the target");
            var e = excise.GetPixel(at.X, at.Y);
            Distance(e, m).Should().BeLessThanOrEqualTo(Tolerance,
                $"{fixture} at {at}: excise {e}, MuPDF {m}, Ghostscript {g} (#2247)");
        }
    }

    private static int Distance(SKColor a, SKColor b)
        => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { } }
        GC.SuppressFinalize(this);
    }
}
