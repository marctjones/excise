using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Rendering;
using Excise.TestSupport.Fonts;
using SkiaSharp;
using Xunit;
using Excise.Formats.Ofd;

namespace Excise.Formats.Tests.Ofd;

/// <summary>
/// What pages look like. No other OFD reader is at hand to compare with, so the pixels are compared with
/// what the standard says. A page is 100 by 100 millimetres and is drawn at about 4 pixels for each.
/// </summary>
public sealed class OfdDrawingTests
{
    private const int Dpi = 102;

    private const string Red = "<ofd:FillColor Value=\"255 0 0\"/>", Blue = "<ofd:FillColor Value=\"0 0 255\"/>";
    private const string Square = "<ofd:AbbreviatedData>M 0 0 L 20 0 L 20 20 L 0 20 C</ofd:AbbreviatedData>";

    private static string Shape(string box, string inside, string more = "") =>
        $"<ofd:PathObject ID=\"20\" Boundary=\"{box}\" Fill=\"true\" Stroke=\"false\" {more}>{inside}</ofd:PathObject>";

    private static SKBitmap Draw(OfdFile file, int page = 1)
    {
        using var document = file.ToPdf();
        return new SkiaRenderer().RenderPage(document.GetPage(page), new RenderOptions { Dpi = Dpi });
    }

    /// <summary>The pixel at a place in millimetres.</summary>
    private static void ShouldBe(SKBitmap page, double x, double y, int red, int green, int blue, string because = "")
    {
        var color = page.GetPixel((int)(x * Dpi / 25.4), (int)(y * Dpi / 25.4));
        (Math.Abs(color.Red - red) <= 6 && Math.Abs(color.Green - green) <= 6 && Math.Abs(color.Blue - blue) <= 6)
            .Should().BeTrue($"at {x}, {y} the colour is {color} and not {red}, {green}, {blue} {because}");
    }

    private static void ShouldBeBlank(SKBitmap page, double x, double y) => ShouldBe(page, x, y, 255, 255, 255);

    [Fact]
    public void AShape_StandsInItsBox_AndIsCutByIt()
    {
        using var file = new OfdFile().Page(
            Shape("10 10 20 20", Red + Square)
            + Shape("50 10 10 20", Blue + Square)
            + Shape("10 50 40 40", Red + Square, "CTM=\"2 0 0 2 0 0\""));
        using var page = Draw(file);

        page.Width.Should().BeInRange(401, 402);
        ShouldBe(page, 11, 11, 255, 0, 0);
        ShouldBe(page, 29, 29, 255, 0, 0);
        ShouldBeBlank(page, 31, 20);
        ShouldBe(page, 59, 20, 0, 0, 255);
        ShouldBeBlank(page, 61, 20);
        ShouldBe(page, 48, 88, 255, 0, 0, "after its transform");
    }

    [Theory]
    [InlineData("Value=\"#80 0 #ff\"", 128, 0, 255)]
    [InlineData("Value=\"#8000FF\"", 128, 0, 255)]
    [InlineData("ColorSpace=\"31\" Value=\"128\"", 128, 128, 128)]
    [InlineData("ColorSpace=\"32\" Index=\"1\"", 0, 255, 0)]
    [InlineData("Value=\"255 0 0\" Alpha=\"128\"", 255, 127, 127)]
    public void AColour_IsRead(string color, int red, int green, int blue)
    {
        using var file = new OfdFile
        {
            Resources = "<ofd:ColorSpaces><ofd:ColorSpace ID=\"31\" Type=\"GRAY\"/><ofd:ColorSpace ID=\"32\" Type=\"RGB\"><ofd:Palette><ofd:CV>255 0 0</ofd:CV><ofd:CV>0 255 0</ofd:CV></ofd:Palette></ofd:ColorSpace></ofd:ColorSpaces>",
        }.Page(Shape("10 10 20 20", $"<ofd:FillColor {color}/>{Square}"));
        using var page = Draw(file);
        ShouldBe(page, 20, 20, red, green, blue);
    }

