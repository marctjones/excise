using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.Rendering.Fonts;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// #2241: a non-embedded TrueType font whose family no system has (an invented name, so no
/// machine can match it) is drawn in a substitute picked from its descriptor and name, with
/// each glyph fitted to the PDF's /Widths. Found on govdocs1/000270.pdf, whose Verdana and
/// Tahoma,Bold were drawn in a narrow regular sans at Verdana's wide advances ("GAI N Report").
/// The fonts here carry that file's Verdana /Widths; the descriptor rules are unit-tested in
/// <see cref="SubstituteFontTraitsTests"/>.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class NonEmbeddedSubstituteFontTests : IDisposable
{
    private const int Dpi = 150;

    private readonly List<string> _temp = new();
    private readonly List<SKBitmap> _bitmaps = new();
    private readonly ITestOutputHelper _out;

    public NonEmbeddedSubstituteFontTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void WideFont_GlyphsFillTheirWidths_NoGapsInsideWords()
    {
        // mutool scales each substitute glyph to its /Widths entry, so the words are set tight.
        // A glyph drawn at its natural, narrower width leaves blank columns between letters:
        // the share of inked columns along the line is the measure.
        // Before: excise inked 0.88 of mutool's columns. After: 1.03.
        var (excise, mutool) = RenderBoth("Zqxwvut", 32, "", "Illuminating minimum limits");
        var ratio = InkedColumns(excise) / (double)InkedColumns(mutool);
        _out.WriteLine($"inked columns excise/mutool = {ratio:F3}");
        ratio.Should().BeInRange(0.9, 1.1, "each glyph fills the width the PDF gives it, as in mutool");
    }

    [Theory]
    [InlineData("Zqxwvut,Bold", 32, "", "the ,Bold style suffix (ISO 32000-2 §9.6.3; mutool)")]
    [InlineData("Zqxwvut", 32 | (1 << 18), "", "ForceBold, flag bit 19 (mutool)")]
    [InlineData("Zqxwvut", 32, "/FontWeight 700", "FontWeight 700, which \"shall indicate bold\" (§9.8.1)")]
    public void BoldDescriptor_DrawsABoldSubstitute(string baseFont, int flags, string extra, string because)
    {
        // Bold is measured against the same text in the regular font, rendered by excise and by
        // mutool; mutool's ratio for the name suffix and ForceBold is the reference.
        // Before: excise drew FontWeight 700 and ForceBold at the regular weight (ratio 1.00).
        const string text = "Illuminating minimum limits";
        var (regular, mutoolRegular) = RenderBoth("Zqxwvut", 32, "", text);
        var (bold, _) = RenderBoth(baseFont, flags, extra, text);
        var exciseRatio = DarkPixels(bold) / (double)DarkPixels(regular);
        var (mutoolBold, _) = (RenderMutool("Zqxwvut,Bold", 32, "", text), 0);
        var mutoolRatio = DarkPixels(mutoolBold) / (double)DarkPixels(mutoolRegular);
        _out.WriteLine($"bold/regular ink: excise {exciseRatio:F2}, mutool (,Bold) {mutoolRatio:F2}");
        exciseRatio.Should().BeGreaterThan(1 + (mutoolRatio - 1) * 0.6, because);
    }

    private (SKBitmap Excise, SKBitmap Mutool) RenderBoth(string baseFont, int flags, string extra, string text)
    {
        var path = SaveTemp(SubstituteFontFixture.OneLinePdf(baseFont, flags, extra, text));
        var mutool = RenderMutool(path);
        using var doc = PdfDocument.Open(path);
        using var excise = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        var aligned = DifferentialMetrics.ResizeMatch(excise, mutool.Width, mutool.Height);
        _bitmaps.Add(aligned);
        return (aligned, mutool);
    }

    private SKBitmap RenderMutool(string baseFont, int flags, string extra, string text)
        => RenderMutool(SaveTemp(SubstituteFontFixture.OneLinePdf(baseFont, flags, extra, text)));

    private SKBitmap RenderMutool(string path)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed.");
        var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        mutool.Should().NotBeNull();
        _bitmaps.Add(mutool!);
        return mutool!;
    }

    private static bool IsDark(SKColor c) => Math.Min(c.Red, Math.Min(c.Green, c.Blue)) < 128;

    private static long DarkPixels(SKBitmap bmp)
    {
        long n = 0;
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
                if (IsDark(bmp.GetPixel(x, y))) n++;
        return n;
    }

    private static int InkedColumns(SKBitmap bmp)
    {
        var n = 0;
        for (var x = 0; x < bmp.Width; x++)
        {
            for (var y = 0; y < bmp.Height; y++)
            {
                if (!IsDark(bmp.GetPixel(x, y))) continue;
                n++;
                break;
            }
        }
        return n;
    }

    private string SaveTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-substitute-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var bmp in _bitmaps) bmp.Dispose();
        foreach (var path in _temp)
        {
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }
}
