using AwesomeAssertions;
using SkiaSharp;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;
using Excise.Core.Document;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// Annotation appearances as the page shows them (ISO 32000-2 §12.5), for
/// #2386: a supplied <c>/AP</c> runs through the form-XObject path step 5
/// moves, and an appearance excise synthesises draws with the renderer's own
/// paint state, which step 6 moves. The geometry asserted is the geometry
/// the annotation dictionary states. What to synthesise at all follows
/// <c>tests/annotation-synthesis-policy.json</c> (#993).
/// </summary>
[Trait("Kind", "Unit")]
public class AnnotationMigrationTests
{
    private static SKBitmap RenderAnnots(params string[] annotations) => RenderAnnotsWith(null, "", annotations);

    private static SKBitmap RenderAnnotsWith(RenderOptions? options, string catalogExtra, params string[] annotations)
    {
        var f = new MigrationFixture { CatalogExtra = catalogExtra };
        var refs = annotations.Select(a => $"{f.Add(a)} 0 R");
        return Render(f.Build("", "", $"/Annots [{string.Join(' ', refs)}]"), options);
    }

    private static void InkInside(SKBitmap bmp, double left, double bottom, double right, double top, string what, double slack = 2)
    {
        var b = Ink.Bounds(bmp);
        b.Should().NotBeNull($"{what} draws something");
        b!.Value.Left.Should().BeGreaterThanOrEqualTo(left - slack, what);
        b.Value.Bottom.Should().BeGreaterThanOrEqualTo(bottom - slack, what);
        b.Value.Right.Should().BeLessThanOrEqualTo(right + slack, what);
        b.Value.Top.Should().BeLessThanOrEqualTo(top + slack, what);
    }

    // ── geometry annotations: /L, /Vertices, /InkList (§12.5.6.7-12) ──────

