using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Renderer.RendererTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Type 3 font glyph procedures: d0 and d1.
/// </summary>
[Trait("Kind", "Unit")]
public class Type3FontOperatorRenderTests
{
    #region Type 3 Font Operators (d0, d1)

    [Fact]
    public void RenderPage_Type3Font_RendersCharProcPathGlyph()
    {
        // Arrange
        var pdfData = CreatePdfWithType3Glyph(
            pageContent: "1 0 0 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcContent: "500 0 0 0 500 700 d1 0 0 500 700 re f");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - glyph A is a 12pt x 16.8pt red rectangle at (100, 120).
        var pixelX = (int)(106 * 150 / 72);
        var pixelY = bitmap.Height - (int)(128 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeGreaterThan(180);
        pixel.Green.Should().BeLessThan(80);
        pixel.Blue.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_Type3Font_NonDefaultFontMatrixScalesGlyphSpace()
    {
        var pdfData = CreatePdfWithType3Glyph(
            pageContent: "0 0 1 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcContent: "500 0 0 0 500 700 d1 0 0 500 700 re f",
            fontMatrix: "[0.002 0 0 0.002 0 0]");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var insideExpandedGlyph = bitmap.GetPixel((int)(122 * 150 / 72), bitmap.Height - (int)(138 * 150 / 72));
        insideExpandedGlyph.Blue.Should().BeGreaterThan(180,
            "the Type 3 FontMatrix should be applied before the glyph path is painted");
        insideExpandedGlyph.Red.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_Type3Font_CharProcUsesFontResourcesForImageGlyph()
    {
        var pdfData = CreatePdfWithType3ImageGlyph();
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        CountDarkPixels(bitmap, new SKRectI(
                (int)(101 * 150 / 72),
                bitmap.Height - (int)(131 * 150 / 72),
                (int)(110 * 150 / 72),
                bitmap.Height - (int)(122 * 150 / 72)))
            .Should().BeGreaterThan(30,
                "Type 3 CharProcs must resolve image XObjects from the font /Resources dictionary");
    }

    [Fact]
    public void RenderPage_Type3Font_d0ColoredGlyph_HonorsCharProcColor()
    {
        // A d0 (colored) glyph description supplies its own colour: the CharProc's
        // colour operators apply (ISO 32000-1 §9.6.5). The page sets blue text,
        // but the CharProc sets red, so the glyph must render RED.
        var pdfData = CreatePdfWithType3Glyph(
            pageContent: "0 0 1 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcContent: "500 0 d0 1 0 0 rg 0 0 500 700 re f");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var pixel = bitmap.GetPixel((int)(106 * 150 / 72), bitmap.Height - (int)(128 * 150 / 72));
        pixel.Red.Should().BeGreaterThan(180,
            "a colored (d0) Type 3 glyph must honour its own CharProc colour operators");
        pixel.Blue.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_Type3Font_d1UncoloredGlyph_IgnoresCharProcColor_PaintsInTextColor()
    {
        // A d1 (uncolored) glyph description is a shape/mask only: colour operators
        // inside the CharProc are IGNORED and the glyph is painted with the fill
        // colour in effect in the text object (ISO 32000-1 §9.6.5, Table 113).
        // The page sets blue text; the CharProc tries to set red — the glyph must
        // render BLUE, not red. (Without the d1 colour-lock this renders red.)
        var pdfData = CreatePdfWithType3Glyph(
            pageContent: "0 0 1 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcContent: "500 0 0 0 500 700 d1 1 0 0 rg 0 0 500 700 re f");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var pixel = bitmap.GetPixel((int)(106 * 150 / 72), bitmap.Height - (int)(128 * 150 / 72));
        pixel.Blue.Should().BeGreaterThan(180,
            "an uncolored (d1) Type 3 glyph must paint in the text object's fill colour");
        pixel.Red.Should().BeLessThan(80,
            "the CharProc's own colour operator must be ignored for a d1 glyph");
    }

    [Fact]
    public void RenderPage_Type3Font_d1ImageMaskXObjectGlyph_PaintsInTextFillColor()
    {
        // ISO 32000-1 §9.6.5: an uncolored (d1) glyph description may paint an
        // /ImageMask image, and the mask must be painted with the fill colour
        // in effect in the TEXT object — the d1 colour-lock applies to image
        // paint exactly as it does to path paint. The page sets red text; the
        // CharProc tries to switch to blue before painting the mask — the
        // glyph must render RED.
        var pdfData = CreatePdfWithType3ImageGlyph(
            pageContent: "0.9 0 0 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcContent: "500 0 0 0 500 500 d1 0 0 1 rg q 500 0 0 500 0 0 cm /Im1 Do Q",
            imageDict: "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ImageMask true /BitsPerComponent 1 /Length 1 >>",
            imageByte: 0x00);
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var pixel = Type3PixelAtPt(bitmap, 106, 126);
        pixel.Red.Should().BeGreaterThan(180,
            "an ImageMask painted by a d1 glyph must use the text object's fill colour");
        pixel.Blue.Should().BeLessThan(80,
            "the CharProc's own colour operator must stay suppressed for image paint under d1");
    }

    [Fact]
    public void RenderPage_Type3Font_d1InlineImageMaskGlyph_PaintsInTextFillColor()
    {
        // Same d1 colour-lock, but through the classic Type 3 bitmap-font
        // carrier: an INLINE image mask (BI /IM true ... ID ... EI) in the
        // CharProc. Sample bit 0 paints under the default /Decode [0 1], so
        // the single 0x00 byte inks the whole unit square.
        var pdfData = CreateType3FixturePdf(
            pageContent: "0.9 0 0 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcs: new[] { ("A",
                "500 0 0 0 500 700 d1 0 0 1 rg q 500 0 0 700 0 0 cm BI /IM true /W 1 /H 1 /BPC 1 ID \0 EI Q") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var pixel = Type3PixelAtPt(bitmap, 106, 128);
        pixel.Red.Should().BeGreaterThan(180,
            "an inline image mask painted by a d1 glyph must use the text object's fill colour");
        pixel.Blue.Should().BeLessThan(80,
            "the CharProc's own colour operator must stay suppressed for inline image paint under d1");
    }

    [Fact]
    public void RenderPage_Type3Font_d0ImageMaskGlyph_HonorsCharProcColor()
    {
        // d0 control: a COLORED glyph description's colour operators apply, so
        // the same ImageMask paints in the CharProc's own colour (blue), not
        // the page's red text colour.
        var pdfData = CreatePdfWithType3ImageGlyph(
            pageContent: "0.9 0 0 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcContent: "500 0 d0 0 0 1 rg q 500 0 0 500 0 0 cm /Im1 Do Q",
            imageDict: "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ImageMask true /BitsPerComponent 1 /Length 1 >>",
            imageByte: 0x00);
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var pixel = Type3PixelAtPt(bitmap, 106, 126);
        pixel.Blue.Should().BeGreaterThan(180,
            "a colored (d0) glyph's ImageMask paints in the CharProc's own colour");
        pixel.Red.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_Type3Font_d0ColoredImageGlyph_KeepsImageOwnColor()
    {
        // d0 control with a real (non-mask) image: the image's own samples are
        // painted as-is — a DeviceGray black pixel stays black even though the
        // page's text fill colour is red.
        var pdfData = CreatePdfWithType3ImageGlyph(
            pageContent: "0.9 0 0 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcContent: "500 0 d0 q 500 0 0 500 0 0 cm /Im1 Do Q");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var pixel = Type3PixelAtPt(bitmap, 106, 126);
        pixel.Red.Should().BeLessThan(80,
            "a colored (d0) glyph's non-mask image keeps its own sample colours");
        pixel.Green.Should().BeLessThan(80);
        pixel.Blue.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_Type3Font_d1BBox_ClipsGlyphDescription()
    {
        // ISO 32000-1 §9.6.5, Table 113: d1's llx/lly/urx/ury declare the glyph
        // bounding box, which must enclose the entire glyph — marks outside it
        // are undefined, and reference renderers (pdftocairo, Ghostscript) clip
        // to it. Here the bbox is 300x300 glyph units (7.2pt at 24pt font) but
        // the CharProc paints a 500x700 rect (12 x 16.8pt): everything outside
        // the declared box must be clipped away.
        var pdfData = CreatePdfWithType3Glyph(
            pageContent: "0 0 0 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcContent: "500 0 0 0 300 300 d1 0 0 500 700 re f");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var inside = bitmap.GetPixel((int)(103 * 150 / 72), bitmap.Height - (int)(123 * 150 / 72));
        inside.Red.Should().BeLessThan(100,
            "the glyph must still paint inside its declared d1 bounding box");
        var aboveBox = bitmap.GetPixel((int)(104 * 150 / 72), bitmap.Height - (int)(132 * 150 / 72));
        aboveBox.Red.Should().BeGreaterThan(200,
            "marks above the declared d1 bounding box must be clipped away");
        var rightOfBox = bitmap.GetPixel((int)(110 * 150 / 72), bitmap.Height - (int)(123 * 150 / 72));
        rightOfBox.Red.Should().BeGreaterThan(200,
            "marks right of the declared d1 bounding box must be clipped away");
    }

    [Fact]
    public void RenderPage_Type3Font_d1AllZeroBBox_DoesNotClip()
    {
        // An all-zero d1 bounding box declares no bounds (poppler and mutool
        // render the glyph in full; treating it as a real box would blank every
        // glyph). The full 500x700 rect must survive.
        var pdfData = CreatePdfWithType3Glyph(
            pageContent: "0 0 0 rg BT /F1 24 Tf 100 120 Td <41> Tj ET",
            charProcContent: "500 0 0 0 0 0 d1 0 0 500 700 re f");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var topOfRect = bitmap.GetPixel((int)(104 * 150 / 72), bitmap.Height - (int)(132 * 150 / 72));
        topOfRect.Red.Should().BeLessThan(100,
            "an all-zero d1 bbox declares no bounds and must not clip the glyph");
    }

    [Fact]
    public void RenderPage_Type3Font_MissingWidths_AdvancesByCharProcWx()
    {
        // No /Widths at all: the advance must come from the CharProc's leading
        // d0 operator (wx = 500 glyph units = 12pt at 24pt font). The glyph
        // paints a 400-unit (9.6pt) wide rect, so two 'A's must sit at
        // x [100..109.6] and [112..121.6] with a clean gap between them.
        // (Ghostscript advances by wx here; poppler and mutool substitute
        // other fallbacks — wx is the glyph's declared metric per §9.6.5.)
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 24 Tf 100 120 Td <4141> Tj ET",
            new[] { ("A", "500 0 d0 0 0 400 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var secondGlyph = bitmap.GetPixel((int)(116 * 150 / 72), bitmap.Height - (int)(128 * 150 / 72));
        secondGlyph.Red.Should().BeLessThan(100,
            "without /Widths the second glyph must advance by the d0 wx metric (500 units = 12pt)");
        var gap = bitmap.GetPixel((int)(110.8 * 150 / 72), bitmap.Height - (int)(128 * 150 / 72));
        gap.Red.Should().BeGreaterThan(200,
            "the 2.4pt gap between wx-advanced glyphs must stay unpainted (a zero advance would overlap them)");
        var beyond = bitmap.GetPixel((int)(124 * 150 / 72), bitmap.Height - (int)(128 * 150 / 72));
        beyond.Red.Should().BeGreaterThan(200,
            "the advance must be wx (500), not a larger bbox-derived fallback");
    }

    [Fact]
    public void RenderPage_Type3Font_NonzeroWyOperand_IsIgnored_GlyphsStayOnBaseline()
    {
        // ISO 32000-1 Table 113: d0/d1's wy operand "shall be 0" — Type 3
        // fonts are simple fonts, always written horizontally (vertical
        // writing exists only through Type 0 composite fonts, and Table 117
        // limits CIDFont subtypes to CIDFontType0/2, so a Type 3 font can
        // never be a vertical descendant). A nonzero wy is therefore
        // spec-invalid dead weight: with the required /Widths present,
        // pdftocairo, Ghostscript AND mutool all keep the second glyph on
        // the baseline (probed 2026-07; only gs's PostScript setcharwidth
        // heritage consumes wy, and only in the doubly-malformed
        // missing-/Widths case where the three references already disagree
        // with each other). excise ignores wy and advances by wx alone.
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 24 Tf 100 120 Td <4141> Tj ET",
            new[] { ("A", "500 300 d0 0 0 400 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var secondGlyphBaseline = Type3PixelAtPt(bitmap, 116, 121.5);
        secondGlyphBaseline.Red.Should().BeLessThan(100,
            "a nonzero (spec-invalid) wy must not lift the second glyph off the baseline");
        var raisedPosition = Type3PixelAtPt(bitmap, 116, 139);
        raisedPosition.Red.Should().BeGreaterThan(200,
            "nothing may paint where a wy-advanced (raised) second glyph would sit");
    }

    [Fact]
    public void RenderPage_Type3Font_WidthsOverridesCharProcWx()
    {
        // /Widths [250] disagrees with the CharProc's d0 wx (500). ISO 32000-1
        // §9.6.5: when the two are inconsistent, /Widths shall be used. The
        // glyph paints a 200-unit (4.8pt) rect; with the 250-unit (6pt)
        // advance the second 'A' spans x [106..110.8]. A wx-based advance
        // would put it at [112..116.8] instead. pdftocairo and Ghostscript
        // both take /Widths here.
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 24 Tf 100 120 Td <4141> Tj ET",
            new[] { ("A", "500 0 d0 0 0 200 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [250] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var secondGlyph = bitmap.GetPixel((int)(108 * 150 / 72), bitmap.Height - (int)(128 * 150 / 72));
        secondGlyph.Red.Should().BeLessThan(100,
            "/Widths (250) must supply the advance when it covers the code");
        var wxPosition = bitmap.GetPixel((int)(114 * 150 / 72), bitmap.Height - (int)(128 * 150 / 72));
        wxPosition.Red.Should().BeGreaterThan(200,
            "/Widths overrides an inconsistent d0 wx (500) — nothing may paint at the wx-advanced position");
    }

    [Fact]
    public void RenderPage_Type3Font_MissingCharProc_SkipsGlyphButStillAdvances()
    {
        // Code 65 ('A') is mapped by /Encoding but has no /CharProcs entry:
        // the glyph paints nothing, but the /Widths advance still applies so
        // the following 'B' lands at its correct position (x = 112pt).
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 24 Tf 100 120 Td <4142> Tj ET",
            new[] { ("B", "500 0 d0 0 0 400 700 re f") },
            encodingDifferences: "65 /A 66 /B",
            widthsClause: "/FirstChar 65 /LastChar 66 /Widths [500 500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var missingGlyphArea = bitmap.GetPixel((int)(105 * 150 / 72), bitmap.Height - (int)(128 * 150 / 72));
        missingGlyphArea.Red.Should().BeGreaterThan(200,
            "a code with no CharProc entry must paint nothing");
        var secondGlyph = bitmap.GetPixel((int)(116 * 150 / 72), bitmap.Height - (int)(128 * 150 / 72));
        secondGlyph.Red.Should().BeLessThan(100,
            "the missing glyph must still consume its /Widths advance so following glyphs stay positioned");
    }

    [Fact]
    public void RenderPage_Type3Font_RotatedFontMatrix_AdvanceIsMappedXComponent()
    {
        // FontMatrix [0 0.001 -0.001 0 0 0] rotates glyph space 90°. The
        // horizontal advance is the x-component of the FontMatrix-mapped
        // displacement vector (wx, 0) → (0, wx·b), i.e. ZERO — both glyphs
        // stack on the same spot (pdftocairo and mutool agree; the old code
        // substituted a bogus 1/1000 scale and drifted the second glyph
        // 12pt right). The painted 400x700 rect maps to x [183.2..200],
        // y [120..129.6] around Td 200 120.
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 24 Tf 200 120 Td <4141> Tj ET",
            new[] { ("A", "500 0 d0 0 0 400 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ",
            fontMatrix: "[0 0.001 -0.001 0 0 0]");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var rotatedGlyph = bitmap.GetPixel((int)(190 * 150 / 72), bitmap.Height - (int)(124 * 150 / 72));
        rotatedGlyph.Red.Should().BeLessThan(100,
            "the rotated glyph must paint at the FontMatrix-mapped position");
        var bogusAdvance = bitmap.GetPixel((int)(206 * 150 / 72), bitmap.Height - (int)(124 * 150 / 72));
        bogusAdvance.Red.Should().BeGreaterThan(200,
            "a rotated FontMatrix maps the advance vector to x = 0 — the second glyph must stack, not drift right");
    }

    [Fact]
    public void RenderPage_StrayD1InPageStream_DoesNotLockColorOrClipPage()
    {
        // d0/d1 are only legal as the first operator of a Type 3 glyph
        // description (ISO 32000-1 §9.6.5). A stray d1 in an ordinary page
        // stream must be ignored: it must neither colour-lock the rest of the
        // page (the rg after it must apply) nor install its bbox as a clip
        // (the rect must still paint far outside [0 0 5 5]).
        var pdfData = CreatePdfWithType3Glyph(
            pageContent: "500 0 0 0 5 5 d1 1 0 0 rg 100 100 200 200 re f",
            charProcContent: "500 0 d0 0 0 400 700 re f");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var pixel = bitmap.GetPixel((int)(150 * 150 / 72), bitmap.Height - (int)(150 * 150 / 72));
        pixel.Red.Should().BeGreaterThan(180,
            "a stray d1 must not colour-lock the page — the rg that follows it must take effect");
        pixel.Green.Should().BeLessThan(80,
            "the fill must be red, not the default black (which would mean d1 locked the colour)");
    }

    // ---- Type 3 clipping text render modes Tr 4-7 (#514) ----
    // The glyph shapes a Type 3 CharProc paints must join the text object's
    // accumulated clip exactly like simple-font glyph outlines do: applied
    // at ET, masking everything painted after the text object.
    //
    // Shared fixture geometry: 48pt Type 3 glyph at Td 100 400 whose
    // CharProc fills a 400x700-unit rect -> glyph ink spans x [100..119.2],
    // y [400..433.6] pt. The follow-up red rect 90 380 -> 230 470 covers the
    // glyph and a wide margin around it.

    private static SKColor Type3PixelAtPt(SKBitmap bitmap, double xPt, double yPt)
        => bitmap.GetPixel((int)(xPt * 150 / 72), bitmap.Height - (int)(yPt * 150 / 72));

    private static void AssertRed(SKColor p, string because)
    {
        p.Red.Should().BeGreaterThan(180, because);
        p.Green.Should().BeLessThan(80, because);
    }

    private static void AssertWhite(SKColor p, string because)
    {
        p.Red.Should().BeGreaterThan(200, because);
        p.Green.Should().BeGreaterThan(200, because);
        p.Blue.Should().BeGreaterThan(200, because);
    }

    [Fact]
    public void RenderPage_Type3Font_Tr7_ClipsSubsequentPaintToGlyphShape()
    {
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 48 Tf 7 Tr 100 400 Td <41> Tj ET 1 0 0 rg 90 380 140 90 re f",
            new[] { ("A", "500 0 d0 0 0 400 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        AssertRed(Type3PixelAtPt(bitmap, 105, 410),
            "inside the Tr 7 glyph shape the subsequent red fill must show through the clip");
        AssertWhite(Type3PixelAtPt(bitmap, 150, 410),
            "outside the glyph shape the red rect must be clipped away (Tr 7 adds the glyph to the clip)");
        AssertWhite(Type3PixelAtPt(bitmap, 95, 410),
            "left of the glyph shape the red rect must be clipped away");
        AssertWhite(Type3PixelAtPt(bitmap, 105, 450),
            "above the glyph shape the red rect must be clipped away");
    }

    [Fact]
    public void RenderPage_Type3Font_Tr7_GlyphItselfPaintsNothing()
    {
        // Clip-only: with no subsequent paint, the page stays blank — the
        // CharProc's fill must not mark the page.
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 48 Tf 7 Tr 100 400 Td <41> Tj ET",
            new[] { ("A", "500 0 d0 0 0 400 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        AssertWhite(Type3PixelAtPt(bitmap, 105, 410),
            "a Tr 7 (clip-only) Type 3 glyph must not paint its own shape");
        AssertWhite(Type3PixelAtPt(bitmap, 110, 425),
            "a Tr 7 (clip-only) Type 3 glyph must not paint anywhere in its box");
    }

    [Fact]
    public void RenderPage_Type3Font_Tr4_FillsGlyphAndClipsSubsequentPaint()
    {
        // Tr 4 = fill + clip. The red rect starts at x=110, so the glyph's
        // left part [100..110] stays its own black fill while the overlap
        // [110..119.2] turns red — and the rect is clipped outside the glyph.
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 48 Tf 4 Tr 100 400 Td <41> Tj ET 1 0 0 rg 110 380 120 90 re f",
            new[] { ("A", "500 0 d0 0 0 400 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        var black = Type3PixelAtPt(bitmap, 104, 410);
        black.Red.Should().BeLessThan(100,
            "Tr 4 must still FILL the Type 3 glyph (left of the red rect it stays black)");
        AssertRed(Type3PixelAtPt(bitmap, 115, 410),
            "inside glyph-and-rect overlap the later red fill paints over the glyph");
        AssertWhite(Type3PixelAtPt(bitmap, 150, 410),
            "outside the glyph shape the red rect must be clipped away (Tr 4 adds the glyph to the clip)");
    }

    [Fact]
    public void RenderPage_Type3Font_Tr0_DoesNotClipSubsequentPaint()
    {
        // Negative control: without a clipping render mode the red rect must
        // paint in full.
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 48 Tf 0 Tr 100 400 Td <41> Tj ET 1 0 0 rg 110 380 120 90 re f",
            new[] { ("A", "500 0 d0 0 0 400 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        AssertRed(Type3PixelAtPt(bitmap, 150, 410),
            "with Tr 0 nothing may clip the subsequent red rect");
        Type3PixelAtPt(bitmap, 104, 410).Red.Should().BeLessThan(100,
            "the Tr 0 glyph fill itself must render");
    }

    [Theory]
    // ISO 32000-2 §9.4.4: tx = ((w0 - Tj/1000) * Tfs + Tc + Tw) * Th. Tc and
    // Tw are unscaled text space units; only the glyph width scales with the
    // font size. Glyph "A" fills 400x700 glyph units with a 500 width, so at
    // 10 Tf it is 4pt wide and advances 5pt before spacing. Each case puts
    // the second glyph at x = 100 + 5 + spacing = 125; scaling the spacing
    // by Tfs (#2206, the pdf.js Type3WordSpacing defect) would put it at 305.
    [InlineData("20 Tc <4141> Tj")]                   // Tc between glyphs of one string
    [InlineData("20 Tc <41> Tj <41> Tj")]             // Tc carried by the text matrix advance
    [InlineData("20 Tw <412041> Tj")]                 // Tw on code 32, whose width is 0
    public void RenderPage_Type3Font_CharAndWordSpacing_AreNotScaledByFontSize(string show)
    {
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 10 Tf 100 400 Td " + show + " ET",
            new[] { ("A", "500 0 d0 0 0 400 700 re f"), ("space", "0 0 d0") },
            encodingDifferences: "32 /space 65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        Type3PixelAtPt(bitmap, 102, 403).Red.Should().BeLessThan(100, "the first glyph draws at the Td origin");
        Type3PixelAtPt(bitmap, 127, 403).Red.Should().BeLessThan(100,
            "the second glyph starts 5pt (width) + 20pt (unscaled spacing) after the first");
        AssertWhite(Type3PixelAtPt(bitmap, 115, 403), "the spacing gap between the glyphs stays empty");
    }

    [Fact]
    public void RenderPage_Type3Font_Tr7_ClipAccumulatesAcrossGlyphs()
    {
        // Two glyphs, /Widths 500 -> 24pt advance at 48pt: shapes span
        // x [100..119.2] and [124..143.2]. The clip is the UNION of both;
        // the 4.8pt gap between them stays clipped out.
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 48 Tf 7 Tr 100 400 Td <4141> Tj ET 1 0 0 rg 90 380 140 90 re f",
            new[] { ("A", "500 0 d0 0 0 400 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        AssertRed(Type3PixelAtPt(bitmap, 105, 410),
            "the first Tr 7 glyph shape must admit the subsequent fill");
        AssertRed(Type3PixelAtPt(bitmap, 130, 410),
            "the second Tr 7 glyph shape must ALSO admit the fill — text clips accumulate across the text object");
        AssertWhite(Type3PixelAtPt(bitmap, 121.5, 410),
            "the gap between the two glyph shapes stays clipped out");
    }

    [Fact]
    public void RenderPage_Type3Font_Tr7_InternalCmShapesClipCoverage()
    {
        // The CharProc transforms its own space (cm doubling X) before
        // filling a 200x700 rect — the clip contribution must be the
        // TRANSFORMED shape (400 units wide -> x [100..119.2]), proving the
        // coverage respects the glyph's internal q/cm/Q without leaking it.
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 48 Tf 7 Tr 100 400 Td <41> Tj ET " +
            "1 0 0 rg 90 380 140 90 re f",
            new[] { ("A", "500 0 d0 q 2 0 0 1 0 0 cm 0 0 200 700 re f Q") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        AssertRed(Type3PixelAtPt(bitmap, 115, 410),
            "the clip shape must reflect the CharProc's internal cm (200 units doubled to 400)");
        AssertWhite(Type3PixelAtPt(bitmap, 125, 410),
            "beyond the cm-transformed shape the fill is clipped away");
    }

    [Fact]
    public void RenderPage_Type3Font_Tr7_StrokedCharProcClipsToStrokeOutline()
    {
        // The CharProc STROKES a horizontal 50-unit-wide line at y=350
        // (glyph space) -> a 2.4pt-tall band centred on y=416.8pt. The clip
        // must be the stroke outline, not the path's fill or the glyph bbox.
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 48 Tf 7 Tr 100 400 Td <41> Tj ET 1 0 0 rg 90 380 140 90 re f",
            new[] { ("A", "500 0 d0 50 w 0 350 m 400 350 l S") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        AssertRed(Type3PixelAtPt(bitmap, 110, 416.8),
            "inside the stroke outline the subsequent fill shows through");
        AssertWhite(Type3PixelAtPt(bitmap, 110, 405),
            "below the stroke band (but inside the glyph bbox) the fill is clipped away");
        AssertWhite(Type3PixelAtPt(bitmap, 110, 428),
            "above the stroke band the fill is clipped away");
    }

    [Fact]
    public void RenderPage_Type3Font_Tr7_D1BBoxBoundsClipContribution()
    {
        // d1 declares a 200x350-unit bbox (4.8 x 16.8pt at 48pt) but the
        // CharProc fills 400x700. The bbox clips the glyph description, so
        // the clip contribution must be bounded by it too: red shows only in
        // x [100..109.6], y [400..416.8].
        var pdfData = CreateType3FixturePdf(
            "0 0 0 rg BT /F1 48 Tf 7 Tr 100 400 Td <41> Tj ET 1 0 0 rg 90 380 140 90 re f",
            new[] { ("A", "400 0 0 0 200 350 d1 0 0 400 700 re f") },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [400] ");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        AssertRed(Type3PixelAtPt(bitmap, 105, 408),
            "inside the d1 bbox the clip admits the subsequent fill");
        AssertWhite(Type3PixelAtPt(bitmap, 114, 408),
            "right of the d1 bbox the clip contribution is cut off even though the CharProc painted there");
        AssertWhite(Type3PixelAtPt(bitmap, 105, 422),
            "above the d1 bbox the clip contribution is cut off");
    }

    [Fact]
    public void RenderPage_Type3Font_Tr7_ImageGlyphContributesItsBounds()
    {
        // An image-XObject glyph (24pt font, 500x500-unit image -> 12x12pt
        // at Td 100 120) contributes its unit-square bounds to the clip.
        var pdfData = CreatePdfWithType3ImageGlyph(
            "BT /F1 24 Tf 7 Tr 100 120 Td <41> Tj ET 1 0 0 rg 90 110 60 40 re f");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1));

        AssertRed(Type3PixelAtPt(bitmap, 106, 126),
            "inside the image glyph's bounds the subsequent fill shows through");
        AssertWhite(Type3PixelAtPt(bitmap, 120, 126),
            "outside the image glyph's bounds the fill is clipped away");
        AssertWhite(Type3PixelAtPt(bitmap, 95, 126),
            "left of the image glyph's bounds the fill is clipped away");
    }

    #endregion
}
