using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;
using Excise.Formats.Xps;
using Excise.Formats.Shared;

namespace Excise.Formats.Tests.Xps;

/// <summary>What a converted document holds besides its looks: text, links, bookmarks and properties, from whole and damaged files.</summary>
public sealed class XpsDocumentTests
{
    private const string Font = XpsFile.FontPart;

    private static string Glyphs(string text, string more = "", string font = Font) =>
        $"<Glyphs FontUri=\"{font}\" FontRenderingEmSize=\"20\" OriginX=\"20\" OriginY=\"60\" UnicodeString=\"{text}\" Fill=\"#000000\" {more}/>";

    /// <summary>The text of a page as another program reads it from the saved PDF.</summary>
    private static string TextByMutool(XpsFile file)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        return MutoolTextExtractor.ExtractPage(file.PdfPath, 1)!.Trim();
    }

    [Theory]
    [InlineData(XpsFile.Xps, 1)]
    [InlineData(XpsFile.Oxps, 2)]
    [InlineData(XpsFile.Xps, 0)]
    public void SignaturesInTheFile_AreCounted(string ns, int signatures)
    {
        using var file = new XpsFile(ns).Page("").Signed(signatures);
        XpsConverter.CountSignatures(file.Save()).Should().Be(signatures);
    }

    [Fact]
    public void AFileWithoutSignatures_HasNone_AndADamagedListCountsAsOne()
    {
        using var plain = new XpsFile().Page("");
        XpsConverter.CountSignatures(plain.Save()).Should().Be(0);

        const string List = "/package/services/digital-signature/_rels/origin.psdsor.rels";
        using var damaged = new XpsFile().Page("").Signed(1).Without(List).Part(List, "<Relationships");
        XpsConverter.CountSignatures(damaged.Save()).Should().Be(1);
    }

    [Theory]
    [InlineData(XpsFile.Xps)]
    [InlineData(XpsFile.Oxps)]
    public void BothKindsOfPackage_KeepTextSizeAndProperties(string ns)
    {
        using var file = new XpsFile(ns).WithFont().Page(Glyphs("Lease agreement"), 816, 1056).Page(Glyphs("Second page"), 1056, 816);
        using var document = file.ToPdf();

        XpsConverter.CountPages(file.FilePath).Should().Be(2);
        document.PageCount.Should().Be(2);
        (document.GetPage(1).Width, document.GetPage(1).Height).Should().Be((612, 792));
        (document.GetPage(2).Width, document.GetPage(2).Height).Should().Be((792, 612));
        document.GetPage(1).Text.Trim().Should().Be("Lease agreement");
        document.GetPage(2).Text.Trim().Should().Be("Second page");
        TextByMutool(file).Should().Be("Lease agreement");
        document.Title.Should().Be("Lease, first draft");
        document.Author.Should().Be("A. Writer");
        document.Language.Should().Be("en-US");
        document.Info!.GetDirectString("CreationDate").Should().Be("D:20261201103000Z");
    }

    [Fact]
    public void TheSavedPdf_IsSoundForQpdf()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        using var file = new XpsFile { Outline = "<OutlineEntry OutlineLevel=\"1\" Description=\"One\" OutlineTarget=\"../FixedDocument.fdoc#a\"/>" }
            .WithFont().Page(Glyphs("Text", "Name=\"a\" FixedPage.NavigateUri=\"https://example.com/\""));
        file.ToPdf().Dispose();
        QpdfReferenceTool.Check(file.PdfPath)!.Value.Success.Should().BeTrue();
    }

    /// <summary>A ligature stands for two letters, one glyph can stand for different letters, and a string may start with a brace.</summary>
    [Theory]
    [InlineData("office", "(1:1)82;(2:1)192;(1:1)76;70;72", "office")]
    [InlineData("AΑ", "36;36", "AΑ")]
    [InlineData("{}{braces}", "", "{braces}")]
    [InlineData("two words", ",34;,78;,62;,34;,78;,62;,40;,62;,56", "two words")]
    [InlineData("", "36;37;38", "ABC")]
    public void TextCopies_AsTheMarkupSays(string text, string indices, string expected)
    {
        using var file = new XpsFile().WithFont().Page(Glyphs(text, indices.Length > 0 ? $"Indices=\"{indices}\"" : ""));
        using var document = file.ToPdf();
        document.GetPage(1).Text.Trim().Should().Be(expected);
        TextByMutool(file).Should().Be(expected);
    }

    /// <summary>Two glyphs for one character: the accent and its letter copy as the letter they make.</summary>
    [Fact]
    public void MoreGlyphsThanCharacters_CopyAsTheCharacters()
    {
        using var file = new XpsFile().WithFont().Page(Glyphs("\u00e9t\u00e9", "Indices=\"(1:2)72,0;141;87;(1:2)72,0;141\""));
        using var document = file.ToPdf();
        document.GetPage(1).Text.Trim().Should().Be("\u00e9t\u00e9");
    }

    [Fact]
    public void HebrewText_CopiesInReadingOrder()
    {
        using var file = new XpsFile().WithFont().Page(
            $"<Glyphs FontUri=\"{Font}\" FontRenderingEmSize=\"20\" OriginX=\"300\" OriginY=\"60\" UnicodeString=\"חוזה שכירות\" BidiLevel=\"1\" Fill=\"#000000\"/>");
        using var document = file.ToPdf();
        document.GetPage(1).Text.Trim().Should().Be("חוזה שכירות");
    }

    [Fact]
    public void AFontThatIsNotObfuscated_IsUsedAsItIs()
    {
        using var file = new XpsFile().Part(XpsFile.PlainFontPart, XpsFile.SansFont()).Page(Glyphs("Plain", font: XpsFile.PlainFontPart));
        using var document = file.ToPdf();
        document.GetPage(1).GetFonts().Should().ContainSingle();
        document.GetPage(1).Text.Trim().Should().Be("Plain");
    }

    [Fact]
    public void LinksAndBookmarks_GoWhereTheMarkupSays()
    {
        const string Outline = """
            <OutlineEntry OutlineLevel="1" Description="Terms" OutlineTarget="../FixedDocument.fdoc#terms"/>
            <OutlineEntry OutlineLevel="2" Description="Rent" OutlineTarget="../FixedDocument.fdoc#rent"/>
            <OutlineEntry OutlineLevel="2" Description="Listed only" OutlineTarget="../FixedDocument.fdoc#listed"/>
            <OutlineEntry OutlineLevel="1" Description="Nowhere" OutlineTarget="../FixedDocument.fdoc#missing"/>
            """;
        using var file = new XpsFile { Outline = Outline }
            .Page("<Path Data=\"M 40,40 H 140 V 60 H 40 z\" Fill=\"#0000FF\" FixedPage.NavigateUri=\"https://example.com/a?b=c\"/>"
                + "<Canvas RenderTransform=\"2,0,0,2,0,100\" FixedPage.NavigateUri=\"../FixedDocument.fdoc#rent\"><Path Data=\"M 40,20 H 140 V 30 H 40 z\" Fill=\"#0000FF\"/></Canvas>"
                + "<Path Name=\"terms\" Data=\"M 0,0 H 10 V 10 z\" Fill=\"#000000\" FixedPage.NavigateUri=\"2.fpage\"/>")
            .Page("<Path Name=\"rent\" Data=\"M 40,100 H 140 V 120 H 40 z\" Fill=\"#000000\"/>");
        using var document = file.ToPdf(linkTargets: "<PageContent.LinkTargets><LinkTarget Name=\"listed\"/></PageContent.LinkTargets>");

        var links = document.GetPage(1).Dictionary.GetDirectArray("Annots").Select(a => (PdfDictionary)document.Resolve(a)).ToList();
        links.Should().HaveCount(3);
        links[0].GetDirectDictionary("A").GetDirectString("URI").Should().Be("https://example.com/a?b=c");
        links[0].GetDirectArray("Rect").ToDoubleArray().Should().Equal(30, 180, 105, 195);
        links[1].GetDirectArray("Rect").ToDoubleArray().Should().Equal(60, 105, 210, 120);
        // "rent" is 100 units down a page of 300: 150 points up.
        ShouldGoTo(links[1].GetDirectArray("Dest"), 2, 150);
        ShouldGoTo(links[2].GetDirectArray("Dest"), 2, null);

        var root = (PdfDictionary)document.Resolve(document.Catalog.GetReference("Outlines"));
        root.GetDirectInt("Count").Should().Be(4);
        var terms = (PdfDictionary)document.Resolve(root.GetReference("First"));
        terms.GetDirectString("Title").Should().Be("Terms");
        terms.GetDirectInt("Count").Should().Be(2);
        ShouldGoTo(terms.GetDirectArray("Dest"), 1, 225);
        var rent = (PdfDictionary)document.Resolve(terms.GetReference("First"));
        rent.GetDirectString("Title").Should().Be("Rent");
        ShouldGoTo(((PdfDictionary)document.Resolve(rent.GetReference("Next"))).GetDirectArray("Dest"), 2, null);
        var nowhere = (PdfDictionary)document.Resolve(root.GetReference("Last"));
        nowhere.GetDirectString("Title").Should().Be("Nowhere");
        ShouldGoTo(nowhere.GetDirectArray("Dest"), 1, null);

        void ShouldGoTo(PdfArray destination, int page, double? top)
        {
            document.TryGetPageNumber(destination[0], out var number).Should().BeTrue();
            number.Should().Be(page);
            (destination[3].TryGetNumber(out var at) ? at : (double?)null).Should().Be(top);
        }
    }

    /// <summary>Viewers follow the last link at a place, so that has to be the inner one.</summary>
    [Fact]
    public void ALinkInsideALinkedCanvas_ComesOnTopOfIt()
    {
        using var file = new XpsFile().Page("<Canvas FixedPage.NavigateUri=\"https://example.com/canvas\">"
            + "<Path Data=\"M 0,0 H 200 V 50 H 0 z\" Fill=\"#0000FF\"/><Path Data=\"M 0,0 H 20 V 20 H 0 z\" Fill=\"#FF0000\" FixedPage.NavigateUri=\"https://example.com/inner\"/></Canvas>");
        using var document = file.ToPdf();
        document.GetPage(1).Dictionary.GetDirectArray("Annots").Select(a => ((PdfDictionary)document.Resolve(a)).GetDirectDictionary("A").GetDirectString("URI"))
            .Should().Equal("https://example.com/canvas", "https://example.com/inner");
    }

    [Fact]
    public void APartStoredInPieces_IsPutTogether()
    {
        var page = $"<FixedPage xmlns=\"{XpsFile.Xps}\" Width=\"400\" Height=\"300\">{Glyphs("In two pieces")}</FixedPage>";
        using var file = new XpsFile().WithFont()
            .Part("/Documents.fdseq/[1].last.piece", "/FixedDocument.fdoc\"/></FixedDocumentSequence>")
            .Part("/Documents.fdseq/[0].piece", $"<FixedDocumentSequence xmlns=\"{XpsFile.Xps}\"><DocumentReference Source=\"Documents/1")
            .Part("/Documents/1/Pages/1.fpage/[0].piece", page[..100])
            .Part("/Documents/1/Pages/1.fpage/[1].last.piece", page[100..])
            .Part("/Documents.fdseq", "").Page("");
        // The builder writes whole parts of these names too; take them away again.
        file.Save();
        using (var zip = System.IO.Compression.ZipFile.Open(file.FilePath, System.IO.Compression.ZipArchiveMode.Update))
        {
            zip.GetEntry("Documents.fdseq")!.Delete();
            zip.GetEntry("Documents/1/Pages/1.fpage")!.Delete();
        }
        using var document = XpsConverter.ToDocument(file.FilePath);
        document.GetPage(1).Text.Trim().Should().Be("In two pieces");
    }

    // ── Damage ──────────────────────────────────────────────────────────────

    [Fact]
    public void ADamagedPage_SaysSo_AndTheOthersShow()
    {
        using var file = new XpsFile().WithFont().Part("/Documents/1/Pages/1.fpage", "<FixedPage><broken").Page("").Page(Glyphs("Whole"));
        using var document = file.ToPdf();
        document.PageCount.Should().Be(2);
        document.GetPage(1).Text.ReplaceLineEndings(" ").Should().Contain("This page is damaged");
        document.GetPage(2).Text.Trim().Should().Be("Whole");
    }

    [Fact]
    public void WhatCannotBeShown_IsSaidOnThePage()
    {
        string Picture(string source) =>
            $"<Path Data=\"M 20,80 H 380 V 280 H 20 z\"><Path.Fill><ImageBrush ImageSource=\"{source}\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"0,0,10,10\" Viewport=\"20,80,360,200\"/></Path.Fill></Path>";
        using var file = new XpsFile().Part("/Resources/a.wdp", [(byte)'I', (byte)'I', 0xBC, 1, 0, 0, 0, 0])
            .Part("/Resources/broken.ttf", new byte[500])
            .Page(Picture("/Resources/a.wdp")).Page(Picture("/Resources/missing.png")).Page(Glyphs("Readable", font: "/Resources/broken.ttf"));
        using var document = file.ToPdf();
        document.GetPage(1).Text.Should().Contain("Excise can't show this picture.");
        document.GetPage(2).Text.Should().Contain("Excise can't show this picture.");
        document.GetPage(3).Text.Trim().Should().Be("Readable");
    }

    public static TheoryData<string, byte[]> NotXps { get; } = new()
    {
        { "text", Encoding.UTF8.GetBytes("not a zip file") },
        { "nothing", [] },
        { "another zip", EmptyZip() },
    };

    private static byte[] EmptyZip()
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            zip.CreateEntry("word/document.xml");
        return stream.ToArray();
    }

    [Theory]
    [MemberData(nameof(NotXps))]
    public void AnotherFile_IsRefusedInPlainWords(string _, byte[] bytes)
    {
        using var file = new XpsFile();
        File.WriteAllBytes(file.FilePath, bytes);
        FluentActions.Invoking(() => XpsConverter.ToDocument(file.FilePath))
            .Should().Throw<InvalidDataException>().WithMessage("document.xps is damaged or isn't an XPS document Excise can read.");
        FluentActions.Invoking(() => XpsConverter.CountPages(file.FilePath)).Should().Throw<InvalidDataException>();
    }

    // ── Hostile files ───────────────────────────────────────────────────────

    private static void ShouldBeTooLarge(XpsFile file, PackageLimits limits)
    {
        FluentActions.Invoking(() => file.ToPdf(limits)).Should().Throw<InvalidDataException>().WithMessage("document.xps is too large or complex: *");
        file.Dispose();
    }

    [Fact]
    public void WhatUnpacksWithoutEnd_IsRefused()
    {
        // A megabyte of zeros in a kilobyte of zip.
        var page = "<Path Data=\"M 0,0 H 9 V 9 z\"><Path.Fill><ImageBrush ImageSource=\"/Resources/{0}.png\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"0,0,9,9\" Viewport=\"0,0,9,9\"/></Path.Fill></Path>";
        XpsFile Bomb() => new XpsFile().Part("/Resources/a.png", new byte[1 << 20]).Part("/Resources/b.png", new byte[1 << 20])
            .Page(page.Replace("{0}", "a") + page.Replace("{0}", "b"));
        ShouldBeTooLarge(Bomb(), new PackageLimits { PartBytes = 1 << 19 });
        ShouldBeTooLarge(Bomb(), new PackageLimits { TotalBytes = (1 << 20) + (1 << 19) });
        ShouldBeTooLarge(Bomb(), new PackageLimits { Entries = 5 });
    }

    [Fact]
    public void ContentWithoutEnd_IsRefused()
    {
        var nested = string.Concat(Enumerable.Repeat("<Canvas>", 60)) + string.Concat(Enumerable.Repeat("</Canvas>", 60));
        ShouldBeTooLarge(new XpsFile().Page(nested), new PackageLimits { Depth = 50 });

        // Each drawing shows the one before it twice: thirty of them are a thousand million.
        var brushes = new StringBuilder("<FixedPage.Resources><ResourceDictionary><VisualBrush x:Key=\"b0\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"0,0,9,9\" Viewport=\"0,0,9,9\"><VisualBrush.Visual><Canvas/></VisualBrush.Visual></VisualBrush>");
        for (var i = 1; i <= 30; i++)
        {
            var use = $"<Path Data=\"M 0,0 H 9 V 9 z\" Fill=\"{{StaticResource b{i - 1}}}\"/>";
            brushes.Append($"<VisualBrush x:Key=\"b{i}\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"0,0,9,9\" Viewport=\"0,0,9,9\"><VisualBrush.Visual><Canvas>{use}{use}</Canvas></VisualBrush.Visual></VisualBrush>");
        }
        ShouldBeTooLarge(new XpsFile().Page(brushes + "</ResourceDictionary></FixedPage.Resources><Path Data=\"M 0,0 H 9 V 9 z\" Fill=\"{StaticResource b30}\"/>"),
            new PackageLimits { Elements = 10_000 });

        // A drawing filled with itself.
        ShouldBeTooLarge(new XpsFile().Page("<FixedPage.Resources><ResourceDictionary><VisualBrush x:Key=\"b\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"0,0,9,9\" Viewport=\"0,0,9,9\"><VisualBrush.Visual>"
            + "<Path Data=\"M 0,0 H 9 V 9 z\" Fill=\"{StaticResource b}\"/></VisualBrush.Visual></VisualBrush></ResourceDictionary></FixedPage.Resources><Path Data=\"M 0,0 H 9 V 9 z\" Fill=\"{StaticResource b}\"/>"), PackageLimits.Default);
    }

    [Fact]
    public void ADocumentTypeDefinition_IsNotRead()
    {
        using var secret = new XpsFile();
        File.WriteAllText(secret.FilePath, "SECRET");
        using var file = new XpsFile().WithFont().Part("/Documents/1/Pages/1.fpage",
            $"<!DOCTYPE FixedPage [<!ENTITY e SYSTEM \"file://{secret.FilePath}\">]><FixedPage xmlns=\"{XpsFile.Xps}\" Width=\"400\" Height=\"300\">{Glyphs("&e;")}</FixedPage>").Page("");
        using var document = file.ToPdf();
        document.GetPage(1).Text.Should().Contain("damaged").And.NotContain("SECRET");
    }

    [Theory]
    [InlineData("/a/b.xml", "c.png", "/a/c.png")]
    [InlineData("/a/b.xml", "../c.png", "/c.png")]
    [InlineData("/a/b.xml", "/x/./c%20d.png#1", "/x/c d.png")]
    [InlineData("/a/b.xml", "../../c.png", null)]
    [InlineData("/a/b.xml", "..\\..\\c.png", null)]
    [InlineData("/a/b.xml", "http://example.com/c.png", null)]
    [InlineData("/a/b.xml", "//example.com/c.png", null)]
    [InlineData("/a/b.xml", "file:///etc/passwd", null)]
    [InlineData("/a/b.xml", "#only", null)]
    public void AReference_StaysInThePackage(string part, string reference, string? expected) =>
        ZipPackage.Resolve(part, reference).Should().Be(expected);

    [Fact]
    public void ACancelledConversion_Stops()
    {
        using var file = new XpsFile().Page("<Canvas/>");
        file.Save();
        FluentActions.Invoking(() => XpsConverter.ToDocument(file.FilePath, new CancellationToken(canceled: true)))
            .Should().Throw<OperationCanceledException>();
    }
}
