using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// Non-embedded standard fonts, the way an older office PDF uses them: no <c>/Widths</c>, no font
/// program, <c>/WinAnsiEncoding</c> (#2196, found on producingoss.pdf by the #2189 perceptual scan).
/// mutool shares no code with excise. Its glyph outlines (Nimbus) are not the system Times, so the
/// tests compare what survives a font swap: word positions and how much ink a glyph carries.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class NonEmbeddedStandardFontOracleTests : IDisposable
{
    private const int Dpi = 150;
    private readonly List<string> _temp = new();
    private readonly List<SKBitmap> _bitmaps = new();
    private readonly ITestOutputHelper _out;

    public NonEmbeddedStandardFontOracleTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void TimesItalic_DrawsTheItalicF_NotAVerticalBar()
    {
        // The substitute's italic "f" overhangs its advance; squeezing it by its ink width pressed
        // it into a bar ("|or", "de|iciencies"). Glyph outlines differ between the system Times and
        // mutool's, so compare how much ink each draws, not pixel by pixel.
        // Before: excise drew 0.456 of mutool's ink. After: 0.996.
        var (excise, mutool) = RenderBoth("Times-Italic", "ff ff ff ff ff ff ff ff");
        var ratio = DarkPixels(excise) / (double)DarkPixels(mutool);
        _out.WriteLine($"ink excise/mutool = {ratio:F3}");
        ratio.Should().BeInRange(0.8, 1.25, "an italic f carries about as much ink as mutool's");
    }

    [Fact]
    public void TimesRoman_ApostropheAdvancesAsQuotesingle()
    {
        // Code 39 under WinAnsiEncoding is quotesingle (180), not quoteright (333): every
        // apostrophe left a gap ("don' t") and pushed the rest of the line right.
        // Before: 10 words (each split at its apostrophe), the last at 591 px against mutool's 486.
        var (excise, mutool) = RenderBoth("Times-Roman", "Don't it's we're they've isn't");
        var exciseWords = WordStarts(excise);
        var mutoolWords = WordStarts(mutool);
        _out.WriteLine($"excise words at [{string.Join(", ", exciseWords)}], mutool at [{string.Join(", ", mutoolWords)}]");
        // Apple's classic Times draws a narrow quotesingle, so its ink can leave a 6-column gap inside
        // a word that mutool's wider Nimbus glyph does not: an extra start is glyph shape, not advance.
        // The advance is what the bug moved, so every word mutool starts must start where it does.
        foreach (var start in mutoolWords)
            exciseWords.Should().Contain(x => Math.Abs(x - start) <= 3, $"a word starts where mutool puts it, at {start}");
        Math.Abs(exciseWords[^1] - mutoolWords[^1]).Should().BeLessThanOrEqualTo(3, "the last word is not pushed right by apostrophe gaps");
    }

    private (SKBitmap Excise, SKBitmap Mutool) RenderBoth(string baseFont, string text)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed.");
        var path = SaveTemp(OneLinePdf(baseFont, text));
        using var doc = PdfDocument.Open(path);
        using var excise = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        mutool.Should().NotBeNull();
        _bitmaps.Add(mutool!);
        var aligned = DifferentialMetrics.ResizeMatch(excise, mutool!.Width, mutool.Height);
        _bitmaps.Add(aligned);
        return (aligned, mutool);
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

    /// <summary>Left edges of runs of inked columns separated by at least 6 blank columns: the words.</summary>
    private static List<int> WordStarts(SKBitmap bmp)
    {
        var starts = new List<int>();
        var blank = int.MaxValue;
        for (var x = 0; x < bmp.Width; x++)
        {
            var inked = false;
            for (var y = 0; y < bmp.Height && !inked; y++)
                inked = IsDark(bmp.GetPixel(x, y));
            if (inked)
            {
                if (blank >= 6) starts.Add(x);
                blank = 0;
            }
            else if (blank != int.MaxValue) blank++;
        }
        return starts;
    }

    private static byte[] OneLinePdf(string baseFont, string text)
    {
        var content = $"BT /F1 24 Tf 10 30 Td ({text}) Tj ET";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 80] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /Font /Subtype /Type1 /BaseFont /{baseFont} /Encoding /WinAnsiEncoding >>",
        };
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    private string SaveTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-nonembedded-{Guid.NewGuid():N}.pdf");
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