    [Fact]
    public void DrawingParameters_AreTakenFromTheObject_ItsParameters_ThoseTheyAreBasedOn_AndTheLayer()
    {
        const string Line = "<ofd:AbbreviatedData>M 0 5 L 20 5</ofd:AbbreviatedData>";
        using var file = new OfdFile
        {
            Resources = "<ofd:DrawParams><ofd:DrawParam ID=\"41\" LineWidth=\"6\"><ofd:StrokeColor Value=\"0 0 255\"/></ofd:DrawParam><ofd:DrawParam ID=\"42\" Relative=\"41\"><ofd:StrokeColor Value=\"0 255 0\"/></ofd:DrawParam></ofd:DrawParams>",
        }.Page("</ofd:Layer><ofd:Layer ID=\"101\" DrawParam=\"41\">"
            + $"<ofd:PathObject ID=\"21\" Boundary=\"10 10 20 10\">{Line}</ofd:PathObject>"
            + $"<ofd:PathObject ID=\"22\" Boundary=\"10 30 20 10\" DrawParam=\"42\">{Line}</ofd:PathObject>"
            + $"<ofd:PathObject ID=\"23\" Boundary=\"10 50 20 10\" LineWidth=\"2\" DrawParam=\"42\"><ofd:StrokeColor Value=\"255 0 0\"/>{Line}</ofd:PathObject>");
        using var page = Draw(file);

        ShouldBe(page, 20, 17, 0, 0, 255);
        ShouldBe(page, 20, 37, 0, 255, 0);
        ShouldBe(page, 20, 55, 255, 0, 0);
        ShouldBeBlank(page, 20, 57);
    }

    [Fact]
    public void PathCommands_HaveTheirOwnLetters()
    {
        // S starts a figure, B is a cubic curve and C closes.
        using var file = new OfdFile().Page(Shape("10 10 40 40", Red
            + "<ofd:AbbreviatedData>S 0 20 B 0 -6.67 40 -6.67 40 20 C M 0 25 A 20 15 0 0 0 40 25 L 0 25 C</ofd:AbbreviatedData>"));
        using var page = Draw(file);
        ShouldBe(page, 30, 12, 255, 0, 0);
        ShouldBeBlank(page, 12, 13);
        ShouldBeBlank(page, 30, 32);
        ShouldBe(page, 30, 48, 255, 0, 0);
    }

    [Fact]
    public void AClip_CutsInTheObjectsSpace_AndInItsTransformWhenItSaysSo()
    {
        static string Clip(string flag) => $"<ofd:Clips {flag}><ofd:Clip><ofd:Area><ofd:Path Boundary=\"5 0 10 10\"><ofd:AbbreviatedData>M 0 0 L 10 0 L 10 10 L 0 10 C</ofd:AbbreviatedData></ofd:Path></ofd:Area></ofd:Clip></ofd:Clips>";
        using var file = new OfdFile().Page(
            Shape("10 10 40 40", Red + Square + Clip("TransFlag=\"false\""), "CTM=\"2 0 0 2 0 0\"")
            + Shape("55 10 40 40", Red + Square + Clip("TransFlag=\"true\""), "CTM=\"2 0 0 2 0 0\""));
        using var page = Draw(file);

        ShouldBe(page, 24, 19, 255, 0, 0);
        ShouldBeBlank(page, 26, 15);
        ShouldBeBlank(page, 14, 15);
        ShouldBe(page, 84, 29, 255, 0, 0);
        ShouldBeBlank(page, 86, 15);
        ShouldBeBlank(page, 64, 15);
    }

    [Fact]
    public void APicturesClip_IsInThePicturesSpace_WhenItsPathUndoesTheTransform()
    {
        static string Picture(string box, string path) =>
            $"<ofd:ImageObject ID=\"20\" Boundary=\"{box}\" CTM=\"40 0 0 40 0 0\" ResourceID=\"5\"><ofd:Clips><ofd:Clip><ofd:Area><ofd:Path Boundary=\"0 0 40 40\" {path}><ofd:AbbreviatedData>M 0 0 L 20 0 L 20 40 L 0 40 C</ofd:AbbreviatedData></ofd:Path></ofd:Area></ofd:Clip></ofd:Clips></ofd:ImageObject>";
        using var file = new OfdFile().Page(Picture("5 10 40 40", "CTM=\"0.025 0 0 0.025 0 0\"") + Picture("50 10 40 40", ""));
        using var page = Draw(file);

        ShouldBe(page, 15, 20, 255, 0, 0);
        ShouldBe(page, 15, 45, 0, 0, 255, "this is how Foxit writes it");
        ShouldBeBlank(page, 35, 20);
        ShouldBe(page, 60, 20, 255, 0, 0);
        ShouldBeBlank(page, 80, 20);
    }

