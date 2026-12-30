using System.Text;
using AwesomeAssertions;
using Excise.Attachments;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.Formats.Shared;
using Xunit;
using Excise.Formats.Ofd;

namespace Excise.Formats.Tests.Ofd;

/// <summary>What the PDF holds besides its looks: text, links, bookmarks and properties, and what happens with bad files.</summary>
public sealed class OfdDocumentTests
{
    private static string Text(string code, string more = "Font=\"1\"", string before = "", string box = "10 20 80 10") =>
        $"<ofd:TextObject ID=\"20\" Boundary=\"{box}\" Size=\"5\" {more}>{before}{code}</ofd:TextObject>";

    private static string Code(string text, string more = "") => $"<ofd:TextCode X=\"0\" Y=\"5\" {more}>{text}</ofd:TextCode>";

    private static string TextOf(OfdFile file)
    {
        using var document = file.ToPdf();
        return document.GetPage(1).Text.Trim();
    }

    private static int Glyph(char character) => Excise.Fonts.TrueTypeFontFile.Parse(OfdFile.SansFont()).GidForCodepoint(character);

    // ── Text ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Font=\"1\"", "Lease agreement")]
    [InlineData("Font=\"2\"", "你好 OFD 阅读器")]
    [InlineData("Font=\"3\"", "Lease “agreement” 你好")]
    [InlineData("Font=\"9\"", "Lease 你好")]
    [InlineData("Font=\"1\" Alpha=\"0\"", "Behind a scan")]
    [InlineData("Font=\"1\" Weight=\"700\" Italic=\"true\"", "Bold")]
    public void Text_CanBeRead(string font, string text)
    {
        using var file = new OfdFile().Page(Text(Code(text), font));
        TextOf(file).Should().Be(text);
    }

