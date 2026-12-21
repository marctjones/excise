using AwesomeAssertions;
using Excise.ReferenceTools;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// #2386 step 6g: ISO 32000-2 §8.5.4 has <c>W</c>/<c>W*</c> intersect the clipping path with
/// the current path AFTER the painting operator that ends it, so a stroke is not clipped by the
/// path it strokes. The renderer used to clip at the <c>W</c>, cutting the outer half of the
/// stroke. MuPDF is the oracle.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class ClipAfterPaintTests : IDisposable
{
    private readonly List<string> _temp = [];

    public static TheoryData<string, string> Fixtures() => new()
    {
        { "W S", "1 0 0 RG 20 w 50 50 100 100 re W S" },
        { "W* B", "1 0 0 RG 0 0 1 rg 20 w 50 50 100 100 re W* B" },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void TheStroke_IsNotClippedByThePathItStrokes(string fixture, string content)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = Page(content);
        var path = Path.Combine(Path.GetTempPath(), $"excise-6g-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, 72);
        using var excise = Render(bytes);
        mutool.Should().NotBeNull();

        // The stroke's outer half: x 42 lies outside the 50..150 square, inside the 20 pt stroke.
        // Image rows run top-down: y 100 in PDF is row 100 on this 200 pt page.
        Ink.IsRed(mutool!.GetPixel(42, 100)).Should().BeTrue($"{fixture}: MuPDF paints the outer half");
        Ink.IsRed(excise.GetPixel(42, 100)).Should().BeTrue($"{fixture}: excise paints {excise.GetPixel(42, 100)}, MuPDF red");

        // And the clip holds for what follows: nothing outside the square afterwards.
        var after = Page(content + " 0 1 0 rg 0 0 200 200 re f");
        using var clipped = Render(after);
        Ink.IsGreen(clipped.GetPixel(42, 100)).Should().BeFalse("the clip applies once the stroke is painted");
        Ink.IsGreen(clipped.GetPixel(100, 100)).Should().BeTrue();
    }

    public void Dispose()
    {
        foreach (var path in _temp)
        {
            try { File.Delete(path); }
            catch (IOException) { }
        }
    }
}