    [Fact]
    public void Text_EndsAtItsBox_ButKeepsWhatReachesOutALittle()
    {
        // A square of 0.6 by 0.6 em, 0.1 em right of and above where the letter stands, at a size of 20.
        static string Letters(string box, string distances) =>
            $"<ofd:TextObject ID=\"20\" Boundary=\"{box}\" Font=\"1\" Size=\"20\"><ofd:CGTransform CodePosition=\"0\" CodeCount=\"2\" GlyphCount=\"2\"><ofd:Glyphs>7 7</ofd:Glyphs></ofd:CGTransform><ofd:TextCode X=\"0\" Y=\"20\" {distances}>AA</ofd:TextCode></ofd:TextObject>";
        using var file = new OfdFile().Page(Letters("10 10 20 20", "DeltaX=\"40\"") + Letters("10 50 20 17", "DeltaX=\"10\""))
            .Part("Doc_0/Res/sans.ttf", CidKeyedCff.Build());
        using var page = Draw(file);

        ShouldBe(page, 18, 22, 0, 0, 0);
        ShouldBeBlank(page, 58, 22);
        ShouldBe(page, 33, 66, 0, 0, 0, "the letters stand less than a quarter of their size from the box");
    }

    [Theory]
    [InlineData("7 9")]
    [InlineData("1 2")]
    public void AFontWithItsOwnCharacterNumbers_IsDrawnByThem_OrByThePlacesOfItsGlyphs(string numbers)
    {
        // The font has three glyphs. Number 7 is its square, in place 1, and number 9 its tall, narrow box, in place 2.
        using var file = new OfdFile().Page(
            "<ofd:TextObject ID=\"20\" Boundary=\"10 10 80 20\" Font=\"1\" Size=\"20\"><ofd:CGTransform CodePosition=\"0\" CodeCount=\"2\" GlyphCount=\"2\"><ofd:Glyphs>" + numbers + "</ofd:Glyphs></ofd:CGTransform><ofd:TextCode X=\"0\" Y=\"20\" DeltaX=\"30\">OK</ofd:TextCode></ofd:TextObject>")
            .Part("Doc_0/Res/sans.ttf", CidKeyedCff.Build());
        using var page = Draw(file);

        ShouldBe(page, 13, 27, 0, 0, 0);
        ShouldBe(page, 23, 17, 0, 0, 0, "the square is as wide as it is tall");
        ShouldBeBlank(page, 18, 14);
        ShouldBe(page, 45, 14, 0, 0, 0, "the narrow box is taller");
        ShouldBeBlank(page, 50, 20);
    }

    [Fact]
    public void ALetterWhoseContoursOverlap_KeepsItsOpening()
    {
        // The left part of a Chinese character as fonts cut from a variable font have it: a bar, and a bracket that
        // starts inside it. The glyph is marked as overlapping.
        using var file = new OfdFile().Page(
            "<ofd:TextObject ID=\"20\" Boundary=\"0 0 100 100\" Font=\"1\" Size=\"100\"><ofd:CGTransform CodePosition=\"0\" CodeCount=\"1\" GlyphCount=\"1\"><ofd:Glyphs>1</ofd:Glyphs></ofd:CGTransform><ofd:TextCode X=\"0\" Y=\"80\">\u53EF</ofd:TextCode></ofd:TextObject>")
            .Part("Doc_0/Res/sans.ttf", OneGlyphFont(
                [(747, 747), (825, 747), (825, 28), (747, 29)],
                [(158, 547), (231, 547), (231, 93), (158, 93)],
                [(189, 547), (568, 547), (568, 173), (189, 173), (189, 245), (494, 245), (494, 475), (189, 475)],
                [(56, 769), (948, 769), (948, 694), (56, 694)]));
        using var page = Draw(file);

        ShouldBe(page, 19, 50, 0, 0, 0, "the bar");
        ShouldBe(page, 53, 45, 0, 0, 0, "the bracket");
        ShouldBeBlank(page, 36, 44);
    }

