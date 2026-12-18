using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// PDF functions that evaluated to black (#2239, #2238), and what the renderer does
/// with a function that really cannot be evaluated. Expected pixels are what mutool
/// 1.26 and Ghostscript 10 draw for the same files at 72 dpi (probes in the
/// #2239 / #2238 issues), never excise's own output.
/// </summary>
[Trait("Kind", "Unit")]
public sealed class FunctionEvaluationRenderTests
{
    private const string AcrobatYellowBlack =
        "{0 0 0 0 6 4 roll 1 index 5 -1 roll add 4 1 roll 0 index 4 -1 roll add 3 1 roll pop pop " +
        "dup 1 gt {pop 1} if 4 1 roll dup 1 gt {pop 1} if 4 1 roll dup 1 gt {pop 1} if 4 1 roll " +
        "dup 1 gt {pop 1} if 4 1 roll}";

    private const string DeviceNYellowBlack = "[ /DeviceN [ /Yellow /Black ] /DeviceCMYK 6 0 R ]";

    /// <summary>
    /// #2239 minimal repro (safedocs 0082167.pdf p1 sidebar): Acrobat's Type 4
    /// process tint transform. Both squares drew (0,0,0) before the fix.
    /// mutool / Ghostscript: tint 0.02/0.09 = (232,233,229) / (233,233,230);
    /// tint 0/1 = (34,31,31) / (35,31,32).
    /// </summary>
    [Fact]
    public void DeviceN_AcrobatProcessTintTransform_DrawsTheTintNotBlack()
    {
        var pdf = TwoSquares(DeviceNYellowBlack, Calculator("0 1 0 1", "0 1 0 1 0 1 0 1", AcrobatYellowBlack),
            "0.02 0.09", "0 1");

        using var bitmap = Render(pdf);

        AssertBetween(bitmap.GetPixel(25, 25), (232, 233, 229), (233, 233, 230));
        AssertBetween(bitmap.GetPixel(75, 25), (34, 31, 31), (35, 31, 32));
    }

    /// <summary>
    /// A tint transform no reference can evaluate (unknown operator): Ghostscript and
    /// pdftoppm ignore the <c>cs</c>/<c>scn</c> and fill with the previous colour,
    /// red here, over the blue page. Before, excise drew black (DeviceN) or a grey
    /// read from the tint (Separation).
    /// </summary>
    [Theory]
    [InlineData(DeviceNYellowBlack, "0 1 0 1", "0 1 0 1 0 1 0 1", "0.02 0.09")]
    [InlineData("[ /Separation /Spot /DeviceRGB 6 0 R ]", "0 1", "0 1 0 1 0 1", "0.2")]
    public void UnusableTintTransform_KeepsThePreviousColour(string colorSpace, string domain, string range, string tint)
    {
        var pdf = TwoSquares(colorSpace, Calculator(domain, range, "{ foo 0 0 0 }"), tint, tint);

        using var bitmap = Render(pdf);

        AssertBetween(bitmap.GetPixel(25, 25), (255, 0, 0), (255, 0, 0));
    }

    /// <summary>
    /// A shading whose function cannot be evaluated is not painted, through
    /// <c>sh</c> or as a shading-pattern fill: mutool, Ghostscript and pdftoppm all
    /// leave the green underneath (probes sh_unknownop, sh_type99, pat_unknownop).
    /// Before, excise painted it black.
    /// </summary>
    [Theory]
    [InlineData("calc", false)]
    [InlineData("type99", false)]
    [InlineData("calc", true)]
    public void UnusableShadingFunction_PaintsNothing(string kind, bool asPattern)
    {
        var function = kind == "calc"
            ? Calculator("0 1", "0 1 0 1 0 1", "{ foo dup dup }")
            : Ascii("<< /FunctionType 99 /Domain [0 1] >>");
        var pdf = Pdf(
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] " +
            "/Resources << /Shading << /Sh 5 0 R >> /Pattern << /P0 7 0 R >> >> /Contents 4 0 R >>",
            asPattern
                ? "0 1 0 rg 0 0 100 50 re f 1 0 0 rg /Pattern cs /P0 scn 10 10 80 30 re f"
                : "0 1 0 rg 0 0 100 50 re f q 10 10 80 30 re W n /Sh sh Q",
            Ascii("<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [10 0 90 0] /Function 6 0 R >>"),
            function,
            Ascii("<< /PatternType 2 /Shading 5 0 R >>"));

        using var bitmap = Render(pdf);

