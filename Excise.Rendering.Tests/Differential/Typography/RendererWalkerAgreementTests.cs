using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Typography;

/// <summary>
/// #2125: places where <see cref="SkiaRenderer"/>'s own operator execution drew
/// something other than what <c>ContentStreamWalker</c> locates for redaction.
/// Each case is pinned against mutool (and pdftocairo where it agrees), never
/// against the walker: a renderer-versus-walker check cannot see a defect both share.
/// </summary>
[Trait("Kind", "Oracle")]
public class RendererWalkerAgreementTests : IDisposable
{
    private const int Dpi = 72;

    private readonly List<string> _temp = new();

    /// <summary>
    /// <c>(MMMMMMMM) (i) Tj</c>: a show with a stray string before its own. The
    /// renderer read operands from the front and drew the eight M's; the walker,
    /// mutool and poppler take the last string (§7.8.2) and draw one narrow "i".
    /// The page showed text redaction cannot find and hid the text it locates.
    /// </summary>
    [Fact]
    public void TextShow_DrawsTheLastStringOperand_AsIndependentRenderersDo()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");

        var path = WriteTemp(Fixture("BT /F1 24 Tf 20 150 Td (MMMMMMMM) (i) Tj ET"));

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        using var cairo = PdftocairoReferenceRenderer.RenderPage(path, 1, Dpi);
        InkBounds(mutool!)!.Value.Width.Should().BeLessThan(15, "mutool draws the one narrow i");
        InkBounds(cairo!)!.Value.Width.Should().BeLessThan(15, "so does poppler");

        using var excise = RenderWithExcise(path);
        var box = InkBounds(excise);
        box.Should().NotBeNull();
        box!.Value.Width.Should().BeLessThan(15, "the eight M's (~160 px) are not the executed operand");
        box.Value.Left.Should().BeCloseTo(InkBounds(mutool!)!.Value.Left, 2);
    }

    /// <summary>
    /// <c>(MMMM) "</c>: a <c>"</c> with only its string. The walker and mutool read
    /// the missing <c>aw</c>/<c>ac</c> as 0 and draw the line (#2254); the renderer
    /// required all three operands and drew nothing. Poppler rejects the operator,
    /// so mutool is the one oracle here.
    /// </summary>
    [Fact]
    public void ShortQuoteOperator_DrawsItsString_AsMutoolDoes()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var path = WriteTemp(Fixture("BT /F1 24 Tf 20 150 Td 0 TL (MMMM) \" ET"));

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        var expected = InkBounds(mutool!);
        expected.Should().NotBeNull("mutool draws the string");

        using var excise = RenderWithExcise(path);
        var box = InkBounds(excise);
        box.Should().NotBeNull("the string is drawn, as the walker locates it");
        box!.Value.Left.Should().BeCloseTo(expected!.Value.Left, 2);
        box.Value.Top.Should().BeCloseTo(expected.Value.Top, 3);
    }

    /// <summary>
    /// <c>Td (B) Tj</c> after an <c>ET</c>, with no <c>BT</c>. Only BT resets the
    /// text and line matrices (§9.4.1), so the walker, mutool and poppler step
    /// from the line matrix the last text object left and draw B 40 pt below A.
    /// The renderer's implicit text object (#1382) reset them and drew B off the page.
    /// </summary>
    [Fact]
    public void TextAfterET_WithoutBT_KeepsTheLineMatrix_AsIndependentRenderersDo()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");

        var path = WriteTemp(Fixture("BT /F1 24 Tf 1 0 0 1 100 120 Tm (A) Tj ET\n0 -40 Td (B) Tj"));

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        using var cairo = PdftocairoReferenceRenderer.RenderPage(path, 1, Dpi);
        // Device rows 100..200 hold only B (A's baseline is at row 80).
        var mutoolB = InkBounds(mutool!, top: 90);
        mutoolB.Should().NotBeNull("mutool draws B below A");
        InkBounds(cairo!, top: 90).Should().NotBeNull("so does poppler");
        InkBounds(cairo!, top: 90)!.Value.Left.Should().BeCloseTo(mutoolB!.Value.Left, 2);

        using var excise = RenderWithExcise(path);
        var box = InkBounds(excise, top: 90);
        box.Should().NotBeNull("B is drawn where the line matrix puts it");
        box!.Value.Left.Should().BeCloseTo(mutoolB.Value.Left, 2);
        box.Value.Bottom.Should().BeCloseTo(mutoolB.Value.Bottom, 3);
    }

    /// <summary>
    /// <c>4 Ts</c> under <c>10 0 0 10 … Tm</c>. The rise is in the text rendering
    /// matrix (§9.4.4), so Tm scales it: 40 pt, as the walker, mutool and poppler
    /// place it. The renderer added Ts to the pen in user space and raised the
    /// run 4 pt.
    /// </summary>
    [Fact]
    public void TextRise_IsScaledByTheTextMatrix_AsIndependentRenderersDo()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");

        // Base sits on y=60 (device row 140); a 40 pt rise puts the raised run's
        // ink entirely above device row 110, a 4 pt one does not.
        var path = WriteTemp(Fixture("BT /F1 2 Tf 10 0 0 10 20 60 Tm 4 Ts (MM) Tj ET"));

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        using var cairo = PdftocairoReferenceRenderer.RenderPage(path, 1, Dpi);
        var expected = InkBounds(mutool!);
        expected.Should().NotBeNull();
        expected!.Value.Bottom.Should().BeLessThan(110, "mutool raises the run 40 pt");
        InkBounds(cairo!)!.Value.Bottom.Should().BeCloseTo(expected.Value.Bottom, 2, "poppler agrees");

        using var excise = RenderWithExcise(path);
        var box = InkBounds(excise);
        box.Should().NotBeNull();
        box!.Value.Bottom.Should().BeCloseTo(expected.Value.Bottom, 2);
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static byte[] Fixture(string content)
    {
        var objects = new List<string>
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 200] >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 5 0 R "
                + "/Resources << /Font << /F1 4 0 R >> >> >>\nendobj\n",
            "4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
            $"5 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n",
        };
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var o in objects) { offsets.Add(sb.Length); sb.Append(o); }
        int xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1)
          .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static SKBitmap RenderWithExcise(string path)
    {
        using var doc = PdfDocument.Open(path);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, AntiAlias = false, BackgroundColor = SKColors.White });
    }

    private static SKRectI? InkBounds(SKBitmap bmp, int top = 0)
    {
        int minX = bmp.Width, minY = bmp.Height, maxX = -1, maxY = -1;
        for (int y = Math.Max(0, top); y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.Red < 240 || c.Green < 240 || c.Blue < 240)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        return maxX < 0 ? null : new SKRectI(minX, minY, maxX + 1, maxY + 1);
    }

    private string WriteTemp(byte[] bytes)
    {
        var p = Path.Combine(Path.GetTempPath(), $"excise-2125-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(p, bytes);
        _temp.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { } }
        GC.SuppressFinalize(this);
    }
}
