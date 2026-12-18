using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2237: a <c>cm</c> operand beyond ±32767 is a legal real (ISO 32000-2
/// Annex C puts no such limit on reals). The renderer clamped every <c>cm</c>
/// component to ±32767, so an image placed by <c>18600 0 0 19725 0 -39452.8 cm</c>
/// inside a tall tiling cell (pdfjs 22060_A1_01_Plans) drew ~143 px too high
/// and its cell clip cut it short. The same clamp moved a plain page image.
/// The targets are MuPDF and Ghostscript, which must agree first.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class LargeCmOperandOracleTests : IDisposable
{
    private const int Dpi = 72;

    // MuPDF and Ghostscript put the tall cell's black-white edge 2 rows apart.
    private const int Tolerance = 3;
    private readonly List<string> _temp = new();

    public static TheoryData<string> Fixtures() => new() { "page-image", "tall-tiling-cell" };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void BlackRunsMatchMuPdfAndGhostscript(string fixture)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "ghostscript not installed");

        var bytes = Build(fixture);
        var path = Path.Combine(Path.GetTempPath(), $"excise-2237-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        using var gs = GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi);
        using var doc = PdfDocument.Open(bytes);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, AntiAlias = false, BackgroundColor = SKColors.White });
        mutool.Should().NotBeNull();
        gs.Should().NotBeNull();

        foreach (var x in Columns(fixture))
        {
            var m = BlackRun(mutool!, x);
            var g = BlackRun(gs!, x);
            var e = BlackRun(excise, x);
            m.Should().NotBeNull($"{fixture}: MuPDF draws black in column {x}");
            Close(m!.Value, g).Should().BeTrue(
                $"{fixture} column {x}: MuPDF {m} and Ghostscript {g} must agree before they are the target");
            Close(m.Value, e).Should().BeTrue(
                $"{fixture} column {x}: excise {e}, MuPDF {m}, Ghostscript {g} (#2237)");
        }
    }

    private static int[] Columns(string fixture) => fixture == "tall-tiling-cell" ? [100, 300] : [100];

    private static bool Close((int Top, int Bottom) target, (int Top, int Bottom)? actual)
        => actual is { } a
           && Math.Abs(a.Top - target.Top) <= Tolerance
           && Math.Abs(a.Bottom - target.Bottom) <= Tolerance;

    /// <summary>First and last dark row of the first dark run in column <paramref name="x"/>.</summary>
    private static (int Top, int Bottom)? BlackRun(SKBitmap bitmap, int x)
    {
        var top = -1;
        for (var y = 0; y < bitmap.Height; y++)
        {
            var dark = bitmap.GetPixel(x, y).Red < 128;
            if (dark && top < 0)
                top = y;
            else if (!dark && top >= 0)
                return (top, y - 1);
        }

        return top >= 0 ? (top, bitmap.Height - 1) : null;
    }

    private static byte[] Build(string fixture) => fixture switch
    {
        // A 1x1 black image; the second cm's f is beyond ±32767. In page space
        // it covers PDF y 50..150 of a 400 pt page: device rows 250..349.
        "page-image" => Assemble(
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 400] /Contents 4 0 R "
            + "/Resources << /XObject << /I 5 0 R >> >> >>",
            Stream("", "q 0.01 0 0 0.01 0 400 cm 10000 0 0 10000 5000 -35000 cm /I Do Q"),
            Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8",
                "\0")),

        // The shape of 22060_A1_01_Plans R21/R24: a 2x2 black/white checker
        // image in the lower half of a tall cell, under a 0.1 scale.
        "tall-tiling-cell" => Assemble(
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 1191] /Contents 4 0 R "
            + "/Resources << /Pattern << /P 5 0 R >> >> >>",
            Stream("", "q 0.1 0 0 0.1 0 0 cm /Pattern cs /P scn -2.14063 3489.52 3968.56 4208.57 re f Q"),
            Stream("/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 "
                + "/BBox [-18.6026 -3985 1878.86 39.4553] /Matrix [.213333 0 0 .213333 -.231058 1190.63] "
                + "/XStep 1897.47 /YStep 4024.46 /Resources << /XObject << /I 6 0 R >> >>",
                "0.1 0 0 0.1 0 0 cm q 0 -39455.5 18602.6 19727.8 re W n q 18600 0 0 19725 0 -39452.8 cm /I Do Q Q"),
            Stream("/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8",
                "\0\u00ff\u00ff\0")),

        _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
    };

    private static string Stream(string dictionaryEntries, string content)
        => $"<< {dictionaryEntries} /Length {content.Length} >>\nstream\n{content}\nendstream";

    private static byte[] Assemble(params string[] pageAndRest)
    {
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>" };
        objects.AddRange(pageAndRest);
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1)
          .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        // Latin-1 keeps each image sample one byte, so offsets stay byte offsets.
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { } }
        GC.SuppressFinalize(this);
    }
}
