using System.Text;
using Excise.Core.Document;
using SkiaSharp;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2247 fixtures: §8.7.2 pattern space. A pattern's <c>/Matrix</c> maps to the
/// default space of the pattern's parent content stream: page space on the
/// page, the form space as painted inside a form (including a soft mask's
/// <c>/G</c>, which is drawn in the user space in force at <c>gs</c>,
/// §11.6.5.1). Each fixture places an axial DeviceGray shading (white to black,
/// both ends extended) so that, in the right space, it runs from PDF y 20
/// (white) to y 80 (black). In page space the same pattern lands off the page
/// and the extended end colour fills everything. 200x100 pt pages at 72 dpi,
/// so a device pixel is (x, 100 - PDF y).
/// </summary>
public static class PatternSpaceFixtures
{
    public const int Dpi = 72;

    /// <summary>Top (PDF y 100), middle (y 60) and bottom (y 20) of the gradient's column.</summary>
    public static readonly SKPointI[] Column = [new(100, 0), new(100, 40), new(100, 80)];

    /// <summary>In the two tiling fixture's cells: the black lower-left square and the white lower-right one.</summary>
    public static readonly SKPointI[] TilingCells = [new(25, 95), new(75, 95), new(100, 0)];

    /// <summary>The axial pattern in a space scaled by 10 relative to the page.</summary>
    private const string ScaledAxial =
        "<< /Type /Pattern /PatternType 2 /Matrix [0 600 600 0 1000 200] /Shading << /ShadingType 2 "
        + "/ColorSpace /DeviceGray /Coords [0 0 1 0] /Extend [true true] "
        + "/Function << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >> >> >>";

    /// <summary>The same axial pattern in page space.</summary>
    private const string PageAxial =
        "<< /Type /Pattern /PatternType 2 /Matrix [0 60 60 0 100 20] /Shading << /ShadingType 2 "
        + "/ColorSpace /DeviceGray /Coords [0 0 1 0] /Extend [true true] "
        + "/Function << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >> >> >>";

    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";

    private static string Page(string resources)
        => "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << " + resources + " >> >>";

    private const string FillScaledRect = "/Pattern cs /P scn 0 0 2000 1000 re f";

    public static byte[] Build(string fixture) => fixture switch
    {
        // A plain form under a scaling cm.
        "form-under-cm" => Assemble(
            Page("/XObject << /F 5 0 R >>"),
            Stream("", "q 0.1 0 0 0.1 0 0 cm /F Do Q"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 2000 1000] /Resources << /Pattern << /P 6 0 R >> >>", FillScaledRect),
            ScaledAxial),
        // A cm INSIDE the form that does not commute with the outer one: the
        // pattern stays in the form space, not the space of the fill.
        "form-cm-inside" => Assemble(
            Page("/XObject << /F 5 0 R >>"),
            Stream("", "q 0.1 0 0 0.1 0 0 cm /F Do Q"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 2000 1000] /Resources << /Pattern << /P 6 0 R >> >>",
                "q 0.5 0 0 2 100 50 cm /Pattern cs /P scn -200 -25 4000 500 re f Q"),
            ScaledAxial),
        // A shading pattern used inside a tiling pattern's cell: it maps to the
        // cell's pattern space (one 100 pt cell here, so the column is the same).
        "pattern-in-tiling-cell" => Assemble(
            Page("/Pattern << /P 5 0 R >>"),
            Stream("", "q 0.1 0 0 0.1 0 0 cm " + FillScaledRect + " Q"),
            Stream("/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /Matrix [0.1 0 0 0.1 0 0] "
                + "/BBox [0 0 1000 1000] /XStep 1000 /YStep 1000 /Resources << /Pattern << /Q 6 0 R >> >>",
                "/Pattern cs /Q scn 0 0 1000 1000 re f"),
            "<< /Type /Pattern /PatternType 2 /Matrix [0 600 600 0 0 200] /Shading << /ShadingType 2 "
                + "/ColorSpace /DeviceGray /Coords [0 0 1 0] /Extend [true true] "
                + "/Function << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >> >> >>"),
        // The same scale from the form's own /Matrix.
        "form-matrix" => Assemble(
            Page("/XObject << /F 5 0 R >>"),
            Stream("", "/F Do"),
            Stream("/Type /XObject /Subtype /Form /Matrix [0.1 0 0 0.1 0 0] /BBox [0 0 2000 1000] "
                + "/Resources << /Pattern << /P 6 0 R >> >>", FillScaledRect),
            ScaledAxial),
        // A tiling pattern (1000-unit cells, black lower-left quarter) in a form under a scaling cm.
        "form-tiling" => Assemble(
            Page("/XObject << /F 5 0 R >>"),
            Stream("", "q 0.1 0 0 0.1 0 0 cm /F Do Q"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 2000 1000] /Resources << /Pattern << /P 6 0 R >> >>", FillScaledRect),
            Stream("/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1000 1000] "
                + "/XStep 1000 /YStep 1000 /Resources << >>", "0 g 0 0 500 500 re f")),
        // Guard: on the page, a cm does not move pattern space.
        "page-under-cm" => Assemble(
            Page("/Pattern << /P 5 0 R >>"),
            Stream("", "q 0.1 0 0 0.1 0 0 cm " + FillScaledRect + " Q"),
            PageAxial),
        // #2247's repro: the soft mask is set under the cm, and its group paints the pattern.
        "mask-under-cm" => MaskFixture(
            "q 0.1 0 0 0.1 0 0 cm /M gs 0.5 0.3 0 rg 0 0 2000 1000 re f Q",
            "/BBox [0 0 2000 1000]", FillScaledRect, ScaledAxial),
        // The mask is set in page space and the cm comes after the gs: the
        // mask group stays in gs-time (page) space.
        "mask-cm-after-gs" => MaskFixture(
            "q /M gs 0.1 0 0 0.1 0 0 cm 0.5 0.3 0 rg 0 0 2000 1000 re f Q",
            "/BBox [0 0 200 100]", "/Pattern cs /P scn 0 0 200 100 re f", PageAxial),
        // The scale from the mask group's own /Matrix.
        "mask-group-matrix" => MaskFixture(
            "q /M gs 0.5 0.3 0 rg 0 0 200 100 re f Q",
            "/Matrix [0.1 0 0 0.1 0 0] /BBox [0 0 2000 1000]", FillScaledRect, ScaledAxial),
        _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
    };

    public static SKPointI[] Points(string fixture) => fixture == "form-tiling" ? TilingCells : Column;

    private static byte[] MaskFixture(string content, string groupGeometry, string groupContent, string pattern) => Assemble(
        Page("/ExtGState << /M 5 0 R >>"),
        Stream("", content),
        "<< /Type /ExtGState /SMask << /Type /Mask /S /Luminosity /G 6 0 R >> >>",
        Stream("/Type /XObject /Subtype /Form " + groupGeometry
            + " /Group << /S /Transparency /CS /DeviceGray >> /Resources << /Pattern << /P 7 0 R >> >>", groupContent),
        pattern);

    public static SKBitmap RenderWithExcise(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, AntiAlias = false, BackgroundColor = SKColors.White });
    }

    private static string Stream(string dictionaryEntries, string content)
        => $"<< {dictionaryEntries} /Length {content.Length} >>\nstream\n{content}\nendstream";

    private static byte[] Assemble(params string[] pageAndRest)
    {
        var objects = new List<string> { Catalog, Pages };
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
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