    [Fact]
    public void LineAnnotation_StrokesTheStatedSegment_InItsColourAndWidth()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /Line /F 4 /Rect [10 10 190 190] /L [20 100 180 100] /C [1 0 0] /BS << /W 6 >> >>");
        var b = Ink.Bounds(bmp, Ink.IsRed)!.Value;
        b.Left.Should().BeApproximately(17, 2, "round cap past x = 20");
        b.Right.Should().BeApproximately(183, 2);
        b.Bottom.Should().BeApproximately(97, 1);
        b.Top.Should().BeApproximately(103, 1);
    }

    [Fact]
    public void LineWithoutColour_DrawsNothing()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /Line /F 4 /Rect [10 10 190 190] /L [20 100 180 100] >>");
        Ink.Count(bmp).Should().Be(0);
    }

    [Fact]
    public void PolygonAnnotation_FillsItsInteriorThenStrokesTheClosedOutline()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /Polygon /F 4 /Rect [0 0 200 200] " +
                                     "/Vertices [20 20 180 20 100 180] /C [1 0 0] /IC [0 0 1] /BS << /W 4 >> >>");
        Ink.IsBlue(Ink.At(bmp, 100, 80)).Should().BeTrue("/IC fills the triangle");
        Ink.IsRed(Ink.At(bmp, 100, 20)).Should().BeTrue("the closing edge 180,20 → 20,20 is stroked");
        Ink.IsInk(Ink.At(bmp, 30, 150)).Should().BeFalse("outside the triangle");
    }

    [Fact]
    public void PolygonWithOnlyAnInteriorColour_StillFills()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /Polygon /F 4 /Rect [0 0 200 200] /Vertices [20 20 180 20 100 180] /IC [0 0 1] >>");
        Ink.IsBlue(Ink.At(bmp, 100, 80)).Should().BeTrue();
        Ink.Count(bmp, Ink.IsRed).Should().Be(0);
    }

    [Fact]
    public void PolyLine_IsOpen_AndIgnoresTheInteriorColour()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /PolyLine /F 4 /Rect [0 0 200 200] " +
                                     "/Vertices [20 20 180 20 100 180] /C [1 0 0] /IC [0 0 1] /BS << /W 4 >> >>");
        Ink.Count(bmp, Ink.IsBlue).Should().Be(0, "a PolyLine has no interior (Table 179)");
        Ink.IsRed(Ink.At(bmp, 100, 20)).Should().BeTrue("first segment");
        Ink.IsInk(Ink.At(bmp, 60, 100)).Should().BeFalse("no closing segment back to 20,20");
    }

    [Fact]
    public void DegenerateVertexLists_DrawNothing()
    {
        using var bmp = RenderAnnots(
            "<< /Type /Annot /Subtype /Polygon /F 4 /Rect [0 0 200 200] /Vertices [20 20] /C [1 0 0] >>",
            "<< /Type /Annot /Subtype /PolyLine /F 4 /Rect [0 0 200 200] /C [1 0 0] >>",
            "<< /Type /Annot /Subtype /Ink /F 4 /Rect [0 0 200 200] /C [1 0 0] >>",
            "<< /Type /Annot /Subtype /Line /F 4 /Rect [0 0 200 200] /C [1 0 0] >>");
        Ink.Count(bmp).Should().Be(0);
    }

    [Fact]
    public void InkAnnotation_DrawsEachStrokeAsAPolyline_AndASinglePointAsADot()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /Ink /F 4 /Rect [0 0 200 200] /C [0 0 1] /BS << /W 6 >> " +
                                     "/InkList [[20 20 100 20 100 100] [150 150] []] >>");
        Ink.IsBlue(Ink.At(bmp, 60, 20)).Should().BeTrue();
        Ink.IsBlue(Ink.At(bmp, 100, 60)).Should().BeTrue();
        Ink.IsInk(Ink.At(bmp, 60, 60)).Should().BeFalse("no segment closes the stroke");
        Ink.IsBlue(Ink.At(bmp, 150, 150)).Should().BeTrue("the one-point stroke is a dot");
    }

    [Theory]
    [InlineData("/BS << /W 4 /S /D /D [10 10] >>", true)]
    [InlineData("/BS << /W 4 /S /D /D [10] >>", true)]
    [InlineData("/BS << /W 4 /S /D >>", true)]
    [InlineData("/BS << /W 4 /S /D /D [10 10 5] >>", true)]
    [InlineData("/BS << /W 4 /S /D /D [0 0] >>", false)]
    [InlineData("/BS << /W 4 /S /S >>", false)]
    public void BorderStyleDashed_LeavesGapsInTheStroke(string bs, bool dashed)
    {
        // §12.5.4 Table 166: /S /D with /D (default [3]); an all-zero pattern
        // is no pattern. Measured along the line: a solid stroke inks every
        // pixel of the segment, a dashed one leaves gaps.
        using var bmp = RenderAnnots($"<< /Type /Annot /Subtype /Line /F 4 /Rect [0 0 200 200] /L [20 100 180 100] /C [1 0 0] {bs} >>");
        var runs = Ink.RunStarts(bmp, 100, Ink.IsRed);
        if (dashed)
            runs.Count.Should().BeGreaterThan(3, bs);
        else
            runs.Should().HaveCount(1, bs);
    }

    [Fact]
    public void SquareAndCircle_WithDashedBorders_AreDashed()
    {
        using var bmp = RenderAnnots(
            "<< /Type /Annot /Subtype /Square /F 4 /Rect [20 20 90 90] /C [1 0 0] /BS << /W 2 /S /D /D [6 6] >> >>",
            "<< /Type /Annot /Subtype /Circle /F 4 /Rect [110 110 190 190] /C [0 0 1] /IC [1 1 0] /BS << /W 2 /S /D >> >>");
        Ink.RunStarts(bmp, 21, Ink.IsRed).Count.Should().BeGreaterThan(3, "dashed bottom edge");
        Ink.IsInk(Ink.At(bmp, 150, 150)).Should().BeTrue("the circle's /IC interior");
    }

    // ── text markup (§12.5.6.10) ───────────────────────────────────────────

    private const string Quad = "/QuadPoints [20 120 180 120 20 100 180 100]";

    [Theory]
    [InlineData("Highlight")]
    [InlineData("Underline")]
    [InlineData("StrikeOut")]
    [InlineData("Squiggly")]
    public void TextMarkup_DrawsInsideItsQuad(string subtype)
    {
        using var bmp = RenderAnnots($"<< /Type /Annot /Subtype /{subtype} /F 4 /Rect [10 90 190 130] {Quad} /C [0 0 1] >>");
        var b = Ink.Bounds(bmp)!.Value;
        b.Bottom.Should().BeGreaterThanOrEqualTo(97, subtype);
        b.Top.Should().BeLessThanOrEqualTo(123, subtype);
        if (subtype == "Highlight")
        {
            Ink.IsBlue(Ink.At(bmp, 100, 110)).Should().BeTrue("the quad is filled");
            b.Left.Should().BeApproximately(16, 1.5, "ends overshoot by height / 5 (#1004)");
        }
        else
        {
            var lineY = subtype switch { "Underline" => 102.4, "StrikeOut" => 110, _ => 103.2 };
            Ink.Count(bmp).Should().BeLessThan(160 * 8, $"{subtype} is a thin line");
            Ink.Bounds(bmp)!.Value.Bottom.Should().BeLessThan(lineY + 1, subtype);
            Ink.Bounds(bmp)!.Value.Top.Should().BeGreaterThan(lineY - 1, subtype);
        }
    }

    [Fact]
    public void UncolouredHighlight_IsYellow_AndUncolouredUnderlineIsBlack()
    {
        using var bmp = RenderAnnots(
            $"<< /Type /Annot /Subtype /Highlight /F 4 /Rect [10 90 190 130] {Quad} >>",
            "<< /Type /Annot /Subtype /Underline /F 4 /Rect [10 20 190 60] /QuadPoints [20 50 180 50 20 30 180 30] >>");
        var y = Ink.At(bmp, 100, 110);
        ((int)y.Blue).Should().BeLessThan(40);
        ((int)y.Red).Should().BeGreaterThan(240);
        Ink.Count(bmp, Ink.IsBlack).Should().BeGreaterThan(100);
    }

    [Fact]
    public void TextMarkupWithoutQuadPoints_UsesItsRect()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /StrikeOut /F 4 /Rect [20 100 180 120] /C [1 0 0] >>");
        Ink.IsRed(Ink.At(bmp, 100, 110)).Should().BeTrue();
    }

    [Fact]
    public void HighlightAtHalfOpacity_IsBlendedOnce()
    {
        using var bmp = RenderAnnots($"<< /Type /Annot /Subtype /Highlight /F 4 /Rect [10 90 190 130] {Quad} /C [0 0 1] /CA 0.5 >>");
        var c = Ink.At(bmp, 100, 110);
        ((int)c.Red).Should().BeInRange(118, 138, "#1072: /CA applied once, not squared");
    }

    // ── links (§12.5.6.5) ──────────────────────────────────────────────────

    [Theory]
    [InlineData("", 1.0)]
    [InlineData("/C [1 0 0] /Border [0 0 3]", 3.0)]
    [InlineData("/BS << /S /S >>", 1.0)]
    [InlineData("/Border [0 0 0]", 0.0)]
    [InlineData("/Border [0 0]", 0.0)]
    [InlineData("/BS << /W 0 >>", 0.0)]
    [InlineData("/Border [0 0 60]", 0.0)]
    public void LinkBorder_FollowsTheWidthLadder(string border, double width)
    {
        using var bmp = RenderAnnots($"<< /Type /Annot /Subtype /Link /F 4 /Rect [50 50 150 150] {border} >>");
        if (width == 0)
        {
            Ink.Count(bmp).Should().Be(0, border);
            return;
        }

        InkInside(bmp, 50 - width / 2, 50 - width / 2, 150 + width / 2, 150 + width / 2, border, 1);
        Ink.IsInk(Ink.At(bmp, 100, 100)).Should().BeFalse("a border, not a fill");
        if (border.Contains("/C"))
            Ink.IsRed(Ink.At(bmp, 50, 100)).Should().BeTrue();
    }

    // ── widgets (§12.5.6.19, §12.7) ────────────────────────────────────────

    [Fact]
    public void CheckedCheckbox_DrawsAnInsetTick_AndUncheckedDrawsNothing()
    {
        using var on = RenderAnnots("<< /Type /Annot /Subtype /Widget /FT /Btn /F 4 /AS /Yes /Rect [50 50 150 150] >>");
        using var off = RenderAnnots("<< /Type /Annot /Subtype /Widget /FT /Btn /F 4 /AS /Off /V /Yes /Rect [50 50 150 150] >>");
        InkInside(on, 55, 55, 145, 145, "the tick sits strictly inside the box", 0);
        Ink.Count(on).Should().BeGreaterThan(200);
        Ink.Count(off).Should().Be(0);
    }

    [Theory]
    [InlineData("/Ff 32768", "radio")]
    [InlineData("/Ff 65536", "push button")]
    [InlineData("/Parent << /FT /Btn /Ff 32768 >>", "radio by an inherited /Ff")]
    public void RadioAndPushButtonWidgets_WithoutAppearances_DrawNothing(string flags, string what)
    {
        using var bmp = RenderAnnots($"<< /Type /Annot /Subtype /Widget /FT /Btn /F 4 /AS /Yes {flags} /Rect [50 50 150 150] >>");
        Ink.Count(bmp).Should().Be(0, what);
    }

    [Fact]
    public void WidgetWithMkColours_FillsTheBackgroundAndStrokesTheBorder()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /Widget /FT /Btn /F 4 /AS /Yes /Rect [50 50 150 150] " +
                                     "/MK << /BG [1 1 0] /BC [0 0 1] >> /BS << /W 4 >> >>");
        var bg = Ink.At(bmp, 60, 140);
        ((int)bg.Blue).Should().BeLessThan(40, "yellow background");
        Ink.IsBlue(Ink.At(bmp, 50, 100)).Should().BeTrue("blue border");
        Ink.Count(bmp, Ink.IsBlack).Should().BeGreaterThan(100, "and the tick on top");
    }

    [Theory]
    [InlineData("/MK << /BG [0.5] >>", 128, 128, 128)]
    [InlineData("/MK << /BG [0 1 1 0] >>", 255, 0, 0)]
    [InlineData("/MK << /BG [] >>", 255, 255, 255)]
    [InlineData("/MK << /BG [1 0] >>", 255, 255, 255)]
    public void MkColourArrays_FollowTheirComponentCount(string mk, int r, int g, int b)
    {
        // Gray, RGB or CMYK by length (Table 192); 0 or 2 components: none.
        using var bmp = RenderAnnots($"<< /Type /Annot /Subtype /Widget /FT /Tx /F 4 /Rect [50 50 150 150] {mk} >>");
        var c = Ink.At(bmp, 100, 100);
        ((int)c.Red).Should().BeInRange(r - 40, r + 40, mk);
        ((int)c.Green).Should().BeInRange(g - 40, g + 40, mk);
        ((int)c.Blue).Should().BeInRange(b - 40, b + 40, mk);
    }

    [Theory]
    [InlineData("/DA (/Helv 12 Tf 0 0 1 rg) /Q 0", 52, 100)]
    [InlineData("/DA (/Helv 12 Tf 0 0 1 rg) /Q 1", 60, 140)]
    [InlineData("/DA (/Helv 12 Tf 0 0 1 rg) /Q 2", 100, 148)]
    [InlineData("/DA (/Helv 0 Tf 0 0 1 rg)", 50, 150)]
    public void TextFieldValue_IsDrawnInsideTheFieldAtItsQuadding(string da, double minLeft, double maxRight)
    {
        using var bmp = RenderAnnotsWith(null,
            "/AcroForm << /DR << /Font << /Helv << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> >>",
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /F 4 /V (Hello) {da} /Rect [50 60 150 90] >>");
        var b = Ink.Bounds(bmp, Ink.IsBlue)!.Value;
        b.Left.Should().BeGreaterThanOrEqualTo(minLeft - 1, da);
        b.Right.Should().BeLessThanOrEqualTo(maxRight + 1, da);
        b.Bottom.Should().BeGreaterThanOrEqualTo(60, da);
        b.Top.Should().BeLessThanOrEqualTo(90, da);
    }

    [Fact]
    public void AutoSizedTextField_ShrinksALongValueToFitTheField()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /Widget /FT /Tx /F 4 /DA (/Helv 0 Tf 0 g) " +
                                     "/V (A rather long value that cannot fit at twelve points) /Rect [50 60 150 90] >>");
        InkInside(bmp, 50, 60, 150, 90, "auto size fits the field", 0.5);
        (Ink.Bounds(bmp)!.Value.Right - Ink.Bounds(bmp)!.Value.Left).Should().BeGreaterThan(80, "and fills most of its width");
    }

    [Fact]
    public void HighlightFormFields_TintsFieldsUnderTheirValue()
    {
        var options = new RenderOptions { Dpi = 72, HighlightFormFields = true };
        using var bmp = RenderAnnotsWith(options, "", "<< /Type /Annot /Subtype /Widget /FT /Tx /F 4 /Rect [50 50 150 150] >>");
        Ink.Count(bmp, c => c != SKColors.White).Should().BeGreaterThan(9000, "the 100 x 100 field is tinted");
    }

    // ── one look for the page and for the file (#2876) ─────────────────────

    /// <summary>
    /// A comment without an appearance looks the same on the page as after one is saved for it. The saved bytes
    /// are opened again, because a form kept inside another object's dictionary is lost in the file.
    /// </summary>
    [Theory]
    [InlineData("/Subtype /Square /Rect [40 40 160 160] /C [0 0 1] /IC [0.8 0.9 1] /BS << /W 8 >> /CA 0.5")]
    [InlineData("/Subtype /Ink /Rect [20 20 180 180] /C [1 0 0] /InkList [[30 30 100 170 170 30]] /BS << /W 6 >> /CA 0.5")]
    [InlineData("/Subtype /Highlight /Rect [20 90 180 110] /C [1 1 0] /QuadPoints [20 110 180 110 20 90 180 90] /CA 0.5")]
    [InlineData("/Subtype /FreeText /Rect [20 40 180 160] /C [1 1 0] /DA (/Helv 14 Tf 0 0 1 rg) /Contents (one two three four five six) /CA 0.5")]
    [InlineData("/Subtype /FreeText /Rect [20 40 180 160] /DA (/TiRo 14 Tf 0 0 1 rg) /Contents (one two three four five six)")]
    [InlineData("/Subtype /Line /Rect [20 90 180 110] /L [30 100 170 100] /C [1 0 0] /LE [/Circle /ClosedArrow] /BS << /W 2 >>")]
    [InlineData("/Subtype /Squiggly /Rect [20 90 180 110] /C [1 0 0] /QuadPoints [20 110 180 110 20 90 180 90]")]
    [InlineData("/Subtype /Text /Rect [90 90 110 110] /C [0.5 0.8 1]")]
    public void ASavedLook_IsTheLookOnThePage(string comment)
    {
        var f = new MigrationFixture();
        var bytes = f.Build("", "", $"/Annots [{f.Add($"<< /Type /Annot /F 4 {comment} >>")} 0 R]");
        using var onPage = Render(bytes);

        using var document = Excise.Core.Document.PdfDocument.Open(bytes);
        Excise.Interchange.AppearanceImport.Draw(document, document.GetPage(1).GetAnnotations()[0].RawDictionary);
        var savedBytes = document.SaveToBytes();
        using var saved = Render(savedBytes);

        using var reopened = Excise.Core.Document.PdfDocument.Open(savedBytes);
        reopened.GetPage(1).GetAnnotations()[0].HasAppearance.Should().BeTrue();
        Ink.Count(onPage).Should().BeGreaterThan(0);
        // The saved form is clipped to its /BBox, which can shave the last corner of a squiggly line.
        saved.Bytes.Zip(onPage.Bytes).Count(b => Math.Abs(b.First - b.Second) > 10).Should().BeLessThan(60);
    }

    [Fact]
    public void AChangedComment_IsDrawnAsItIsNow_AndLongTextStaysInItsBox()
    {
        var f = new MigrationFixture();
        var note = f.Add("<< /Type /Annot /F 4 /Subtype /FreeText /Rect [60 80 140 110] /DA (/Helv 14 Tf 1 0 0 rg) " +
                         "/Contents (one two three four five six seven eight nine ten) >>");
        using var document = Excise.Core.Document.PdfDocument.Open(f.Build("", "", $"/Annots [{note} 0 R]"));
        using (var before = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 }))
        {
            Ink.Count(before, Ink.IsRed).Should().BeGreaterThan(0);
            InkInside(before, 60, 80, 140, 110, "text longer than its box", 1);
        }

        document.GetPage(1).GetAnnotations()[0].RawDictionary.SetString("DA", "/Helv 14 Tf 0 0 1 rg");
        using var after = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
        Ink.Count(after, Ink.IsRed).Should().Be(0);
        Ink.Count(after, Ink.IsBlue).Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("OpenArrow")]
    [InlineData("ClosedArrow")]
    [InlineData("Circle")]
    [InlineData("Square")]
    [InlineData("Diamond")]
    [InlineData("Butt")]
    [InlineData("Slash")]
    public void LineEnding_IsDrawnAtTheStatedEnd(string ending)
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /Line /F 4 /Rect [20 80 180 120] /L [40 100 160 100] " +
                                     $"/C [1 0 0] /LE [/None /{ending}] /BS << /W 2 >> >>");
        var start = Ink.Bounds(bmp, within: (30, 80, 60, 120))!.Value;
        var end = Ink.Bounds(bmp, within: (140, 80, 175, 120))!.Value;
        (start.Top - start.Bottom).Should().BeLessThan(5, "the plain end is only the line");
        (end.Top - end.Bottom).Should().BeGreaterThan(5, ending);
    }

    [Fact]
    public void HighlightOnVerticalText_KeepsToTheLine()
    {
        // The text reads upwards: the first two points of the quad are the left edge.
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /Highlight /F 4 /Rect [90 20 110 180] /C [0 0 1] " +
                                     "/QuadPoints [90 20 90 180 110 20 110 180] >>");
        InkInside(bmp, 90, 16, 110, 184, "the mark overshoots the ends of the line, not its sides", 1);
    }

    // ── free text (§12.5.6.6) ──────────────────────────────────────────────

    [Fact]
    public void FreeText_FillsWithC_BordersInTheDaColour_AndWrapsItsTextFromTheTop()
    {
        using var bmp = RenderAnnots("<< /Type /Annot /Subtype /FreeText /F 4 /Rect [20 40 180 160] /C [1 1 0] " +
                                     "/DA (/Helv 14 Tf 0 0 1 rg) /Contents (one two three four five six seven eight nine ten) >>");
        var bg = Ink.At(bmp, 25, 45);
        ((int)bg.Blue).Should().BeLessThan(40, "/C is the background");
        var blue = Ink.Bounds(bmp, Ink.IsBlue)!.Value;
        blue.Left.Should().BeGreaterThanOrEqualTo(19);
        blue.Right.Should().BeLessThanOrEqualTo(181);
        var border = Ink.At(bmp, 20.5, 100); // the 1 pt border lies inside the rect
        ((int)border.Blue - border.Red).Should().BeGreaterThan(60, $"the border is in the /DA colour, found {border}");
        var text = Ink.Bounds(bmp, Ink.IsBlue, within: (23, 43, 177, 157))!.Value;
        text.Top.Should().BeGreaterThan(140, "the line sits at the top of the box");
        (text.Top - text.Bottom).Should().BeInRange(20, 40, "the text takes two lines (#2876)");
        text.Right.Should().BeLessThanOrEqualTo(177, "inside the rect");
    }

    [Theory]
    [InlineData("/Border [0 0 0]")]
    [InlineData("/Border [0 0 3]")]
    [InlineData("")]
    public void FreeTextWithoutDa_DrawsBlackTextOnItsFilledOrOutlinedRectangle(string border)
    {
        using var filled = RenderAnnots($"<< /Type /Annot /Subtype /FreeText /F 4 /Rect [20 40 180 160] /C [0 0 1] {border} /Contents (x) >>");
        using var outlined = RenderAnnots($"<< /Type /Annot /Subtype /FreeText /F 4 /Rect [20 40 180 160] {border} /Contents (x) >>");
        Ink.IsBlue(Ink.At(filled, 100, 100)).Should().BeTrue(border);
        if (border == "/Border [0 0 0]")
            Ink.IsInk(Ink.At(outlined, 20.5, 100)).Should().BeFalse("a stated zero width draws no border");
        else
            Ink.IsInk(Ink.At(outlined, 20.5, 100)).Should().BeTrue(border);
        Ink.Bounds(outlined, within: (24, 130, 60, 156)).Should().NotBeNull("mutool, Poppler and Ghostscript draw the text (#2876)");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void FreeTextComplexScript_IsShapedAndAlignedInsideTheRect(int q)
    {
        RequireShaping();
        // Hebrew takes the shaping path (#1363); LiberationSans, the bundled
        // Helvetica substitute, carries Hebrew, so no system font is needed.
        using var bmp = RenderAnnots(
            $"<< /Type /Annot /Subtype /FreeText /F 4 /DA (/Helv 16 Tf 1 0 0 rg) /Border [0 0 0] /Q {q} " +
            "/Contents <FEFF05E905DC05D505DD002005E905DC05D505DD> /Rect [20 80 180 140] >>");
        var b = Ink.Bounds(bmp, Ink.IsRed);
        b.Should().NotBeNull();
        b!.Value.Left.Should().BeGreaterThanOrEqualTo(20);
        b.Value.Right.Should().BeLessThanOrEqualTo(180);
        var centre = (b.Value.Left + b.Value.Right) / 2;
        switch (q)
        {
            case 0: b.Value.Left.Should().BeLessThan(30); break;
            case 1: centre.Should().BeApproximately(100, 6); break;
            default: b.Value.Right.Should().BeGreaterThan(170); break;
        }
    }

    [Fact]
    public void FreeTextComplexScript_WrapsLongContentAndClipsAtTheRect()
    {
        RequireShaping();
        var word = "05E905DC05D505DD0020";
        using var bmp = RenderAnnots(
            "<< /Type /Annot /Subtype /FreeText /F 4 /DA (/Helv 16 Tf 2 Tr 1 0 0 rg 1 0 0 RG) /Border [0 0 0] " +
            $"/Contents <FEFF{string.Concat(Enumerable.Repeat(word, 30))}> /Rect [20 80 180 140] >>");
        InkInside(bmp, 20, 80, 180, 140, "clipped to the rect", 0.5);
        var b = Ink.Bounds(bmp)!.Value;
        (b.Top - b.Bottom).Should().BeGreaterThan(40, "more than one line");
    }

    /// <summary>
    /// The complex-script path shapes with HarfBuzz. This test project ships
    /// HarfBuzz's native library for macOS and Windows only (through
    /// SkiaSharp.HarfBuzz), so on Linux there is nothing to shape with and the
    /// renderer reports "shaping unavailable" instead of drawing.
    /// </summary>
    private static void RequireShaping()
    {
        try
        {
            using var buffer = new HarfBuzzSharp.Buffer();
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException)
        {
            Assert.Skip("HarfBuzz's native library is not available on this platform (the test project ships it for macOS and Windows)");
        }
    }

    // ── sticky notes (§12.5.6.4: a fixed-size icon; the text is read in the card it opens, #2455) ──

    [Fact]
    public void StickyNote_DrawsAnIconAtItsRect_AndNothingAtItsPopup()
    {
        var f = new MigrationFixture();
        var popup = f.Add("<< /Type /Annot /Subtype /Popup /Rect [100 20 190 110] >>");
        var note = f.Add($"<< /Type /Annot /Subtype /Text /F 28 /Rect [10 170 27 187] /C [1 1 0] /Popup {popup} 0 R " +
                         "/Contents (A long sticky note whose text is read in the card the icon opens) >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{note} 0 R {popup} 0 R]"));
        InkInside(bmp, 10, 170, 27, 187, "the icon sits at the note's own /Rect; the popup draws nothing at rest", 1);
    }

    [Fact]
    public void StickyNoteIcon_IsAFixedSize_WhateverItsRect()
    {
        using var whole = RenderAnnots("<< /Type /Annot /Subtype /Text /F 4 /Rect [0 0 200 200] /Contents (x) >>");
        using var tiny = RenderAnnots("<< /Type /Annot /Subtype /Text /F 4 /Rect [50 150 50 150] >>");
        InkInside(whole, 0, 200 - 17, 17, 200, "a page-sized /Rect still draws one icon at its top-left", 1);
        InkInside(tiny, 50, 150 - 17, 50 + 17, 150, "a degenerate rect draws the icon at its corner", 1);
    }

    /// <summary>
    /// §12.5.6.4 has a /Text behave as NoRotate (§12.5.3): on a rotated page the icon stays
    /// upright, so its folded corner is top-right on screen, as on an unrotated page.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void StickyNoteIcon_StaysUprightOnARotatedPage(int rotate)
    {
        var f = new MigrationFixture();
        var note = f.Add("<< /Type /Annot /Subtype /Text /F 28 /Rect [80 120 97 137] /Contents (x) >>");
        using var bmp = Render(f.Build("", "", $"/Rotate {rotate} /Annots [{note} 0 R]"),
            new RenderOptions { Dpi = 288, BackgroundColor = SKColors.White });

        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.Red > 245 && c.Green > 245 && c.Blue > 245) continue;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }

        maxX.Should().BeGreaterThan(0, "the icon draws");
        (maxX - minX).Should().BeCloseTo(maxY - minY, 4, "the icon is square");
        static bool Paper(SKColor c) => c.Red > 200 && c.Green > 180 && c.Blue < 160;
        Paper(bmp.GetPixel(minX + 6, minY + 6)).Should().BeTrue("the top-left of the icon is note paper");
        var cornerTip = bmp.GetPixel(maxX - 3, minY + 3);
        (cornerTip.Red > 245 && cornerTip.Green > 245 && cornerTip.Blue > 245).Should().BeTrue(
            $"the folded corner is at the top-right on screen at /Rotate {rotate}: the icon is upright");
    }

    // ── supplied appearances (§12.5.5) ─────────────────────────────────────

    [Fact]
    public void SuppliedAppearance_IsMappedOntoTheRect_ThroughItsMatrix()
    {
        // §12.5.5: BBox transformed by /Matrix, then fitted to /Rect.
        var f = new MigrationFixture();
        var ap = f.AddForm("0 0 10 10", "1 0 0 rg 0 0 10 10 re f", "/Matrix [1 0 0 1 0 0]");
        var rotated = f.AddForm("0 0 20 10", "0 0 1 rg 0 0 20 10 re f", "/Matrix [0 1 -1 0 0 0]");
        var a1 = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [20 20 80 80] /AP << /N {ap} 0 R >> >>");
        var a2 = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [120 120 180 180] /AP << /N {rotated} 0 R >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{a1} 0 R {a2} 0 R]"));
        var red = Ink.Bounds(bmp, Ink.IsRed)!.Value;
        (red.Left, red.Bottom, red.Right, red.Top).Should().Be((20.0, 20.0, 80.0, 80.0));
        var blue = Ink.Bounds(bmp, Ink.IsBlue)!.Value;
        (blue.Left, blue.Bottom, blue.Right, blue.Top).Should().Be((120.0, 120.0, 180.0, 180.0));
    }

    [Fact]
    public void AppearanceState_SelectsTheSubDictionaryEntry()
    {
        var f = new MigrationFixture();
        var on = f.AddForm("0 0 10 10", "1 0 0 rg 0 0 10 10 re f");
        var offAp = f.AddForm("0 0 10 10", "0 0 1 rg 0 0 10 10 re f");
        var widget = f.Add($"<< /Type /Annot /Subtype /Widget /FT /Btn /F 4 /AS /On /Rect [20 20 80 80] /AP << /N << /On {on} 0 R /Off {offAp} 0 R >> >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{widget} 0 R]"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(3600);
        Ink.Count(bmp, Ink.IsBlue).Should().Be(0);
    }

    [Fact]
    public void SuppliedAppearanceWithFontAndPattern_RunsLikePageContent()
    {
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { TextPositioningMigrationTests.Square }, new[] { 1000.0 });
        var pattern = f.AddStream("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >> >>",
            "0 0 1 rg 0 0 5 5 re f");
        var ap = f.AddForm("0 0 100 100", "BT /F1 20 Tf 10 10 Td (A) Tj ET /Pattern cs /P scn 50 50 40 40 re f",
            $"/Resources << /Font << /F1 {font} 0 R >> /Pattern << /P {pattern} 0 R >> >>");
        var annot = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [0 0 100 100] /AP << /N {ap} 0 R >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{annot} 0 R]"));
        Ink.Count(bmp, Ink.IsBlack).Should().Be(400, "the 20 x 20 glyph");
        Ink.Count(bmp, Ink.IsBlue).Should().Be(16 * 25, "16 pattern cells' painted quarters");
    }

    [Fact]
    public void SuppliedAppearance_IgnoresTheAnnotationCA()
    {
        // Table 166: /CA "shall not be used if the annotation has an
        // appearance stream" (#2218).
        var f = new MigrationFixture();
        var ap = f.AddForm("0 0 10 10", "1 0 0 rg 0 0 10 10 re f");
        var annot = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /CA 0.3 /Rect [20 20 80 80] /AP << /N {ap} 0 R >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{annot} 0 R]"));
        Ink.IsRed(Ink.At(bmp, 50, 50)).Should().BeTrue();
        Ink.At(bmp, 50, 50).Green.Should().BeLessThan(10);
    }

    [Fact]
    public void HiddenAndNoViewAnnotations_AreNotDrawn_AndRenderAnnotationsFalseDrawsNone()
    {
        var f = new MigrationFixture();
        var ap = f.AddForm("0 0 10 10", "1 0 0 rg 0 0 10 10 re f");
        var hidden = f.Add($"<< /Type /Annot /Subtype /Square /F 2 /Rect [20 20 80 80] /AP << /N {ap} 0 R >> >>");
        var noView = f.Add($"<< /Type /Annot /Subtype /Square /F 32 /Rect [100 20 160 80] /AP << /N {ap} 0 R >> >>");
        var shown = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [100 100 160 160] /AP << /N {ap} 0 R >> >>");
        var pdf = f.Build("", "", $"/Annots [{hidden} 0 R {noView} 0 R {shown} 0 R]");
        using var bmp = Render(pdf);
        using var none = Render(pdf, new RenderOptions { Dpi = 72, RenderAnnotations = false });
        Ink.Count(bmp, Ink.IsRed).Should().Be(3600);
        Ink.Count(none).Should().Be(0);
    }

    [Fact]
    public void MalformedAppearance_DoesNotStopThePageOrLaterAnnotations()
    {
        var f = new MigrationFixture();
        var bad = f.AddForm("0 0 10 10", "1 0 0 rg 0 0 10 10 re f q q q ] >> ( BT /Nope 9 Tf");
        var good = f.AddForm("0 0 10 10", "0 0 1 rg 0 0 10 10 re f");
        var a1 = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [20 20 80 80] /AP << /N {bad} 0 R >> >>");
        var a2 = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [100 100 160 160] /AP << /N {good} 0 R >> >>");
        using var bmp = Render(f.Build("", "0 1 0 rg 0 180 20 20 re f", $"/Annots [{a1} 0 R {a2} 0 R]"));
        Ink.Count(bmp, Ink.IsGreen).Should().Be(400, "the page content");
        Ink.Count(bmp, Ink.IsBlue).Should().Be(3600, "the annotation after the malformed one");
    }

    // ── supplied appearances are walked content (#2386 step 5) ─────────────

    /// <summary>
    /// A 300x200 page whose one annotation's <c>/AP /N</c> covers the page exactly, so
    /// appearance space is page space. The appearance carries font F1 of <paramref name="kind"/>.
    /// </summary>
    private static (byte[] Pdf, double AdvanceI) AppearancePage(
        string kind, Func<string, string> appearance, string pageContent = "", string group = "", string pageExtra = "")
    {
        var f = new MigrationFixture(300, 200);
        var (font, i, advance) = FontTextMigrationTests.AddFont(f, kind);
        var ap = f.AddForm("0 0 300 200", appearance(i), $"/Resources << /Font << /F1 {font} 0 R >> >> {group}");
        var annot = f.Add($"<< /Type /Annot /Subtype /FreeText /F 4 /Rect [0 0 300 200] /AP << /N {ap} 0 R >> >>");
        return (f.Build("", pageContent, $"/Annots [{annot} 0 R] {pageExtra}"), advance);
    }

    private static string Show(string encoded, int times) =>
        encoded.StartsWith('<') ? "<" + string.Concat(Enumerable.Repeat(encoded[1..^1], times)) + ">" : "(" + new string('I', times) + ")";

    private static void StemsStep(SKBitmap bmp, int count, double step, string because)
    {
        var stems = Ink.RunStarts(bmp, 112);
        stems.Should().HaveCount(count, because);
        for (var n = 1; n < count; n++)
            (stems[n] - stems[n - 1]).Should().BeApproximately(step, 1.5, because);
    }

    [Theory]
    [MemberData(nameof(FontTextMigrationTests.Kinds), MemberType = typeof(FontTextMigrationTests))]
    public void AppearanceText_IsLaidOutBySpecArithmetic_InEveryFontRoute(string kind)
    {
        // §9.4.4 inside an appearance stream, as on the page: the embedded font without
        // /Widths dropped Tc here (#2418) until appearances ran through the walker.
        var (pdf, adv) = AppearancePage(kind, i => $"BT /F1 40 Tf 6 Tc 20 100 Td {Show(i, 3)} Tj ET");
        using var bmp = Render(pdf);
        StemsStep(bmp, 3, adv * 40 / 1000 + 6, $"{kind}: w0 Tfs/1000 + Tc");
    }

    [Fact]
    public void AppearanceText_IgnoresTheTextStateAndCtmThePageLeft()
    {
        // The page ends inside BT with Tc, Tz and a flipped CTM it never restores; the
        // appearance is drawn in default user space from the initial text state (§12.5.5).
        var (pdf, adv) = AppearancePage("embedded-no-widths",
            i => $"BT /F1 40 Tf 20 100 Td {Show(i, 3)} Tj ET",
            pageContent: "1 0 0 -1 0 200 cm BT /F1 9 Tf 30 Tc 50 Tz 3 Tr 5 5 Td");
        using var bmp = Render(pdf);
        StemsStep(bmp, 3, adv * 40 / 1000, "no Tc or Tz from the page");
    }

    [Fact]
    public void AppearanceTextState_DoesNotLeakIntoTheNextAnnotation()
    {
        // The first appearance leaves Tc, Tz and an unbalanced q behind; each appearance is
        // bracketed (§8.10.1), so the second lays out from the initial text state.
        var f = new MigrationFixture(300, 200);
        var (font, i, adv) = FontTextMigrationTests.AddFont(f, "embedded-no-widths");
        var res = $"/Resources << /Font << /F1 {font} 0 R >> >>";
        var first = f.AddForm("0 0 300 200", "q 30 Tc 50 Tz BT /F1 10 Tf 200 20 Td (I) Tj", res);
        var second = f.AddForm("0 0 300 200", $"BT /F1 40 Tf 20 100 Td {Show(i, 3)} Tj ET", res);
        var a1 = f.Add($"<< /Type /Annot /Subtype /FreeText /F 4 /Rect [0 0 300 200] /AP << /N {first} 0 R >> >>");
        var a2 = f.Add($"<< /Type /Annot /Subtype /FreeText /F 4 /Rect [0 0 300 200] /AP << /N {second} 0 R >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{a1} 0 R {a2} 0 R]"));
        StemsStep(bmp, 3, adv * 40 / 1000, "the second appearance starts from Tc 0, Tz 100");
    }

    [Fact]
    public void AppearanceText_ScaledOntoItsRect_KeepsItsSpacing()
    {
        // /BBox 150x100 fitted onto a 300x200 /Rect doubles everything (§12.5.5 Algorithm 8),
        // the walker's text-space offsets included.
        var f = new MigrationFixture(300, 200);
        var (font, i, adv) = FontTextMigrationTests.AddFont(f, "embedded-no-widths");
        var ap = f.AddForm("0 0 150 100", $"BT /F1 20 Tf 3 Tc 10 50 Td {Show(i, 3)} Tj ET",
            $"/Resources << /Font << /F1 {font} 0 R >> >>");
        var annot = f.Add($"<< /Type /Annot /Subtype /FreeText /F 4 /Rect [0 0 300 200] /AP << /N {ap} 0 R >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{annot} 0 R]"));
        StemsStep(bmp, 3, 2 * (adv * 20 / 1000 + 3), "twice (w0 Tfs/1000 + Tc)");
    }

    [Fact]
    public void AppearanceInvokingAForm_WalksTheNestedFormToo()
    {
        // A form the appearance invokes is entered in the same walker (§8.10.1).
        var f = new MigrationFixture(300, 200);
        var (font, i, adv) = FontTextMigrationTests.AddFont(f, "embedded-no-widths");
        var inner = f.AddForm("0 0 300 200", $"BT /F1 40 Tf 6 Tc 20 100 Td {Show(i, 3)} Tj ET",
            $"/Resources << /Font << /F1 {font} 0 R >> >>");
        var ap = f.AddForm("0 0 300 200", "/Fx Do", $"/Resources << /XObject << /Fx {inner} 0 R >> >>");
        var annot = f.Add($"<< /Type /Annot /Subtype /FreeText /F 4 /Rect [0 0 300 200] /AP << /N {ap} 0 R >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{annot} 0 R]"));
        StemsStep(bmp, 3, adv * 40 / 1000 + 6, "w0 Tfs/1000 + Tc in the nested form");
    }

    [Theory]
    [InlineData("/Group << /S /Transparency /CS /DeviceCMYK >>")]
    [InlineData("/Group << /S /Transparency >>")]
    public void DeviceCmykGroupAppearance_DrawnInItsOwnContext_IsStillWalked(string group)
    {
        // On a DeviceCMYK page a CMYK group draws in a child context (#1395); its text is
        // still laid out by the walker.
        var (pdf, adv) = AppearancePage("embedded-no-widths",
            i => $"0 0 0 1 k BT /F1 40 Tf 6 Tc 20 100 Td {Show(i, 3)} Tj ET",
            group: group, pageExtra: "/Group << /S /Transparency /CS /DeviceCMYK >>");
        using var bmp = Render(pdf);
        StemsStep(bmp, 3, adv * 40 / 1000 + 6, "w0 Tfs/1000 + Tc in a CMYK group");
    }

    [Fact]
    public void DeviceCmykGroupForm_InPageContent_IsWalked()
    {
        var f = new MigrationFixture(300, 200);
        var (font, i, adv) = FontTextMigrationTests.AddFont(f, "embedded-no-widths");
        var form = f.AddForm("0 0 300 200", $"0 0 0 1 k BT /F1 40 Tf 6 Tc 20 100 Td {Show(i, 3)} Tj ET",
            $"/Resources << /Font << /F1 {font} 0 R >> >> /Group << /S /Transparency /CS /DeviceCMYK >>");
        using var bmp = Render(f.Build($"/XObject << /Fm {form} 0 R >>", "/Fm Do",
            pageExtra: "/Group << /S /Transparency /CS /DeviceCMYK >>"));
        StemsStep(bmp, 3, adv * 40 / 1000 + 6, "w0 Tfs/1000 + Tc in a CMYK group form");
    }
}