    [Fact]
    public void Text_IsReadTheSameByAnotherProgram()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        using var file = new OfdFile().Page(Text(Code("Lease agreement"), box: "10 10 80 10") + Text(Code("你好，阅读器"), "Font=\"2\"", box: "10 40 80 10"));
        using (file.ToPdf())
            MutoolTextExtractor.ExtractPage(file.PdfPath, 1).Should().Contain("Lease agreement").And.Contain("你好，阅读器");
    }

    [Fact]
    public void Letters_StandWhereTheirDistancesPutThem()
    {
        // "g 3 4" is the distance 4 three times, and a list that ends early goes on with its last distance.
        using var file = new OfdFile().Page(Text(Code("ABCDEF", "DeltaX=\"g 3 4 10\"")));
        using var document = file.ToPdf();
        var letters = document.GetPage(1).Letters;
        var starts = letters.Select(l => Math.Round((l.StartX - letters[0].StartX) * 25.4 / 72, 1));
        starts.Should().Equal(0, 4, 8, 12, 22, 32);
        (letters[0].StartX * 25.4 / 72).Should().BeApproximately(10, 0.01);
        (100 - letters[0].StartY * 25.4 / 72).Should().BeApproximately(25, 0.01);
        letters[0].FontSize.Should().BeApproximately(5 * 72 / 25.4, 0.01);
    }

    [Fact]
    public void GlyphNumbers_AreDrawn_AndTheTextIsTheDocuments()
    {
        // The glyphs say "XYZ" and the text "ABC": what is read is the text.
        var map = $"<ofd:CGTransform CodePosition=\"0\" CodeCount=\"3\" GlyphCount=\"3\"><ofd:Glyphs>{Glyph('X')} {Glyph('Y')} {Glyph('Z')}</ofd:Glyphs></ofd:CGTransform>";
        using var file = new OfdFile().Page(Text(Code("ABC"), before: map));
        TextOf(file).Should().Be("ABC");
    }

    [Theory]
    [InlineData("Font=\"1\"")]
    [InlineData("Font=\"3\"")]
    public void ALigature_StandsForAllItsLetters_AndTakesOneDistance(string font)
    {
        var map = $"<ofd:CGTransform CodePosition=\"0\" CodeCount=\"2\" GlyphCount=\"1\"><ofd:Glyphs>{Glyph('X')}</ofd:Glyphs></ofd:CGTransform>";
        using var file = new OfdFile().Page(Text(Code("fine", "DeltaX=\"3.4 3\""), font, map));
        using var document = file.ToPdf();
        var page = document.GetPage(1);
        page.Text.Trim().Should().Be("fine");
        var letters = page.Letters;
        ((letters[^1].StartX - letters[0].StartX) * 25.4 / 72).Should().BeApproximately(6.4, 0.05);
    }

    [Fact]
    public void AFontWithoutCharacterMapOrName_IsStillDrawnByGlyphNumber()
    {
        var bare = Without(OfdFile.SansFont(), "cmap", "name", "post", "OS/2");
        var map = $"<ofd:CGTransform CodePosition=\"0\" CodeCount=\"2\" GlyphCount=\"2\"><ofd:Glyphs>{Glyph('O')} {Glyph('K')}</ofd:Glyphs></ofd:CGTransform>";
        using var file = new OfdFile().Page(Text(Code("OK"), before: map)).Part("Doc_0/Res/sans.ttf", bare);
        using var document = file.ToPdf();
        document.GetPage(1).Text.Trim().Should().Be("OK");
        var font = (PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(document.GetPage(1).Resources!["Font"])).Values.First());
        font.GetDirectName("BaseFont").Should().Be("LiberationSans", "the document's name for the font stands in for the missing one");
    }

    [Fact]
    public void ADamagedFont_CostsOnlyTheFont()
    {
        using var file = new OfdFile().Page(Text(Code("Lease agreement"))).Part("Doc_0/Res/sans.ttf", [0, 1, 0, 0, 0, 99, 1, 2, 3]);
        TextOf(file).Should().Be("Lease agreement");
    }

    /// <summary>A font file whose directory no longer lists some tables.</summary>
    private static byte[] Without(byte[] font, params string[] tags)
    {
        var count = font[4] << 8 | font[5];
        var records = Enumerable.Range(0, count).Select(i => font[(12 + i * 16)..(28 + i * 16)]).Where(r => !tags.Contains(Encoding.ASCII.GetString(r, 0, 4))).ToList();
        var result = (byte[])font.Clone();
        (result[4], result[5]) = ((byte)(records.Count >> 8), (byte)records.Count);
        for (var i = 0; i < records.Count; i++)
            records[i].CopyTo(result, 12 + i * 16);
        return result;
    }

    // ── The document ────────────────────────────────────────────────────────

    [Fact]
    public void LinksBookmarksPropertiesAndAttachments_ComeAlong()
    {
        static string Action(string inside) => $"<ofd:Actions><ofd:Action Event=\"CLICK\">{inside}</ofd:Action></ofd:Actions>";
        const string ToPageTwo = "<ofd:Goto><ofd:Dest Type=\"XYZ\" PageID=\"12\" Left=\"0\" Top=\"30\"/></ofd:Goto>";
        using var file = new OfdFile
        {
            Document = $"<ofd:Outlines><ofd:OutlineElem Title=\"One\"><ofd:OutlineElem Title=\"Two\">{Action(ToPageTwo)}</ofd:OutlineElem></ofd:OutlineElem></ofd:Outlines><ofd:Attachments>Attachs/Attachments.xml</ofd:Attachments>",
        }.Page(Text(Action("<ofd:URI URI=\"https://example.com/\"/>") + Code("web")) + Text(Action(ToPageTwo) + Code("page")) + Text(Action("<ofd:URI URI=\"file:///etc/passwd\"/>") + Code("file"))).Page("")
            .Part("Doc_0/Attachs/Attachments.xml", "<ofd:Attachments><ofd:Attachment ID=\"1\" Name=\"notes\"><ofd:FileLoc>notes.txt</ofd:FileLoc></ofd:Attachment><ofd:Attachment ID=\"2\" Name=\"data\" Visible=\"false\"><ofd:FileLoc>notes.txt</ofd:FileLoc></ofd:Attachment></ofd:Attachments>")
            .Part("Doc_0/Attachs/notes.txt", "notes"u8.ToArray());
        using var document = file.ToPdf();

        document.Title.Should().Be("Lease, first draft");
        document.Author.Should().Be("A. Writer");
        var links = ((PdfArray)document.Resolve(document.GetPage(1).Dictionary["Annots"])).Select(a => (PdfDictionary)document.Resolve(a)).ToList();
        links.Should().HaveCount(2, "a link to a file on the computer is left out");
        ((PdfDictionary)document.Resolve(links[0]["A"])).GetDirectString("URI").Should().Be("https://example.com/");
        var target = (PdfArray)document.Resolve(links[1]["Dest"]);
        target[0].Should().Be(document.GetPageReference(2));
        (100 - target[3].GetNumber() * 25.4 / 72).Should().BeApproximately(30, 0.01);

        var outlines = (PdfDictionary)document.Resolve(document.Catalog["Outlines"]);
        var one = (PdfDictionary)document.Resolve(outlines["First"]);
        one.GetDirectString("Title").Should().Be("One");
        ((PdfDictionary)document.Resolve(one["First"])).ContainsKey("Dest").Should().BeTrue();
        outlines.GetDirectInt("Count").Should().Be(2);
        document.GetEmbeddedFiles().Select(f => f.FileName).Should().Equal("notes.txt");
    }

    [Theory]
    [InlineData("http://www.ofdspec.org")]
    [InlineData("urn:something-else")]
    public void AnotherNamespace_IsRead(string ns)
    {
        using var file = new OfdFile { XmlNamespace = ns }.Page(Text(Code("Lease")));
        TextOf(file).Should().Be("Lease");
    }

    [Fact]
    public void APageInAChineseEncoding_IsRead()
    {
        var xml = $"<?xml version=\"1.0\" encoding=\"GB18030\"?><ofd:Page xmlns:ofd=\"{OfdFile.Namespace}\"><ofd:Content><ofd:Layer ID=\"1\">{Text(Code("你好"), "Font=\"2\"")}</ofd:Layer></ofd:Content></ofd:Page>";
        using var file = new OfdFile().Page("").Part("Doc_0/Pages/Page_0/Content.xml", CodePagesEncodingProvider.Instance.GetEncoding("GB18030")!.GetBytes(xml));
        TextOf(file).Should().Be("你好");
    }

    [Fact]
    public void PartNamesInAChineseEncoding_AreFound()
    {
        // Programs on Windows write such names without saying which encoding it is.
        using var file = new OfdFile { Names = CodePagesEncodingProvider.Instance.GetEncoding("GB18030") }.Page("")
            .Part("OFD.xml", "<ofd:OFD Version=\"1.0\" DocType=\"OFD\"><ofd:DocBody><ofd:DocRoot>\u6587\u6863/Document.xml</ofd:DocRoot></ofd:DocBody></ofd:OFD>")
            .Part("\u6587\u6863/Document.xml", "<ofd:Document><ofd:CommonData><ofd:PageArea><ofd:PhysicalBox>0 0 70 90</ofd:PhysicalBox></ofd:PageArea></ofd:CommonData><ofd:Pages><ofd:Page ID=\"11\" BaseLoc=\"\u7B2C\u4E00\u9875.xml\"/></ofd:Pages></ofd:Document>")
            .Part("\u6587\u6863/\u7B2C\u4E00\u9875.xml", "<ofd:Page><ofd:Content/></ofd:Page>");
        using var pdf = file.ToPdf();

        pdf.PageCount.Should().Be(1);
        pdf.GetPage(1).MediaBox.Height.Should().BeApproximately(90 * 72 / 25.4, 0.01);
    }

    [Fact]
    public void AFileWithSomethingBeforeItsZipData_IsRead()
    {
        using var file = new OfdFile().Page(Text(Code("Lease")));
        var whole = File.ReadAllBytes(file.Save());
        File.WriteAllBytes(file.FilePath, [.. new byte[500], .. whole]);
        using var document = OfdConverter.ToDocument(file.FilePath);
        document.PageCount.Should().Be(1);
    }

    [Fact]
    public void AFileWithMoreRecordsAfterItsZipDirectory_IsRead()
    {
        using var file = new OfdFile().Page(Text(Code("Lease")));
        var whole = File.ReadAllBytes(file.Save());
        // The records for very large files, 76 bytes, which some programs always write.
        File.WriteAllBytes(file.FilePath, [.. whole[..^22], .. new byte[76], .. whole[^22..]]);
        using var document = OfdConverter.ToDocument(file.FilePath);
        document.PageCount.Should().Be(1);
    }

    // ── Bad files ───────────────────────────────────────────────────────────

    [Fact]
    public void ADamagedPage_SaysSo_AndTheOthersShow()
    {
        using var file = new OfdFile().Page("").Page(Text(Code("Lease"))).Part("Doc_0/Pages/Page_0/Content.xml", "<ofd:Page><oops"u8.ToArray());
        using var document = file.ToPdf();
        document.GetPage(1).Text.ReplaceLineEndings(" ").Should().Contain("This page is damaged");
        document.GetPage(2).Text.Trim().Should().Be("Lease");
    }

    [Fact]
    public void AMissingPicture_IsSaidInItsPlace()
    {
        using var file = new OfdFile().Page("<ofd:ImageObject ID=\"20\" Boundary=\"10 10 80 80\" CTM=\"80 0 0 80 0 0\" ResourceID=\"5\"/>").Part("Doc_0/Res/quarters.png", "nonsense"u8.ToArray());
        TextOf(file).ReplaceLineEndings(" ").Should().Contain("This picture can't be shown");
    }

    private static void ShouldBeRefused(OfdFile file, string message, PackageLimits? limits = null) =>
        FluentActions.Invoking(() => OfdConverter.ToDocument(file.FilePath, limits: limits))
            .Should().Throw<InvalidDataException>().WithMessage(message);

    [Fact]
    public void AFileThatIsNotOne_IsRefused()
    {
        using var file = new OfdFile();
        File.WriteAllText(file.FilePath, "not an OFD document");
        ShouldBeRefused(file, "document.ofd is damaged or isn't an OFD document Excise can read.");
    }

    [Fact]
    public void AnEncryptedFile_IsRefusedAsOne()
    {
        using var file = new OfdFile().Page("").Part("Encryptions.xml", "<ofd:Encryptions/>");
        file.Save();
        ShouldBeRefused(file, "document.ofd is encrypted, and Excise can't open encrypted OFD documents.");
    }

    [Fact]
    public void AZipBomb_IsRefused()
    {
        using var file = new OfdFile().Page("<ofd:ImageObject ID=\"20\" Boundary=\"10 10 80 80\" ResourceID=\"5\"/>").Part("Doc_0/Res/quarters.png", new byte[5_000_000]);
        file.Save();
        ShouldBeRefused(file, "document.ofd is too large or complex: *", new PackageLimits { PartBytes = 1_000_000 });
    }

    [Theory]
    [InlineData("<ofd:TextObject ID=\"1\" Boundary=\"0 0 9 9\" Font=\"1\" Size=\"5\"><ofd:TextCode X=\"0\" Y=\"5\" DeltaX=\"g 900000 1 g 900000 1\">a</ofd:TextCode></ofd:TextObject>")]
    [InlineData("<ofd:CompositeObject ID=\"1\" Boundary=\"0 0 9 9\" ResourceID=\"51\"/>")]
    [InlineData("<ofd:PathObject ID=\"1\" Boundary=\"0 0 9 9\" Fill=\"true\"><ofd:FillColor><ofd:Pattern Width=\"1\" Height=\"1\"><ofd:CellContent><ofd:CompositeObject ID=\"2\" Boundary=\"0 0 1 1\" ResourceID=\"51\"/></ofd:CellContent></ofd:Pattern></ofd:FillColor><ofd:AbbreviatedData>M 0 0 L 9 9 L 9 0 C</ofd:AbbreviatedData></ofd:PathObject>")]
    public void ContentThatNeverEnds_IsRefused(string content)
    {
        // The group holds itself, twice.
        const string Itself = "<ofd:CompositeObject ID=\"3\" Boundary=\"0 0 9 9\" ResourceID=\"51\"/>";
        using var file = new OfdFile
        {
            Resources = $"<ofd:CompositeGraphicUnits><ofd:CompositeGraphicUnit ID=\"51\" Width=\"9\" Height=\"9\"><ofd:Content>{Itself}{Itself}</ofd:Content></ofd:CompositeGraphicUnit></ofd:CompositeGraphicUnits>",
        }.Page(content);
        file.Save();
        ShouldBeRefused(file, "document.ofd is too large or complex: *");
    }

    [Fact]
    public void APathOutOfThePackage_FindsNothing()
    {
        using var file = new OfdFile { Common = "<ofd:DocumentRes>../../../../etc/passwd</ofd:DocumentRes><ofd:DocumentRes>http://example.com/Res.xml</ofd:DocumentRes>" }.Page(Text(Code("Lease")));
        TextOf(file).Should().Be("Lease");
    }
}
