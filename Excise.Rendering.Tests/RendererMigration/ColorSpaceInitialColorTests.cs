using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// #2433: ISO 32000-2 §8.6.8 has <c>cs</c>/<c>CS</c> select the space's initial colour too, so
/// a colour set before them does not survive. Each fixture sets red first and then selects a
/// space without giving it a colour (CLAUDE.md rule 7). MuPDF is the oracle; the expected
/// colours are the spec's: black for the device families, a full tint for Separation, palette
/// entry 0 for Indexed and component 0 for Lab.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class ColorSpaceInitialColorTests : IDisposable
{
    private readonly List<string> _temp = [];

    // Each page declares only the space it selects: once a page declares a spot colour, MuPDF
    // shows all of it through a CMYK simulation. For the same reason the spot's alternate is
    // DeviceGray, whose full tint stays black.
    private static readonly (string Name, string Definition)[] Spaces =
    [
        ("/Sep", "[/Separation /Spot /DeviceGray << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >>]"),
        ("/Idx", "[/Indexed /DeviceRGB 1 <00ff00ff0000>]"),
        ("/LabS", "[/Lab << /WhitePoint [0.9505 1 1.089] /Range [-100 100 -100 100] >>]"),
    ];

    private static string Resources(string content) =>
        "/ColorSpace << " + string.Concat(Spaces
            .Where(s => content.Contains(s.Name + " ", StringComparison.Ordinal))
            .Select(s => $"{s.Name} {s.Definition} ")) + ">>";

    public static TheoryData<string, string, byte, byte, byte> Fixtures() => new()
    {
        { "DeviceGray fill", "1 0 0 rg /DeviceGray cs 50 50 100 100 re f", 0, 0, 0 },
        { "DeviceRGB fill", "1 0 0 rg /DeviceRGB cs 50 50 100 100 re f", 0, 0, 0 },
        { "DeviceCMYK fill", "1 0 0 rg /DeviceCMYK cs 50 50 100 100 re f", 0, 0, 0 },
        { "Separation fill", "1 0 0 rg /Sep cs 50 50 100 100 re f", 0, 0, 0 },
        { "Indexed fill", "1 0 0 rg /Idx cs 50 50 100 100 re f", 0, 255, 0 },
        { "Lab fill", "1 0 0 rg /LabS cs 50 50 100 100 re f", 0, 0, 0 },
        { "DeviceRGB stroke", "1 0 0 RG /DeviceRGB CS 20 w 50 100 m 150 100 l S", 0, 0, 0 },
        { "Separation stroke", "1 0 0 RG /Sep CS 20 w 50 100 m 150 100 l S", 0, 0, 0 },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void SelectingASpace_SelectsItsInitialColour(string fixture, string content, byte r, byte g, byte b)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = Page(content, Resources(content));
        var path = Path.Combine(Path.GetTempPath(), $"excise-2433-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, 72);
        using var excise = Render(bytes);
        mutool.Should().NotBeNull();

        var expected = new SKColor(r, g, b);
        Near(mutool!.GetPixel(100, 100), expected).Should().BeTrue($"{fixture}: MuPDF paints {expected}, found {mutool.GetPixel(100, 100)}");
        Near(excise.GetPixel(100, 100), expected).Should().BeTrue($"{fixture}: excise paints {excise.GetPixel(100, 100)}, MuPDF {expected} (#2433)");
    }

    // Wide enough for excise's ICC-managed DeviceCMYK black (#231f20) against MuPDF's naive
    // #000000, far too narrow for the red the stale colour would paint.
    private static bool Near(SKColor actual, SKColor expected) =>
        Math.Abs(actual.Red - expected.Red) <= 40
        && Math.Abs(actual.Green - expected.Green) <= 40
        && Math.Abs(actual.Blue - expected.Blue) <= 40;

    public void Dispose()
    {
        foreach (var path in _temp)
        {
            try { File.Delete(path); }
            catch (IOException) { }
        }
    }
}