    /// <summary>A TrueType font with an empty glyph and one of straight lines, marked as overlapping.</summary>
    private static byte[] OneGlyphFont(params (int X, int Y)[][] contours)
    {
        var points = contours.SelectMany(c => c).ToList();
        var ends = contours.Select((_, i) => contours.Take(i + 1).Sum(c => c.Length) - 1);
        int[] outline = [contours.Length, points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y), .. ends, 0];
        byte[] flags = [.. points.Select((_, i) => (byte)(i == 0 ? 0x41 : 0x01))];
        byte[] glyph = [.. Words(outline), .. flags,
            .. Words([.. points.Select((p, i) => p.X - (i == 0 ? 0 : points[i - 1].X))]), .. Words([.. points.Select((p, i) => p.Y - (i == 0 ? 0 : points[i - 1].Y))])];
        if (glyph.Length % 2 != 0)
            glyph = [.. glyph, 0];
        return SfntWriter.Write(SfntWriter.TrueType, new Dictionary<string, byte[]>
        {
            ["head"] = Words(1, 0, 1, 0, 0, 0, 0x5F0F, 0x3CF5, 3, 1000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1000, 1000, 0, 8, 2, 0, 0),
            ["hhea"] = Words(1, 0, 800, -200, 0, 1000, 0, 0, 1000, 1, 0, 0, 0, 0, 0, 0, 0, 2),
            ["maxp"] = Words(1, 0, 2, points.Count, contours.Length, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0),
            ["hmtx"] = Words(1000, 0, 1000, points.Min(p => p.X)),
            ["loca"] = Words(0, 0, glyph.Length / 2),
            ["glyf"] = glyph,
        });

