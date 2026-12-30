using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Fonts;
using Excise.Rendering.Tests.RendererMigration;
using SkiaSharp;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// #2519: a document's resolved fonts, typefaces included, are kept across page
/// renders, and never past an edit to anything a font was built from.
/// </summary>
[Trait("Kind", "Unit")]
public class RenderFontCacheTests
{
    private const string Content = "BT /F1 24 Tf 10 100 Td (ABAB) Tj ET";

    private static readonly RenderOptions Options = new() { Dpi = 72, BackgroundColor = SKColors.White };

    [Fact]
    public void SecondRender_UsesTheKeptFontAndDrawsTheSamePixels()
    {
        using var doc = PdfDocument.Open(MonoPage(out _));
        var page = doc.GetPage(1);
        var fontDict = page.GetFont("F1")!;

        using var first = new SkiaRenderer().RenderPage(page, Options);
        var kept = RenderFontCache.TryGet(doc, fontDict);
        kept.Should().NotBeNull("the first render keeps the embedded font");
        kept!.Font.HasEmbeddedProgram.Should().BeTrue();

        using var second = new SkiaRenderer().RenderPage(page, Options);
        RenderFontCache.TryGet(doc, fontDict)!.Font.Typeface.Should().BeSameAs(kept.Font.Typeface,
            "the second render reuses the typeface instead of loading the program again");
        second.Bytes.Should().Equal(first.Bytes);
        Ink.Bounds(second).Should().NotBeNull("the kept typeface is still alive after the first render ended");
    }

    [Fact]
    public void EditedWidths_AreDrawnAsAFreshDocumentDrawsThem()
    {
        using var doc = PdfDocument.Open(MonoPage(out _));
        var page = doc.GetPage(1);
        var fontDict = page.GetFont("F1")!;
        using var before = new SkiaRenderer().RenderPage(page, Options);

        fontDict.Set("Widths", new PdfArray(Enumerable.Repeat<PdfObject>(new PdfInteger(900), 95)));
        RenderFontCache.TryGet(doc, fontDict).Should().BeNull("the font dictionary was written after the font was kept");

        using var after = new SkiaRenderer().RenderPage(page, Options);
        using var fresh = MigrationFixture.Render(MonoPage(out _, width: 900), Options);
        after.Bytes.Should().Equal(fresh.Bytes);
        after.Bytes.Should().NotEqual(before.Bytes, "wider advances move the glyphs");
    }

    [Fact]
    public void WidthsArrayEditedInPlace_IsNotServedFromTheKeptFont()
    {
        using var doc = PdfDocument.Open(MonoPage(out _));
        var page = doc.GetPage(1);
        var fontDict = page.GetFont("F1")!;
        using var rendered = new SkiaRenderer().RenderPage(page, Options);
        RenderFontCache.TryGet(doc, fontDict).Should().NotBeNull();

        ((PdfArray)fontDict["Widths"])[33] = new PdfInteger(900);

        RenderFontCache.TryGet(doc, fontDict).Should().BeNull("an element of /Widths was replaced in place");
    }

    [Fact]
    public void RewrittenFontProgram_IsNotServedFromTheKeptFont()
    {
        using var doc = PdfDocument.Open(MonoPage(out var programNumber));
        var page = doc.GetPage(1);
        var fontDict = page.GetFont("F1")!;
        using var rendered = new SkiaRenderer().RenderPage(page, Options);
        RenderFontCache.TryGet(doc, fontDict).Should().NotBeNull();

        var program = (PdfStream)doc.Resolve(new PdfReference(programNumber, 0));
        program.DecodedData = program.DecodedData.ToArray();

        RenderFontCache.TryGet(doc, fontDict).Should().BeNull("the font program's bytes were replaced (FontGlyphScrubber does this)");
    }

    [Fact]
    public void ReplacedIndirectObject_IsNotServedFromTheKeptFont()
    {
        using var doc = PdfDocument.Open(MonoPage(out var programNumber));
        var page = doc.GetPage(1);
        var fontDict = page.GetFont("F1")!;
        using var rendered = new SkiaRenderer().RenderPage(page, Options);
        RenderFontCache.TryGet(doc, fontDict).Should().NotBeNull();

        var program = (PdfStream)doc.Resolve(new PdfReference(programNumber, 0));
        doc.ReplaceIndirectObject(programNumber, new PdfStream(program.DecodedData.ToArray()));

        RenderFontCache.TryGet(doc, fontDict).Should().BeNull("the descriptor's /FontFile2 now resolves to another object");
    }

    [Fact]
    public void KeptFont_BelongsToItsDocumentOnly()
    {
        using var doc = PdfDocument.Open(MonoPage(out _));
        using var other = PdfDocument.Open(MonoPage(out _));
        var fontDict = doc.GetPage(1).GetFont("F1")!;
        using var rendered = new SkiaRenderer().RenderPage(doc.GetPage(1), Options);

        RenderFontCache.TryGet(doc, fontDict).Should().NotBeNull();
        RenderFontCache.TryGet(other, fontDict).Should().BeNull();
    }

