using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering;
using SkiaSharp;
using Xunit;
using Excise.Formats.Xps;

namespace Excise.Formats.Tests.Xps;

/// <summary>
/// Pages drawn from the XPS by MuPDF, a program that reads XPS itself, and by Excise from the converted
/// PDF. They must look the same.
/// </summary>
public sealed class XpsDrawingTests
{
    private const string Font = XpsFile.FontPart;

    private static string Glyphs(string text, double x, double y, double size, string more = "", string fill = "Fill=\"#FF000000\"") =>
        FormattableString.Invariant($"<Glyphs FontUri=\"{Font}\" FontRenderingEmSize=\"{size}\" OriginX=\"{x}\" OriginY=\"{y}\" UnicodeString=\"{text}\" {fill} {more}/>");

    private const string Star = "M 200,20 L 260,250 60,100 340,100 140,250 z";

    private const string Rainbow = """
        <GradientStop Offset="0" Color="#FF0000"/><GradientStop Offset="0.3" Color="#00FF00"/><GradientStop Offset="1" Color="#0000FF"/>
        """;

    private static string Linear(string attributes, string stops = Rainbow) =>
        $"<LinearGradientBrush MappingMode=\"Absolute\" {attributes}><LinearGradientBrush.GradientStops>{stops}</LinearGradientBrush.GradientStops></LinearGradientBrush>";

    private static string Radial(string attributes, string stops = Rainbow) =>
        $"<RadialGradientBrush MappingMode=\"Absolute\" {attributes}><RadialGradientBrush.GradientStops>{stops}</RadialGradientBrush.GradientStops></RadialGradientBrush>";

    private static string Image(string attributes) =>
        $"<ImageBrush ImageSource=\"/Resources/quarters.png\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" {attributes}/>";

    private static string Filled(string brush, string data = "M 20,20 H 380 V 280 H 20 z") =>
        $"<Path Data=\"{data}\"><Path.Fill>{brush}</Path.Fill></Path>";