        foreach (var x in new[] { 25, 50, 75 })
            AssertBetween(bitmap.GetPixel(x, 25), (0, 255, 0), (0, 255, 0));
    }

    /// <summary>
    /// #2238 repro (pdf.js issue17069 DRAFT stamp): a stitched axial shading whose
    /// /Functions, /Bounds and /Encode are indirect. mutool, Ghostscript and
    /// pdftocairo draw (238,0,16) / (126,0,128) / (15,0,239) for both the direct and
    /// the indirect file; excise drew (0,0,0) for the indirect one.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StitchedShading_IndirectArrays_DrawTheGradient(bool indirect)
    {
        const string sub = "<< /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>";
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Shading << /Sh 5 0 R >> >> /Contents 4 0 R >>"),
            Stream("<< >>", Ascii("q 20 20 160 60 re W n /Sh sh Q")),
            Ascii("<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [20 0 180 0] /Extend [true true] /Function 6 0 R >>"),
        };
        if (indirect)
        {
            objects.Add(Ascii("<< /FunctionType 3 /Domain [0 1] /Functions 7 0 R /Bounds 8 0 R /Encode 9 0 R >>"));
            objects.Add(Ascii("[ 10 0 R ]"));
            objects.Add(Ascii("[ ]"));
            objects.Add(Ascii("[ 0 1 ]"));
            objects.Add(Ascii(sub));
        }
        else
        {
            objects.Add(Ascii($"<< /FunctionType 3 /Domain [0 1] /Functions [ {sub} ] /Bounds [ ] /Encode [ 0 1 ] >>"));
        }

        using var bitmap = Render(Assemble(objects));

        AssertNear(bitmap.GetPixel(30, 50), (238, 0, 16));
        AssertNear(bitmap.GetPixel(100, 50), (126, 0, 128));
        AssertNear(bitmap.GetPixel(170, 50), (15, 0, 239));
    }

    /// <summary>
    /// #2238 through the colour-space path: a Separation tint transform whose /C1 is
    /// an indirect array. Tint 1 is C1 = (1, 0, 0) by §7.10.3: Ghostscript and
    /// pdftoppm draw (255,0,0) (mutool, colour-managed, 237,30,36). The colour space
    /// evaluated its tint transform without the document's resolver.
    /// </summary>
    [Fact]
    public void SeparationTintTransform_IndirectArray_Resolves()
    {
        var pdf = Pdf(
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /Resources << /ColorSpace << /CS0 5 0 R >> >> /Contents 4 0 R >>",
            "/CS0 cs 1 scn 10 10 30 30 re f",
            Ascii("[ /Separation /Spot /DeviceRGB 6 0 R ]"),
            Ascii("<< /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 7 0 R /N 1 >>"),
            Ascii("[ 1 0 0 ]"));

        using var bitmap = Render(pdf);

        AssertNear(bitmap.GetPixel(25, 25), (255, 0, 0));
    }

    // ---- fixtures ---------------------------------------------------------

    /// <summary>Blue page, red fill colour, then two squares in <paramref name="colorSpace"/>.</summary>
    private static byte[] TwoSquares(string colorSpace, byte[] function, string left, string right)
        => Pdf(
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /Resources << /ColorSpace << /CS0 5 0 R >> >> /Contents 4 0 R >>",
            $"0 0 1 rg 0 0 100 50 re f 1 0 0 rg /CS0 cs {left} scn 10 10 30 30 re f /CS0 cs {right} scn 60 10 30 30 re f",
            Ascii(colorSpace),
            function);

    private static byte[] Calculator(string domain, string range, string program)
    {
        var body = Ascii(program);
        return Stream($"<< /FunctionType 4 /Domain [{domain}] /Range [{range}] >>", body);
    }

    private static byte[] Pdf(string page, string content, params byte[][] rest)
    {
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii(page),
            Stream("<< >>", Ascii(content)),
        };
        objects.AddRange(rest);
        return Assemble(objects);
    }

    private static byte[] Assemble(List<byte[]> objects)
    {
        using var output = new MemoryStream();
        output.Write(Ascii("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            output.Write(Ascii($"{i + 1} 0 obj\n"));
            output.Write(objects[i]);
            output.Write(Ascii("\nendobj\n"));
        }

        var xref = output.Position;
        output.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
            output.Write(Ascii($"{offset:D10} 00000 n \n"));
        output.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();
    }

    private static byte[] Stream(string dictionary, byte[] data)
        => [.. Ascii(dictionary.Replace(">>", $" /Length {data.Length} >>") + "\nstream\n"), .. data, .. Ascii("\nendstream")];

    private static SKBitmap Render(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });
    }

    private const int Tolerance = 6;

    /// <summary>Each channel within the two references' span, widened by <see cref="Tolerance"/>.</summary>
    private static void AssertBetween(SKColor actual, (int R, int G, int B) a, (int R, int G, int B) b)
    {
        Channel(actual.Red, a.R, b.R, "red");
        Channel(actual.Green, a.G, b.G, "green");
        Channel(actual.Blue, a.B, b.B, "blue");

        void Channel(byte value, int x, int y, string name)
            => ((int)value).Should().BeInRange(Math.Min(x, y) - Tolerance, Math.Max(x, y) + Tolerance,
                $"{name} of {actual} against the references {a} / {b}");
    }

    private static void AssertNear(SKColor actual, (int R, int G, int B) expected)
        => AssertBetween(actual, expected, expected);

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}