    [Fact]
    public void Keep_ReturnsTheEntryAnotherRenderKeptFirst()
    {
        using var doc = PdfDocument.Open(MonoPage(out _));
        var fontDict = doc.GetPage(1).GetFont("F1")!;
        using var rendered = new SkiaRenderer().RenderPage(doc.GetPage(1), Options);
        var first = RenderFontCache.TryGet(doc, fontDict)!;

        var late = first.Font with { FitGlyphsToWidths = !first.Font.FitGlyphsToWidths };
        RenderFontCache.Keep(doc, fontDict, late, []).Should().BeSameAs(first);
    }

    [Fact]
    public void FontFromAnExtGState_IsKeptLikeATfFont()
    {
        var fixture = new MigrationFixture();
        var font = fixture.AddEmbeddedMono();
        using var doc = PdfDocument.Open(fixture.Build(
            $"/ExtGState << /G1 << /Font [{font} 0 R 24] >> >>", "BT /G1 gs 10 100 Td (AB) Tj ET"));
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), Options);

        Ink.Bounds(bitmap).Should().NotBeNull();
        RenderFontCache.TryGet(doc, (PdfDictionary)doc.Resolve(new PdfReference(font, 0))).Should().NotBeNull();
    }

    [Fact]
    public void FontNameMissingFromResources_StillDraws()
    {
        // No font dictionary: the renderer's Helvetica substitute, nothing to keep.
        using var bitmap = MigrationFixture.Render(MigrationFixture.Page("BT /Missing 24 Tf 10 100 Td (AB) Tj ET"), Options);
        Ink.Bounds(bitmap).Should().NotBeNull();
    }

    [Fact]
    public void Type3Font_IsNotKept()
    {
        var fixture = new MigrationFixture();
        var font = fixture.AddType3Font(["1000 0 0 0 1000 1000 d1 0 0 1000 1000 re f"], [1000]);
        using var doc = PdfDocument.Open(fixture.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 24 Tf 10 100 Td (A) Tj ET"));
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), Options);

        Ink.Bounds(bitmap).Should().NotBeNull();
        RenderFontCache.TryGet(doc, doc.GetPage(1).GetFont("F1")!).Should().BeNull();
    }

    [Fact]
    public void FontReachingTooManyObjects_IsNotKept()
    {
        var widths = new StringBuilder("/W [");
        for (var cid = 0; cid <= FontDependencies.MaximumObjects; cid++)
            widths.Append(cid).Append(" [600] ");
        widths.Append(']');
        var fixture = new MigrationFixture();
        var font = fixture.AddIdentityType0(widths: widths.ToString());
        using var doc = PdfDocument.Open(fixture.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 24 Tf 10 100 Td <00240025> Tj ET"));
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), Options);

        Ink.Bounds(bitmap).Should().NotBeNull("the font still draws, resolved per render as before");
        RenderFontCache.TryGet(doc, doc.GetPage(1).GetFont("F1")!).Should().BeNull();
    }

    [Fact]
    public void FontNotes_AreReportedByEveryRender_OncePerFont()
    {
        // A Type1C program no backend can load: the renderer notes the fallback (#1937).
        var fixture = new MigrationFixture();
        var program = fixture.Add("<< /Subtype /Type1C >>", Encoding.Latin1.GetBytes("not a CFF program"));
        var descriptor = fixture.Add("<< /Type /FontDescriptor /FontName /Broken /Flags 32 /FontBBox [0 0 1000 1000] " +
                                     $"/ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile3 {program} 0 R >>");
        var font = fixture.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Broken /Encoding /WinAnsiEncoding " +
                               $"/FontDescriptor {descriptor} 0 R >>");
        using var doc = PdfDocument.Open(fixture.Build($"/Font << /F1 {font} 0 R >>",
            "BT /F1 24 Tf 10 100 Td (A) Tj /F1 12 Tf (B) Tj ET"));

        foreach (var render in new[] { "first", "second" })
        {
            var diagnostics = new List<string>();
            using var rendered = new SkiaRenderer().RenderPage(doc.GetPage(1), Options with { Diagnostics = diagnostics });
            diagnostics.Where(d => d.StartsWith("Font /F1 (Broken)", StringComparison.Ordinal)).Should().ContainSingle(
                $"the {render} render reports the font's fallback once, however many Tf select it");
        }
    }

    private static byte[] MonoPage(out int programNumber, int width = 600)
    {
        var fixture = new MigrationFixture();
        var font = fixture.AddEmbeddedMono(withWidths: false);
        // AddEmbeddedMono adds the program, then the descriptor, then the font.
        programNumber = font - 2;
        var fontDict = $"<< /Type /Font /Subtype /TrueType /BaseFont /MonoTest /Encoding /WinAnsiEncoding " +
                       $"/FirstChar 32 /LastChar 126 /Widths [{string.Join(' ', Enumerable.Repeat(width, 95))}] " +
                       $"/FontDescriptor {font - 1} 0 R >>";
        var withWidths = fixture.Add(fontDict);
        return fixture.Build($"/Font << /F1 {withWidths} 0 R >>", Content);
    }
}