    public static TheoryData<string, string> Pages { get; } = new()
    {
        { "text", Glyphs("The quick brown fox", 20, 60, 30) + Glyphs("jumps over the lazy dog", 20, 120, 24, fill: "Fill=\"#FFC00000\"") },
        { "text-indices", Glyphs("Wide", 20, 60, 40, "Indices=\",120;,120;,60,10,30;\"") + Glyphs("Tight", 20, 150, 40, "Indices=\",40;,20;,50;,50;\"") },
        { "text-simulated", Glyphs("Italic", 20, 80, 60, "StyleSimulations=\"ItalicSimulation\"") + Glyphs("Bold", 20, 180, 60, "StyleSimulations=\"BoldSimulation\"") },
        { "text-turned", Glyphs("Turned", 0, 0, 40, "RenderTransform=\"0,1,-1,0,60,40\"") + Glyphs("Skew", 0, 0, 60, "RenderTransform=\"1,0.3,0.5,1.2,120,100\"") },
        { "text-right-to-left", Glyphs("abc", 300, 80, 50, "BidiLevel=\"1\"") },
        { "text-gradient", Glyphs("Gradient", 20, 150, 80, fill: "").Replace("/>", $"><Glyphs.Fill>{Linear("StartPoint=\"20,0\" EndPoint=\"350,0\"")}</Glyphs.Fill></Glyphs>") },
        { "text-picture", Glyphs("Picture", 20, 150, 90, fill: "").Replace("/>", $"><Glyphs.Fill>{Image("Viewbox=\"0,0,240,240\" Viewport=\"0,0,30,30\" TileMode=\"Tile\"")}</Glyphs.Fill></Glyphs>") },
        { "even-odd", $"<Path Data=\"{Star}\" Fill=\"#336699\"/>" },
        { "non-zero", $"<Path Data=\"F1 {Star}\" Fill=\"#336699\"/>" },
        { "curves", "<Path Data=\"M 20,150 C 60,20 120,20 160,150 S 260,280 300,150 Q 330,60 360,150\" Stroke=\"#000000\" StrokeThickness=\"4\"/>" },
        { "relative", "<Path Data=\"m 20,20 l 100,0 0,50 h -50 v 50 c 10,40 40,40 60,0 z m 200,0 h 100 v 100 z\" Fill=\"#AA5500\"/>" },
        { "arcs", "<Path Data=\"M 60,150 A 80,50 30 0 1 200,100 A 80,50 30 1 0 330,180 A 30,60 0 1 1 250,200 z\" Fill=\"#8800AA\" Stroke=\"#000000\" StrokeThickness=\"2\"/>" },
        { "elements", """
            <Path Stroke="#000000" StrokeThickness="6" Fill="#FFDD88"><Path.Data><PathGeometry FillRule="NonZero" Transform="1,0,0,1,10,10">
            <PathFigure StartPoint="20,20" IsClosed="true"><PolyLineSegment Points="120,20 120,120"/><PolyLineSegment Points="20,120" IsStroked="false"/></PathFigure>
            <PathFigure StartPoint="150,60"><ArcSegment Point="250,60" Size="50,50" RotationAngle="0" IsLargeArc="false" SweepDirection="Clockwise"/>
            <PolyBezierSegment Points="250,120 150,120 150,60"/></PathFigure>
            <PathFigure StartPoint="280,40" IsFilled="false"><PolyQuadraticBezierSegment Points="380,40 330,160"/></PathFigure>
            </PathGeometry></Path.Data></Path>
            """ },
        { "lines", """
            <Path Data="M 30,40 L 370,40" Stroke="#000000" StrokeThickness="10" StrokeDashArray="3 1.5" StrokeDashOffset="1"/>
            <Path Data="M 30,80 L 370,80" Stroke="#000000" StrokeThickness="10" StrokeDashArray="0 2" StrokeDashCap="Round"/>
            <Path Data="M 40,200 L 100,120 160,200" Stroke="#000000" StrokeThickness="16"/>
            <Path Data="M 190,200 L 230,120 270,200" Stroke="#000000" StrokeThickness="16" StrokeLineJoin="Round" StrokeStartLineCap="Round" StrokeEndLineCap="Round"/>
            <Path Data="M 300,200 L 330,120 360,200" Stroke="#000000" StrokeThickness="16" StrokeLineJoin="Bevel" StrokeStartLineCap="Square" StrokeEndLineCap="Square"/>
            """ },
        { "linear", Filled(Linear("StartPoint=\"100,100\" EndPoint=\"300,160\"")) },
        { "linear-reflect", Filled(Linear("StartPoint=\"100,100\" EndPoint=\"180,130\" SpreadMethod=\"Reflect\"")) },
        { "linear-repeat", Filled(Linear("StartPoint=\"100,100\" EndPoint=\"180,130\" SpreadMethod=\"Repeat\" Transform=\"0.5,0,0,1.5,10,0\"")) },
        { "linear-stops", Filled(Linear("StartPoint=\"60,0\" EndPoint=\"340,0\"", "<GradientStop Offset=\"0.8\" Color=\"#00FF00\"/><GradientStop Offset=\"0.2\" Color=\"#FF0000\"/><GradientStop Offset=\"0.5\" Color=\"#FF0000\"/><GradientStop Offset=\"0.5\" Color=\"#0000FF\"/>")) },
        { "linear-opacity", "<Path Data=\"M 0,140 H 400 V 160 H 0 z\" Fill=\"#000000\"/>" + Filled(Linear("StartPoint=\"60,0\" EndPoint=\"340,0\"", "<GradientStop Offset=\"0\" Color=\"#00FF0000\"/><GradientStop Offset=\"1\" Color=\"#FFFF0000\"/>")) },
        { "linear-line", $"<Path Data=\"M 40,40 L 360,260\" StrokeThickness=\"40\"><Path.Stroke>{Linear("StartPoint=\"60,0\" EndPoint=\"340,0\"")}</Path.Stroke></Path>" },
        { "radial", Filled(Radial("Center=\"200,150\" GradientOrigin=\"200,150\" RadiusX=\"150\" RadiusY=\"80\"")) },
        { "radial-origin", Filled(Radial("Center=\"200,150\" GradientOrigin=\"250,120\" RadiusX=\"150\" RadiusY=\"100\"")) },
        { "picture", Filled(Image("Viewbox=\"0,0,240,240\" Viewport=\"40,40,300,200\""), "M 40,40 H 340 V 240 H 40 z") },
        { "picture-part", Filled(Image("Viewbox=\"60,60,120,120\" Viewport=\"40,40,200,200\""), "M 40,40 H 240 V 240 H 40 z") },
        { "picture-tiled", Filled(Image("Viewbox=\"0,0,240,240\" Viewport=\"40,40,60,50\" TileMode=\"Tile\"")) },
        { "picture-flipped", Filled(Image("Viewbox=\"0,0,240,240\" Viewport=\"40,40,60,50\" TileMode=\"FlipXY\"")) },
        { "picture-turned", Filled(Image("Viewbox=\"0,0,240,240\" Viewport=\"0,0,60,50\" TileMode=\"FlipX\" Transform=\"0.8,0.6,-0.6,0.8,50,50\"")) },
        { "visual", Filled("<VisualBrush ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"0,0,20,20\" Viewport=\"20,20,40,40\" TileMode=\"Tile\"><VisualBrush.Visual><Canvas>"
            + "<Path Data=\"M 0,0 L 20,20\" Stroke=\"#0000FF\" StrokeThickness=\"2\"/><Path Data=\"M 2,12 H 8 V 18 H 2 z\" Fill=\"#FF0000\"/></Canvas></VisualBrush.Visual></VisualBrush>") },
        { "mask-gradient", $"<Canvas><Canvas.OpacityMask>{Radial("Center=\"200,150\" GradientOrigin=\"200,150\" RadiusX=\"150\" RadiusY=\"120\"", "<GradientStop Offset=\"0\" Color=\"#FF000000\"/><GradientStop Offset=\"1\" Color=\"#00000000\"/>")}</Canvas.OpacityMask>"
            + "<Path Data=\"M 20,20 H 380 V 280 H 20 z\" Fill=\"#008800\"/></Canvas>" },
        { "mask-picture", "<Path Data=\"M 20,20 H 380 V 280 H 20 z\" Fill=\"#008800\"><Path.OpacityMask><ImageBrush ImageSource=\"/Resources/fade.png\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"0,0,64,64\" Viewport=\"20,20,360,260\"/></Path.OpacityMask></Path>" },
        { "clip", $"<Canvas Clip=\"{Star}\" RenderTransform=\"0.9,0.1,0,0.9,10,10\"><Path Data=\"M 0,0 H 400 V 150 H 0 z\" Fill=\"#FF8800\"/><Path Data=\"M 0,150 H 400 V 300 H 0 z\" Fill=\"#0088FF\"/></Canvas>" },
        { "resources", """
            <FixedPage.Resources><ResourceDictionary><SolidColorBrush x:Key="b" Color="#FF227722"/><MatrixTransform x:Key="t" Matrix="2,0,0,2,20,20"/>
            <PathGeometry x:Key="g" Figures="M 0,0 H 100 V 50 z"/></ResourceDictionary></FixedPage.Resources>
            <Path Data="{StaticResource g}" Fill="{StaticResource b}" RenderTransform="{StaticResource t}"/>
            """ },
        { "alternate", "<mc:AlternateContent xmlns:n=\"http://example.com/new\"><mc:Choice Requires=\"n\"><Path Data=\"M 0,0 H 400 V 300 z\" Fill=\"#FF0000\"/></mc:Choice><mc:Fallback><Path Data=\"M 40,40 H 200 V 200 z\" Fill=\"#0000FF\"/></mc:Fallback></mc:AlternateContent>" },
    };

    [Theory]
    [MemberData(nameof(Pages))]
    public void APage_LooksAsInMuPdf(string name, string markup)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        using var file = new XpsFile().WithFont().Page(markup)
            .Part("/Resources/quarters.png", XpsFile.Quarters())
            .Part("/Resources/fade.png", XpsFile.Png(64, 64, (x, _) => new SKColor(0, 0, 0, (byte)(x * 4))));
        using var document = file.ToPdf();

        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 96 });
        using var expected = MutoolReferenceRenderer.RenderPage(file.FilePath, 1, 96)!;

        (drawn.Width, drawn.Height).Should().Be((expected.Width, expected.Height));
        var difference = Difference(drawn, expected);
        if (Environment.GetEnvironmentVariable("EXCISE_XPS_PICTURES") is { Length: > 0 } folder)
            SavePair(Path.Combine(folder, name + ".png"), drawn, expected);
        difference.Should().BeLessThan(0.025, "the pages must look the same");
    }

    /// <summary>
    /// What overlaps inside an element is put together before its opacity applies. MuPDF blends each shape
    /// on its own, so this is compared with the numbers.
    /// </summary>
    [Fact]
    public void Opacity_AppliesToTheWholeElement()
    {
        using var file = new XpsFile().Page("""
            <Canvas Opacity="0.5"><Path Data="M 20,20 H 120 V 120 H 20 z" Fill="#FF0000"/><Path Data="M 80,20 H 180 V 120 H 80 z" Fill="#00FF00"/></Canvas>
            <Path Data="M 220,40 H 340 V 160 H 220 z" Fill="#FF0000" Stroke="#0000FF" StrokeThickness="40" Opacity="0.5"/>
            <Path Data="M 20,200 H 120 V 280 H 20 z" Fill="#80000000" Opacity="0.5"/>
            """);
        using var document = file.ToPdf();
        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 96 });

        ShouldBe(drawn.GetPixel(50, 70), 255, 128, 128);
        ShouldBe(drawn.GetPixel(100, 70), 128, 255, 128);
        ShouldBe(drawn.GetPixel(230, 100), 128, 128, 255);
        ShouldBe(drawn.GetPixel(280, 100), 255, 128, 128);
        ShouldBe(drawn.GetPixel(70, 240), 191, 191, 191);
    }

    /// <summary>The rings of a repeated radial gradient meet. MuPDF leaves gaps between them when the origin is off centre.</summary>
    [Fact]
    public void ARepeatedRadialGradient_StartsAgainAtEachRing()
    {
        using var file = new XpsFile().Page(Filled(Radial("Center=\"200,150\" GradientOrigin=\"190,150\" RadiusX=\"60\" RadiusY=\"40\" SpreadMethod=\"Repeat\"",
            "<GradientStop Offset=\"0\" Color=\"#FF0000\"/><GradientStop Offset=\"1\" Color=\"#0000FF\"/>")));
        using var document = file.ToPdf();
        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 96 });

        // To the right the first ring ends 70 from the origin, and to the left 50.
        ShouldBe(drawn.GetPixel(190 + 35, 150), 128, 0, 128);
        ShouldBe(drawn.GetPixel(190 + 105, 150), 128, 0, 128);
        ShouldBe(drawn.GetPixel(190 - 25, 150), 128, 0, 128);
        ShouldBe(drawn.GetPixel(190 - 75, 150), 128, 0, 128);
        ShouldBe(drawn.GetPixel(190 + 66, 150), 14, 0, 241);
        ShouldBe(drawn.GetPixel(190 + 74, 150), 241, 0, 14);
    }

    /// <summary>The first and last colour go on beyond the ends, also where two stops share an end (ECMA-388, 18.3.2).</summary>
    [Fact]
    public void AColourChangeAtTheEndOfAGradient_ShowsBeyondIt()
    {
        using var file = new XpsFile().Page(Filled(Linear("StartPoint=\"100,0\" EndPoint=\"300,0\"",
            "<GradientStop Offset=\"0\" Color=\"#00FF00\"/><GradientStop Offset=\"0\" Color=\"#FF0000\"/><GradientStop Offset=\"1\" Color=\"#0000FF\"/><GradientStop Offset=\"1\" Color=\"#FFFF00\"/>")));
        using var document = file.ToPdf();
        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 96 });

        ShouldBe(drawn.GetPixel(80, 150), 0, 255, 0);
        ShouldBe(drawn.GetPixel(103, 150), 251, 0, 4);
        ShouldBe(drawn.GetPixel(200, 150), 128, 0, 128);
        ShouldBe(drawn.GetPixel(297, 150), 4, 0, 251);
        ShouldBe(drawn.GetPixel(320, 150), 255, 255, 0);
    }

    /// <summary>With its origin outside the ellipse, a radial gradient is a cone. The rest has the last colour, or the first when it reflects.</summary>
    [Theory]
    [InlineData("Pad", "FF", 0, 0, 255)]
    [InlineData("Pad", "80", 127, 127, 255)]
    [InlineData("Reflect", "FF", 255, 0, 0)]
    public void WhereNoRingOfARadialGradientReaches_ItHasOneColour(string spread, string alpha, int red, int green, int blue)
    {
        using var file = new XpsFile().Page(Filled(Radial($"Center=\"250,150\" GradientOrigin=\"150,150\" RadiusX=\"50\" RadiusY=\"50\" SpreadMethod=\"{spread}\"",
            $"<GradientStop Offset=\"0\" Color=\"#{alpha}FF0000\"/><GradientStop Offset=\"1\" Color=\"#{alpha}0000FF\"/>")));
        using var document = file.ToPdf();
        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 96 });
        ShouldBe(drawn.GetPixel(100, 150), red, green, blue);
    }

    /// <summary>Simulated bold is 2% of an em wider for each glyph, and stays on its left edge and baseline (ECMA-388, 12.1.5).</summary>
    [Fact]
    public void SimulatedBold_TakesMoreRoom()
    {
        const string Letters = "IIIIIIIIII";
        using var file = new XpsFile().WithFont().Page(Glyphs(Letters, 20, 150, 100) + Glyphs(Letters, 20, 280, 100, "StyleSimulations=\"BoldSimulation\""));
        using var document = file.ToPdf();
        using var drawn = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 96 });

        var (plainLeft, plainRight) = Ink(110);
        var (boldLeft, boldRight) = Ink(240);
        boldLeft.Should().BeCloseTo(plainLeft, 1);
        // Nine advances of 2 units, and 2 for the last glyph's own strokes.
        (boldRight - plainRight).Should().BeCloseTo(20, 1);

        (int Left, int Right) Ink(int y)
        {
            var dark = Enumerable.Range(0, drawn.Width).Where(x => drawn.GetPixel(x, y).Red < 128).ToList();
            return (dark[0], dark[^1]);
        }
    }

    private static void ShouldBe(SKColor color, int red, int green, int blue)
    {
        ((int)color.Red).Should().BeCloseTo(red, 8);
        ((int)color.Green).Should().BeCloseTo(green, 8);
        ((int)color.Blue).Should().BeCloseTo(blue, 8);
    }

    /// <summary>The share of pixels that differ by more than a tenth from every pixel around the same place, so edges may be a pixel off.</summary>
    internal static double Difference(SKBitmap a, SKBitmap b)
    {
        var differing = 0;
        for (var y = 1; y < a.Height - 1; y++)
        {
            for (var x = 1; x < a.Width - 1; x++)
            {
                if (!NearAny(a.GetPixel(x, y), b, x, y) || !NearAny(b.GetPixel(x, y), a, x, y))
                    differing++;
            }
        }
        return (double)differing / (a.Width * a.Height);
    }

    private static bool NearAny(SKColor color, SKBitmap other, int x, int y)
    {
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                var near = other.GetPixel(x + dx, y + dy);
                if (Math.Abs(near.Red - color.Red) < 26 && Math.Abs(near.Green - color.Green) < 26 && Math.Abs(near.Blue - color.Blue) < 26)
                    return true;
            }
        }
        return false;
    }

    private static void SavePair(string path, SKBitmap left, SKBitmap right)
    {
        using var both = new SKBitmap(left.Width * 2 + 4, left.Height);
        using (var canvas = new SKCanvas(both))
        {
            canvas.Clear(SKColors.Gray);
            canvas.DrawBitmap(left, 0, 0);
            canvas.DrawBitmap(right, left.Width + 4, 0);
        }
        using var data = both.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }
}