        static byte[] Words(params int[] values) => [.. values.SelectMany(v => new[] { (byte)(v >> 8), (byte)v })];
    }

    [Fact]
    public void AGradient_RunsFromItsStartToItsEnd_AndRepeats()
    {
        const string Wide = "<ofd:AbbreviatedData>M 0 0 L 80 0 L 80 10 L 0 10 C</ofd:AbbreviatedData>";
        const string Stops = "<ofd:Segment Position=\"0\"><ofd:Color Value=\"255 0 0\"/></ofd:Segment><ofd:Segment Position=\"1\"><ofd:Color Value=\"0 0 255\"/></ofd:Segment>";
        using var file = new OfdFile().Page(
            Shape("10 10 80 10", $"<ofd:FillColor><ofd:AxialShd StartPoint=\"20 0\" EndPoint=\"60 0\" Extend=\"3\">{Stops}</ofd:AxialShd></ofd:FillColor>{Wide}")
            + Shape("10 30 80 10", $"<ofd:FillColor><ofd:AxialShd StartPoint=\"20 0\" EndPoint=\"60 0\">{Stops}</ofd:AxialShd></ofd:FillColor>{Wide}")
            + Shape("10 50 80 10", $"<ofd:FillColor><ofd:AxialShd StartPoint=\"0 0\" EndPoint=\"80 0\" MapType=\"Reflect\" MapUnit=\"40\">{Stops}</ofd:AxialShd></ofd:FillColor>{Wide}")
            + Shape("10 70 80 20", $"<ofd:FillColor><ofd:RadialShd StartPoint=\"40 10\" EndPoint=\"40 10\" EndRadius=\"20\" Extend=\"2\">{Stops}</ofd:RadialShd></ofd:FillColor><ofd:AbbreviatedData>M 0 0 L 80 0 L 80 20 L 0 20 C</ofd:AbbreviatedData>"));
        using var page = Draw(file);

        ShouldBe(page, 15, 15, 255, 0, 0);
        ShouldBe(page, 50, 15, 128, 0, 128);
        ShouldBe(page, 85, 15, 0, 0, 255);
        ShouldBeBlank(page, 15, 35);
        ShouldBe(page, 50, 35, 128, 0, 128);
        ShouldBe(page, 30, 55, 128, 0, 128);
        ShouldBe(page, 50, 55, 2, 0, 253);
        ShouldBe(page, 70, 55, 128, 0, 128);
        ShouldBe(page, 89, 55, 249, 0, 6);
        ShouldBe(page, 60, 80, 128, 0, 128);
        ShouldBe(page, 85, 80, 0, 0, 255);
    }

    [Fact]
    public void AMeshOfTriangles_MixesTheColoursOfItsCorners()
    {
        static string Point(int x, int y, string color) => $"<ofd:Point X=\"{x}\" Y=\"{y}\"><ofd:Color Value=\"{color}\"/></ofd:Point>";
        using var file = new OfdFile().Page(Shape("10 10 40 40",
            $"<ofd:FillColor><ofd:GouraudShd>{Point(0, 0, "255 0 0")}{Point(40, 0, "0 0 255")}{Point(0, 40, "0 255 0")}</ofd:GouraudShd></ofd:FillColor><ofd:AbbreviatedData>M 0 0 L 40 0 L 40 40 L 0 40 C</ofd:AbbreviatedData>"));
        using var page = Draw(file);
        ShouldBe(page, 30, 11, 121, 6, 128);
        ShouldBe(page, 11, 30, 121, 128, 6);
        ShouldBeBlank(page, 45, 45);
    }

    [Fact]
    public void APattern_RepeatsAndMirrorsItsCell()
    {
        var cell = "<ofd:CellContent>" + Shape("0 0 5 10", Blue + "<ofd:AbbreviatedData>M 0 0 L 5 0 L 5 10 L 0 10 C</ofd:AbbreviatedData>") + "</ofd:CellContent>";
        const string Wide = "<ofd:AbbreviatedData>M 0 0 L 60 0 L 60 20 L 0 20 C</ofd:AbbreviatedData>";
        using var file = new OfdFile().Page(
            Shape("10 10 60 20", $"<ofd:FillColor><ofd:Pattern Width=\"10\" Height=\"10\" XStep=\"15\">{cell}</ofd:Pattern></ofd:FillColor>{Wide}")
            + Shape("10 40 60 20", $"<ofd:FillColor><ofd:Pattern Width=\"10\" Height=\"10\" ReflectMethod=\"Column\">{cell}</ofd:Pattern></ofd:FillColor>{Wide}"));
        using var page = Draw(file);

        ShouldBe(page, 12, 28, 0, 0, 255);
        ShouldBeBlank(page, 22, 15);
        ShouldBe(page, 27, 15, 0, 0, 255);
        ShouldBe(page, 12, 45, 0, 0, 255);
        ShouldBeBlank(page, 22, 45);
        ShouldBe(page, 27, 45, 0, 0, 255);
        ShouldBe(page, 32, 45, 0, 0, 255);
    }

    [Fact]
    public void APicture_FillsItsBox_WithItsFirstRowOnTop()
    {
        using var file = new OfdFile().Page("<ofd:ImageObject ID=\"20\" Boundary=\"10 10 40 40\" CTM=\"40 0 0 40 0 0\" ResourceID=\"5\"/>"
            + "<ofd:ImageObject ID=\"21\" Boundary=\"60 10 20 20\" ResourceID=\"5\" Alpha=\"128\"/>");
        using var page = Draw(file);
        ShouldBe(page, 20, 20, 255, 0, 0);
        ShouldBe(page, 40, 20, 0, 255, 0);
        ShouldBe(page, 20, 40, 0, 0, 255);
        ShouldBe(page, 65, 15, 255, 127, 127);
    }

    [Fact]
    public void ACompositeObject_FadesAsOne()
    {
        using var file = new OfdFile
        {
            Resources = "<ofd:CompositeGraphicUnits><ofd:CompositeGraphicUnit ID=\"51\" Width=\"30\" Height=\"20\"><ofd:Content>"
                + Shape("0 0 20 20", Red + Square) + Shape("10 0 20 20", Blue + Square) + "</ofd:Content></ofd:CompositeGraphicUnit></ofd:CompositeGraphicUnits>",
        }.Page("<ofd:CompositeObject ID=\"20\" Boundary=\"10 10 60 40\" CTM=\"2 0 0 2 0 0\" ResourceID=\"51\" Alpha=\"128\"/>");
        using var page = Draw(file);
        ShouldBe(page, 20, 30, 255, 127, 127);
        ShouldBe(page, 40, 30, 127, 127, 255, "where the two overlap");
    }

    [Fact]
    public void Templates_GoBehindAndBefore_AndAnnotationsOnTop()
    {
        using var file = new OfdFile
        {
            Common = "<ofd:TemplatePage ID=\"61\" BaseLoc=\"Tpls/Back.xml\"/><ofd:TemplatePage ID=\"62\" BaseLoc=\"Tpls/Front.xml\" ZOrder=\"Foreground\"/>",
            Document = "<ofd:Annotations>Annots/Annotations.xml</ofd:Annotations>",
        }.Page(Shape("20 20 20 20", Red + Square), "<ofd:Template TemplateID=\"62\"/><ofd:Template TemplateID=\"61\"/>")
            .Part("Doc_0/Tpls/Back.xml", $"<ofd:Page><ofd:Content><ofd:Layer ID=\"1\">{Shape("10 10 20 20", Blue + Square)}</ofd:Layer></ofd:Content></ofd:Page>")
            .Part("Doc_0/Tpls/Front.xml", $"<ofd:Page><ofd:Content><ofd:Layer ID=\"1\">{Shape("30 30 20 20", "<ofd:FillColor Value=\"0 255 0\"/>" + Square)}</ofd:Layer></ofd:Content></ofd:Page>")
            .Part("Doc_0/Annots/Annotations.xml", "<ofd:Annotations><ofd:Page PageID=\"11\"><ofd:FileLoc>Page_0/Annotation.xml</ofd:FileLoc></ofd:Page></ofd:Annotations>")
            .Part("Doc_0/Annots/Page_0/Annotation.xml", $"<ofd:PageAnnot><ofd:Annot ID=\"1\" Type=\"Stamp\"><ofd:Appearance Boundary=\"40 40 20 20\">{Shape("0 0 20 20", "<ofd:FillColor Value=\"0 0 0\"/>" + Square)}</ofd:Appearance></ofd:Annot><ofd:Annot ID=\"2\" Type=\"Stamp\" Visible=\"false\"><ofd:Appearance Boundary=\"70 70 20 20\">{Shape("0 0 20 20", Red + Square)}</ofd:Appearance></ofd:Annot></ofd:PageAnnot>");
        using var page = Draw(file);
        ShouldBe(page, 15, 15, 0, 0, 255);
        ShouldBe(page, 25, 25, 255, 0, 0);
        ShouldBe(page, 35, 35, 0, 255, 0);
        ShouldBe(page, 45, 45, 0, 0, 0);
        ShouldBeBlank(page, 80, 80);
    }

    [Theory]
    [InlineData("png", "png")]
    [InlineData("ofd", "ofd")]
    [InlineData("png", "ofd")]
    [InlineData("png", "???")]
    public void ASeal_IsShownInItsPlace(string type, string label)
    {
        using var picture = new OfdFile().Page(Shape("0 0 50 100", Red + "<ofd:AbbreviatedData>M 0 0 L 50 0 L 50 100 L 0 100 C</ofd:AbbreviatedData>"));
        var data = type == "ofd" ? File.ReadAllBytes(picture.Save()) : OfdFile.Picture(20, 20, (x, _) => x < 10 ? SKColors.Red : SKColors.White);
        var seal = OfdFile.Seal(label, data);
        if (label == "???")
            seal.AsSpan(seal.AsSpan().IndexOf("???"u8), 3).Fill(0xE9); // Real seals have random bytes there.
        using var file = new OfdFile { Body = "<ofd:Signatures>Doc_0/Signs/Signatures.xml</ofd:Signatures>" }
            .Page(Shape("60 40 20 20", Blue + Square)).Page("")
            .Part("Doc_0/Signs/Signatures.xml", "<ofd:Signatures><ofd:Signature ID=\"1\" Type=\"Seal\" BaseLoc=\"Sign_0/Signature.xml\"/></ofd:Signatures>")
            .Part("Doc_0/Signs/Sign_0/Signature.xml", """
                <ofd:Signature><ofd:SignedInfo><ofd:StampAnnot ID="1" PageRef="11" Boundary="20 30 60 40"/><ofd:StampAnnot ID="2" PageRef="12" Boundary="20 30 60 40" Clip="0 0 15 40"/>
                <ofd:Seal><ofd:BaseLoc>Seal.esl</ofd:BaseLoc></ofd:Seal></ofd:SignedInfo><ofd:SignedValue>SignedValue.dat</ofd:SignedValue></ofd:Signature>
                """)
            .Part("Doc_0/Signs/Sign_0/Seal.esl", seal);
        using var first = Draw(file);
        using var second = Draw(file, 2);

        OfdConverter.CountSignatures(file.FilePath).Should().Be(1);
        ShouldBe(first, 40, 50, 255, 0, 0);
        ShouldBe(first, 70, 50, 0, 0, 255, "through the paper of the seal");
        ShouldBe(second, 30, 50, 255, 0, 0);
        ShouldBeBlank(second, 40, 50);
    }
}
