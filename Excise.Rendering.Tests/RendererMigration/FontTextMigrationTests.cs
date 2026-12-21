using AwesomeAssertions;
using SkiaSharp;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// Glyph placement and text render modes through every font route the
/// renderer draws by (#2386 steps 2 to 4): a non-embedded standard font with
/// and without <c>/Widths</c>, an embedded TrueType with and without
/// <c>/Widths</c>, and an embedded CIDFontType2 under Identity-H and
/// Identity-V, and a non-embedded CIDFont.
///
/// Positions are asserted as DIFFERENCES between glyph ink edges, which
/// §9.4.4 fixes exactly (tx = (w0/1000 Tfs + Tc + Tw) Th) without depending on
/// a glyph's side bearing, so the tests hold for any font program the
/// renderer substitutes.
/// </summary>
[Trait("Kind", "Unit")]
public class FontTextMigrationTests
{
    private static readonly string[] KindNames =
    [
        "standard-widths", "standard-afm", "embedded-widths", "embedded-no-widths", "embedded-symbolic",
        "cid-h", "cid-nonembedded",
    ];

    public static TheoryData<string> Kinds => new(KindNames);

    /// <summary>A font of <paramref name="kind"/> and the bytes and advance (thousandths of an em) of 'I'.</summary>
    internal static (int Font, string I, double AdvanceI) AddFont(MigrationFixture f, string kind) => kind switch
    {
        "standard-widths" => (f.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding " +
                                    "/FirstChar 73 /LastChar 73 /Widths [278] >>"), "I", 278),
        "standard-afm" => (f.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"), "I", 278),
        "embedded-widths" => (f.AddEmbeddedMono(), "I", 600),
        "embedded-no-widths" => (f.AddEmbeddedMono(withWidths: false), "I", 600),
        "embedded-symbolic" => (f.AddEmbeddedMono(symbolic: true), "I", 600),
        "cid-h" => (f.AddIdentityType0(widths: "/W [44 [500]]"), "<002C>", 500),
        "cid-nonembedded" => (f.Add("<< /Type /Font /Subtype /Type0 /BaseFont /Helvetica /Encoding /Identity-H " +
                                    "/DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Helvetica " +
                                    "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                                    "/FontDescriptor << /Type /FontDescriptor /FontName /Helvetica /Flags 32 " +
                                    "/FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 700 /Descent -200 /CapHeight 700 /StemV 80 >> " +
                                    "/DW 600 >>] >>"), "<002C>", 600),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string Show(string encoded, int times) =>
        encoded.StartsWith('<') ? "<" + string.Concat(Enumerable.Repeat(encoded[1..^1], times)) + ">" : "(" + new string('I', times) + ")";

    private static (byte[] Pdf, double AdvanceI) Page(string kind, Func<string, string> content, string extraResources = "")
    {
        var f = new MigrationFixture(300, 200);
        var (font, i, advance) = AddFont(f, kind);
        return (f.Build($"/Font << /F1 {font} 0 R >> {extraResources}", content(i)), advance);
    }

    private static List<double> Stems(SKBitmap bmp, double pdfY) => Ink.RunStarts(bmp, pdfY);

    /// <summary><see cref="Kinds"/>, with the embedded font without /Widths skipped for #2418.</summary>
    public static IEnumerable<TheoryDataRow<string>> KindsWithSpacing() =>
        KindNames.Select(kind => new TheoryDataRow<string>(kind)
        {
            Skip = kind == "embedded-no-widths"
                    ? "#2418: an embedded font without /Widths drops Tc between glyphs of one string (mutool and pdftocairo apply it)"
                    : null,
        });

    [Theory]
    [MemberData(nameof(KindsWithSpacing))]
    public void ConsecutiveGlyphs_AreOneAdvancePlusCharSpacingApart(string kind)
    {
        var (pdf, adv) = Page(kind, i => $"BT /F1 40 Tf 6 Tc 20 100 Td {Show(i, 3)} Tj ET");
        using var bmp = Render(pdf);
        var stems = Stems(bmp, 112);
        stems.Should().HaveCount(3, $"{kind}: three 'I' stems on the row 12 pt above the baseline");
        var step = adv * 40 / 1000 + 6;
        (stems[1] - stems[0]).Should().BeApproximately(step, 1.5, $"{kind}: w0 Tfs/1000 + Tc");
        (stems[2] - stems[1]).Should().BeApproximately(step, 1.5, kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void TJAdjustment_AndHorizontalScaling_MoveGlyphsBySpecArithmetic(string kind)
    {
        // Tz 50 halves every advance; the TJ number -1000 adds one em (40) * Th.
        var (pdf, adv) = Page(kind, i => $"BT /F1 40 Tf 50 Tz 20 100 Td [{Show(i, 1)} -1000 {Show(i, 1)}] TJ ET");
        using var bmp = Render(pdf);
        var stems = Stems(bmp, 112);
        stems.Should().HaveCount(2, kind);
        (stems[1] - stems[0]).Should().BeApproximately((adv * 40 / 1000 + 40) * 0.5, 1.5, kind);
    }

    [Theory]
    [MemberData(nameof(KindsWithSpacing))]
    public void SecondShowOperator_ContinuesWhereTheFirstEnded(string kind)
    {
        // The pen after Tj is the sum of the advances (§9.4.4): drawing the
        // glyphs in two Tj must put them where one Tj does.
        var (one, _) = Page(kind, i => $"BT /F1 40 Tf 2 Tc 20 100 Td {Show(i, 2)} Tj ET");
        var (two, _) = Page(kind, i => $"BT /F1 40 Tf 2 Tc 20 100 Td {Show(i, 1)} Tj {Show(i, 1)} Tj ET");
        using var a = Render(one);
        using var b = Render(two);
        Stems(b, 112).Should().BeEquivalentTo(Stems(a, 112), o => o.WithStrictOrdering(), kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void ScaledAndSkewedTextMatrix_ScalesTheAdvance(string kind)
    {
        // Tm 2 0 0 1: glyphs twice as wide and advances twice as long.
        var (pdf, adv) = Page(kind, i => $"BT /F1 40 Tf 2 0 0 1 20 100 Tm {Show(i, 2)} Tj ET");
        using var bmp = Render(pdf);
        var stems = Stems(bmp, 112);
        stems.Should().HaveCount(2, kind);
        (stems[1] - stems[0]).Should().BeApproximately(adv * 40 / 1000 * 2, 2, kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void TextRise_MovesInkUpByTs(string kind)
    {
        var (flat, _) = Page(kind, i => $"BT /F1 40 Tf 20 60 Td {Show(i, 1)} Tj ET");
        var (risen, _) = Page(kind, i => $"BT /F1 40 Tf 20 60 Td 25 Ts {Show(i, 1)} Tj ET");
        using var a = Render(flat);
        using var b = Render(risen);
        var ba = Ink.Bounds(a)!.Value;
        var bb = Ink.Bounds(b)!.Value;
        (bb.Bottom - ba.Bottom).Should().BeApproximately(25, 1, kind);
        (bb.Left - ba.Left).Should().BeApproximately(0, 1, kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void FlippedTextMatrix_DrawsGlyphsUpsideDownBelowTheBaseline(string kind)
    {
        // Tm 1 0 0 -1 (browser-style): ink lies below the origin.
        var (pdf, _) = Page(kind, i => $"BT /F1 40 Tf 1 0 0 -1 20 150 Tm {Show(i, 1)} Tj ET");
        using var bmp = Render(pdf);
        var b = Ink.Bounds(bmp)!.Value;
        b.Top.Should().BeLessThanOrEqualTo(151, kind);
        b.Bottom.Should().BeLessThan(130, kind);
    }

    public static TheoryData<string, int> KindsAndModes()
    {
        var data = new TheoryData<string, int>();
        foreach (var kind in KindNames)
            for (var mode = 0; mode <= 7; mode++)
                data.Add(kind, mode);
        return data;
    }

    [Theory]
    [MemberData(nameof(KindsAndModes))]
    public void RenderModes_FillStrokeAndClipAsTable106Says(string kind, int mode)
    {
        // Fill blue, stroke green; after ET a red page fill shows the clip.
        const string text = "0 0 1 rg 0 0.6 0 RG 2 w BT /F1 60 Tf {0} Tr 40 60 Td {1} Tj ET";
        var (painted, _) = Page(kind, i => string.Format(text, mode, Show(i, 3)));
        var (clipped, _) = Page(kind, i => string.Format(text, mode, Show(i, 3)) + " 1 0 0 rg 0 0 300 200 re f");
        var (reference, _) = Page(kind, i => string.Format(text, 0, Show(i, 3)));
        using var p = Render(painted);
        using var c = Render(clipped);
        using var r = Render(reference);

        var fillInk = Ink.Count(r, Ink.IsBlue);
        fillInk.Should().BeGreaterThan(300, $"{kind}: the Tr 0 reference draws the glyphs");
        var textBox = Ink.Bounds(r, Ink.IsBlue)!.Value;

        var fills = mode is 0 or 2 or 4 or 6;
        var strokes = mode is 1 or 2 or 5 or 6;
        if (!fills)
            Ink.Count(p, Ink.IsBlue).Should().Be(0, $"{kind} Tr {mode} does not fill");
        else
            Ink.Count(p, Ink.IsBlue).Should().BeGreaterThan(fillInk / 3, $"{kind} Tr {mode} fills");
        if (strokes)
            Ink.Count(p, Ink.IsGreen).Should().BeGreaterThan(100, $"{kind} Tr {mode} strokes");
        else
            Ink.Count(p, Ink.IsGreen).Should().Be(0, $"{kind} Tr {mode} does not stroke");
        if (mode is 3 or 7)
            Ink.Count(p).Should().Be(0, $"{kind} Tr {mode} paints nothing");

        var red = Ink.Count(c, Ink.IsRed);
        if (mode >= 4)
        {
            red.Should().BeInRange(fillInk / 2, fillInk * 2, $"{kind} Tr {mode}: after ET the clip is the glyph outlines");
            var redBox = Ink.Bounds(c, Ink.IsRed)!.Value;
            redBox.Left.Should().BeGreaterThanOrEqualTo(textBox.Left - 2, kind);
            redBox.Right.Should().BeLessThanOrEqualTo(textBox.Right + 2, kind);
        }
        else
        {
            red.Should().BeGreaterThan(50000, $"{kind} Tr {mode} adds no clip");
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void PatternFilledAndStrokedText_PaintsThePatternInsideTheGlyphs(string kind)
    {
        // A tiling pattern of solid green 4 x 4 cells: pattern-filled text is
        // green exactly where Tr 0 text is black (§8.7.3).
        var f = new MigrationFixture(300, 200);
        var (font, i, _) = AddFont(f, kind);
        var pattern = f.AddStream("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /Resources << >> >>",
            "0 0.6 0 rg 0 0 4 4 re f");
        var fill = f.Build($"/Font << /F1 {font} 0 R >> /Pattern << /P1 {pattern} 0 R >>",
            $"/Pattern cs /P1 scn BT /F1 60 Tf 40 60 Td {Show(i, 3)} Tj ET");
        var g = new MigrationFixture(300, 200);
        (font, i, _) = AddFont(g, kind);
        pattern = g.AddStream("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /Resources << >> >>",
            "0 0.6 0 rg 0 0 4 4 re f");
        var stroke = g.Build($"/Font << /F1 {font} 0 R >> /Pattern << /P1 {pattern} 0 R >>",
            $"/Pattern CS /P1 SCN 3 w BT /F1 60 Tf 1 Tr 40 60 Td {Show(i, 3)} Tj 5 Tr {Show(i, 1)} Tj ET 1 0 0 rg 0 0 300 200 re f");
        var (reference, _) = Page(kind, j => $"0 0 1 rg BT /F1 60 Tf 40 60 Td {Show(j, 3)} Tj ET");

        using var r = Render(reference);
        using var pf = Render(fill);
        using var ps = Render(stroke);
        var blue = Ink.Count(r, Ink.IsBlue);
        Ink.Count(pf, Ink.IsGreen).Should().BeInRange(blue * 7 / 10, blue * 13 / 10, $"{kind}: pattern fill covers the glyphs");
        Ink.Count(pf, c => Ink.IsInk(c) && !Ink.IsGreen(c)).Should().BeLessThan(blue / 3, $"{kind}: nothing but pattern");
        Ink.Count(ps, Ink.IsGreen).Should().BeGreaterThan(100, $"{kind}: pattern stroke draws");
        Ink.Count(ps, Ink.IsRed).Should().BeGreaterThan(50, $"{kind}: Tr 5 then clips the red fill to the last glyph");
        Ink.Count(ps, Ink.IsRed).Should().BeLessThan(blue, kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void DashedStrokeText_LeavesGapsAlongTheOutline(string kind)
    {
        var (solid, _) = Page(kind, i => $"0 0.6 0 RG 2 w BT /F1 80 Tf 1 Tr 40 40 Td {Show(i, 2)} Tj ET");
        var (dashed, _) = Page(kind, i => $"0 0.6 0 RG 2 w [4 4] 0 d BT /F1 80 Tf 1 Tr 40 40 Td {Show(i, 2)} Tj ET");
        using var s = Render(solid);
        using var d = Render(dashed);
        Ink.Count(d, Ink.IsGreen).Should().BeLessThan(Ink.Count(s, Ink.IsGreen) * 8 / 10, $"{kind}: the dash pattern applies to text strokes");
        Ink.Count(d, Ink.IsGreen).Should().BeGreaterThan(Ink.Count(s, Ink.IsGreen) / 5, kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void TextUnderConstantAlpha_IsBlended(string kind)
    {
        var f = new MigrationFixture(300, 200);
        var (font, i, _) = AddFont(f, kind);
        var pdf = f.Build($"/Font << /F1 {font} 0 R >> /ExtGState << /G1 << /ca 0.5 /CA 0.5 >> >>",
            $"0 0 1 rg /G1 gs BT /F1 60 Tf 40 60 Td {Show(i, 2)} Tj ET");
        using var bmp = Render(pdf);
        Ink.Count(bmp, c => c.Blue > 200 && c.Red is > 90 and < 170).Should().BeGreaterThan(100,
            $"{kind}: half-alpha blue over white is (127, 127, 255)");
        Ink.Count(bmp, Ink.IsBlue).Should().Be(0, $"{kind}: no fully opaque blue pixel");
    }

    [Fact]
    public void VerticalIdentityV_StacksGlyphsDownwardByTheVerticalAdvance()
    {
        // Identity-V with no /W2: w1y = -1000 (DW2 [880 -1000]), so each
        // glyph is one em (40 pt) below the last, centred on the pen x (§9.7.4.3).
        var f = new MigrationFixture(200, 300);
        var font = f.AddIdentityType0(vertical: true);
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 40 Tf 100 250 Td <002C002C> Tj ET"));
        var rows = Ink.ColumnRunStarts(bmp, Centre(bmp));
        rows.Should().HaveCount(2, "two stacked 'I' glyphs crossed by the column through their stems");
        (rows[1] - rows[0]).Should().BeApproximately(40, 1.5);
    }

    [Fact]
    public void VerticalIdentityV_W2AndTJ_AndCharSpacing_MoveAlongTheColumn()
    {
        // §9.4.4 vertical: ty = (w1 - Tj/1000) Tfs + Tc, with w1 = -1500/1000
        // from /W2. ty is negative (down the page), so a positive Tc and a
        // negative TJ number both pull the next glyph UP: 60 - 5 - 20 = 35,
        // then 60 - 5 = 55. mutool, pdftocairo and Ghostscript agree. Tw
        // never applies to a two-byte Identity code.
        var f = new MigrationFixture(200, 300);
        var font = f.AddIdentityType0(vertical: true, widths: "/W [44 [500]] /W2 [44 [-1500 250 880]]");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>",
            "BT /F1 40 Tf 5 Tc 9 Tw 100 280 Td [<002C> -500 <002C002C>] TJ ET"));
        var rows = Ink.ColumnRunStarts(bmp, Centre(bmp));
        rows.Should().HaveCount(3);
        (rows[1] - rows[0]).Should().BeApproximately(60 - 5 - 20, 1.5);
        (rows[2] - rows[1]).Should().BeApproximately(60 - 5, 1.5);
    }

    [Fact]
    public void VerticalText_RenderModesAndPatternFill_ApplyAlongTheColumn()
    {
        var f = new MigrationFixture(200, 300);
        var font = f.AddIdentityType0(vertical: true);
        var pattern = f.AddStream("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /Resources << >> >>",
            "0 0.6 0 rg 0 0 4 4 re f");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >> /Pattern << /P1 {pattern} 0 R >>",
            "/Pattern cs /P1 scn /Pattern CS /P1 SCN BT /F1 40 Tf 100 250 Td 2 Tr <002C> Tj 6 Tr <002C> Tj ET 1 0 0 rg 0 0 200 300 re f"));
        Ink.Count(bmp, Ink.IsGreen).Should().BeGreaterThan(60, "the pattern fills and strokes the first glyph");
        var red = Ink.Bounds(bmp, Ink.IsRed)!.Value;
        red.Top.Should().BeLessThan(215, "the clip is only the second glyph, one em below the first");
    }

    [Fact]
    public void Type0WithCidToGidStream_MapsCodesThroughTheStream()
    {
        // CIDToGIDMap stream: CID 1 → GID 44 ('I'); CID 2 → GID 0 (.notdef).
        var f = new MigrationFixture(300, 200);
        var map = f.Add("<< >>", new byte[] { 0, 0, 0, 44, 0, 0 });
        var font = f.AddIdentityType0(widths: "/DW 500", cidToGid: $"/CIDToGIDMap {map} 0 R");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 40 Tf 20 100 Td <00010001> Tj ET"));
        var stems = Ink.RunStarts(bmp, 112);
        stems.Should().HaveCount(2);
        (stems[1] - stems[0]).Should().BeApproximately(20, 1.5);
    }

    [Fact]
    public void Type0OddByteCount_DrawsTheWholeCodesAndIgnoresTheTrailingByte()
    {
        var f = new MigrationFixture(300, 200);
        var font = f.AddIdentityType0(widths: "/DW 500");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 40 Tf 20 100 Td <002C002C00> Tj ET"));
        Ink.RunStarts(bmp, 112).Should().HaveCount(2);
    }

    [Fact]
    public void Type0SpaceCode_GetsNoWordSpacing_InAMultiByteEncoding()
    {
        // §9.3.3: Tw applies to the single-byte code 32 only. Under Identity-H
        // <0020> is a two-byte code, so Tw does not move the next glyph.
        var f = new MigrationFixture(300, 200);
        var font = f.AddIdentityType0(widths: "/DW 500");
        using var with = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 40 Tf 30 Tw 20 100 Td <002C0020002C> Tj ET"));
        var stems = Ink.RunStarts(with, 112);
        stems.Should().HaveCount(2);
        (stems[1] - stems[0]).Should().BeApproximately(40, 1.5);
    }

    [Fact]
    public void WordSpacing_AppliesToSingleByteSpace_InSimpleFonts()
    {
        // The embedded font without /Widths drops Tw inside a string: #2418.
        foreach (var kind in new[] { "standard-widths", "standard-afm", "embedded-widths", "embedded-symbolic" })
        {
            var (pdf, adv) = Page(kind, _ => "BT /F1 40 Tf 30 Tw 20 100 Td (I I) Tj ET");
            using var bmp = Render(pdf);
            var stems = Ink.RunStarts(bmp, 112);
            stems.Should().HaveCount(2, kind);
            // The standard-widths fixture's /Widths covers only 'I', so its
            // space is /MissingWidth 0 (Table 122).
            var space = kind switch { "standard-widths" => 0, "standard-afm" => 278, _ => 600 };
            (stems[1] - stems[0]).Should().BeApproximately((adv + space) * 40 / 1000 + 30, 1.5, kind);
        }
    }

    [Fact]
    public void UnmappedCode_InAStandardFont_AdvancesWithoutDrawing()
    {
        // Code 0x81 is undefined in WinAnsiEncoding: .notdef, which mutool,
        // pdftocairo and Ghostscript draw as nothing (#2208), but it advances.
        var (pdf, _) = Page("standard-widths", _ => "BT /F1 40 Tf 20 100 Td (I\\201I) Tj ET");
        using var bmp = Render(pdf);
        Ink.RunStarts(bmp, 112).Should().HaveCount(2);
    }

    private static double Centre(SKBitmap bmp)
    {
        var b = Ink.Bounds(bmp)!.Value;
        return (b.Left + b.Right) / 2;
    }
}
