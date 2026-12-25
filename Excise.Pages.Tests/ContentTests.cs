using System.Text.Json;
using AwesomeAssertions;
using Excise.TestSupport;
using Xunit;

namespace Excise.Pages.Tests;

/// <summary>The words, links and outline.</summary>
public class ContentTests
{
    [Fact]
    public void Words_HaveAPlaceForEachCharacter_FromTheTopLeft()
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "", RawPdf.ShowText("Hello", 720) + "\n" + RawPdf.ShowText("big world", 700));
        using var program = Conversation.About(pdf.Build());

        var answer = program.Ask("""{"ask":"words","page":0}""");

        answer["text"].GetString().Should().Be("Hello\nbig world");
        var places = answer.Places();
        places[5].Should().Equal(0, 0, 0, 0);                        // the line end stands nowhere
        places[0][0].Should().BeApproximately(72, 1);                // H starts at x 72
        places[0][3].Should().BeInRange(792 - 720 - 1, 792 - 720 + 5);  // and stands on the line at y 720
        places[0][1].Should().BeInRange(55, 66);
        places[6][3].Should().BeInRange(792 - 700 - 1, 792 - 700 + 5);
        for (var i = 1; i < 5; i++)
        {
            places[i][0].Should().BeGreaterThan(places[i - 1][0]);
            places[i][1].Should().Be(places[0][1], "a box is as high as the line's letters");
        }
    }

    [Fact]
    public void Words_CountACharacterOutsideTheBasicPlaneOnce_AndReplaceHalfAPair()
    {
        var pdf = new RawPdf();
        pdf.Set(6, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding /ToUnicode 7 0 R >>");
        pdf.SetStream(7, "", """
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap
            1 begincodespacerange <00> <FF> endcodespacerange
            3 beginbfchar <41> <D83DDE00> <42> <D800> <43> <0043> endbfchar
            endcmap end end
            """);
        pdf.SetStream(5, "", RawPdf.ShowText("ABC"));
        using var program = Conversation.About(pdf.Build());

        var answer = program.Ask("""{"ask":"words","page":0}""");

        answer["text"].GetString().Should().Be("\U0001F600\uFFFDC");
        answer.Places().Should().HaveCount(3);
    }

    [Fact]
    public void Words_LeaveOutLayersThatAreOff()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [7 0 R] /D << /OFF [7 0 R] >> >> >>");
        pdf.Set(3, RawPdf.Page(resources: "/Properties << /Off 7 0 R >> /XObject << /Mark 8 0 R >>"));
        pdf.SetStream(5, "", RawPdf.ShowText("Shown") + " /OC /Off BDC " + RawPdf.ShowText("Hidden", 700) + " EMC /Mark Do");
        pdf.Set(7, "<< /Type /OCG /Name (Off) >>");
        pdf.SetStream(8, "/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /Font << /F1 6 0 R >> >> "
            + "/OC << /Type /OCMD /OCGs [7 0 R] /P /AllOn >>", RawPdf.ShowText("Watermark", 680));

        WordsOf(pdf).Should().Be("Shown");
    }

    [Fact]
    public void Words_ReadAFieldAndANoteAsTheyAreDrawn()
    {
        const string look = "/Type /XObject /Subtype /Form /BBox [0 0 300 20] /Resources << /Font << /F1 6 0 R >> >>";
        var pdf = new RawPdf("Page");
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R 8 0 R] /DA (/F1 12 Tf 0 g) >> >>");
        pdf.Set(3, RawPdf.Page("/Annots [7 0 R 8 0 R 9 0 R 13 0 R]"));
        pdf.Set(7, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Date) /V (2026-12-25) /Rect [72 600 372 620] /AP << /N 10 0 R >> >>");
        pdf.Set(8, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V (Not drawn yet) /Rect [72 500 372 520] >>");
        pdf.Set(9, "<< /Type /Annot /Subtype /FreeText /Contents (A note) /Rect [72 400 372 420] /AP << /N 11 0 R >> >>");
        pdf.Set(13, "<< /Type /Annot /Subtype /FreeText /F 2 /Contents (A hidden note) /Rect [72 300 372 320] /AP << /N 11 0 R >> >>");
        pdf.SetStream(10, look, "BT /F1 12 Tf 2 5 Td (25 December) Tj ET");
        pdf.SetStream(11, look, "BT /F1 12 Tf 2 5 Td (A note) Tj ET");

        WordsOf(pdf).Should().Be("Page\n25 December\nNot drawn yet\nA note");
    }

    [Fact]
    public void Words_ReadTextPaintedOverItselfOnce_AndDoubleLettersTwice()
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "", string.Concat(new[] { "72", "72.3", "72.6", "71.8" }.Select(
            x => $"BT /F1 12 Tf {x} 720 Td (A little bookkeeper) Tj ET ")) + RawPdf.ShowText("A little", 700));

        WordsOf(pdf).Should().Be("A little bookkeeper\nA little");
    }

    [Fact]
    public void Words_OfAPageWithAPartThatCannotBeUnpacked_AreThoseItDraws()
    {
        var pdf = new RawPdf("Good page");
        pdf.Set(3, RawPdf.Page(contents: "[5 0 R 8 0 R]"));
        pdf.SetStream(8, "/Filter /FlateDecode", "not packed");

        WordsOf(pdf).Should().Be("Good page");
    }

    private static string? WordsOf(RawPdf pdf)
    {
        using var program = Conversation.About(pdf.Build());
        return program.Ask("""{"ask":"words","page":0}""")["text"].GetString();
    }

    [Fact]
    public void WordsOfATurnedPage_ArePlacedAsItShows()
    {
        var pdf = new RawPdf("Hello");
        pdf.Set(3, RawPdf.Page("/Rotate 90 /UserUnit 2"));
        using var program = Conversation.About(pdf.Build());

        // Turned clockwise by a quarter, x 72 is 72 from the top and y 720 is 720 from the left. A unit is 2 points.
        var first = program.Ask("""{"ask":"words","page":0}""").Places()[0];

        first[1].Should().BeApproximately(144, 2);
        first[0].Should().BeInRange(1428, 1441);
        first[2].Should().BeInRange(1450, 1475);
    }

    [Fact]
    public void APageWithoutText_HasNone()
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "", "0 0 100 100 re f");
        using var program = Conversation.About(pdf.Build());

        var answer = program.Ask("""{"ask":"words","page":0}""");

        answer["text"].GetString().Should().BeEmpty();
        answer.Rest.Should().BeEmpty();
    }

    [Fact]
    public void Links_SayWhereTheyLead()
    {
        var pdf = TwoPages("/Rotate 0", $"/Annots [{string.Join(' ',
            Link("/Dest [7 0 R /XYZ 10 500 0]"),
            Link("/A << /S /URI /URI (https://example.com/a) >>", "/QuadPoints [72 720 300 720 72 712 300 712  72 708 110 708 72 700 110 700]"),
            Link("/A << /S /URI /URI (file:///etc/passwd) >>"),
            Link("/A << /S /Launch /F (calc.exe) >>"),
            Link($"/A << /S /URI /URI (https://example.com/{new string('a', 4000)}) >>"))}]");
        using var program = Conversation.About(pdf);

        var links = program.Ask("""{"ask":"links","page":0}""")["links"].EnumerateArray().ToList();

        links.Should().HaveCount(5);
        links[0].GetRawText().Should().Be("""{"boxes":[[72,72,300,92]],"page":1,"top":292}""");
        links[1].GetRawText().Should().Be("""{"boxes":[[72,72,300,80],[72,84,110,92]],"address":"https://example.com/a"}""");
        links[2].GetProperty("address").GetString().Should().Be("file:///etc/passwd", "the caller refuses it, and needs to know what it is");
        foreach (var elsewhere in links.Skip(3))
            elsewhere.EnumerateObject().Select(p => p.Name).Should().Equal("boxes");
    }

    [Theory]
    [InlineData("/Rotate 0", "/XYZ 10 500 0", 292)]
    [InlineData("/Rotate 0", "/FitH 500", 292)]
    [InlineData("/Rotate 90", "/XYZ 10 500 0", 10)]
    [InlineData("/Rotate 180", "/XYZ 10 500 0", 500)]
    [InlineData("/Rotate 270", "/XYZ 10 500 0", 602)]
    [InlineData("/Rotate 0 /CropBox [0 0 612 600] /UserUnit 2", "/XYZ 10 500 0", 200)]
    [InlineData("/Rotate 0", "/Fit", null)]
    [InlineData("/Rotate 0", "/XYZ null null null", null)]
    [InlineData("/Rotate 90", "/FitH 500", null)]
    public void HowFarDown_IsMeasuredOnThePageAsItShows(string target, string place, int? top)
    {
        using var program = Conversation.About(TwoPages(target, $"/Annots [{Link($"/Dest [7 0 R {place}]")}]"));

        var link = program.Ask("""{"ask":"links","page":0}""")["links"][0];

        link.GetProperty("page").GetRawText().Should().Be("1");
        if (top == null)
            link.TryGetProperty("top", out _).Should().BeFalse();
        else
            link.GetProperty("top").GetDouble().Should().BeApproximately(top.Value, 0.001);
    }

    [Fact]
    public void Outline_ListsHeadingsInOrder()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 10 0 R >>");
        pdf.Set(10, "<< /First 11 0 R /Last 13 0 R /Count 3 >>");
        pdf.Set(11, "<< /Title (Summary) /Dest [3 0 R /XYZ 0 696 0] /Next 13 0 R /First 12 0 R /Last 12 0 R >>");
        pdf.Set(12, "<< /Title (Costs) /Dest [3 0 R /Fit] >>");
        pdf.Set(13, $"<< /Title ({new string('t', 600)}) /A << /S /URI /URI (https://example.com) >> >>");
        using var program = Conversation.About(pdf.Build());

        var outline = program.Ask("""{"ask":"outline"}""")["outline"].EnumerateArray().Select(h => h.GetRawText());

        outline.Should().Equal(
            """{"level":1,"title":"Summary","page":0,"top":96}""",
            """{"level":2,"title":"Costs","page":0}""",
            $$"""{"level":1,"title":"{{new string('t', 500)}}"}""");
    }

    [Fact]
    public void AFileWithoutLinksOrOutline_HasNone()
    {
        using var program = Conversation.About(new RawPdf().Build());

        program.Ask("""{"ask":"links","page":0}""").Json.GetRawText().Should().Be("""{"links":[]}""");
        program.Ask("""{"ask":"outline"}""").Json.GetRawText().Should().Be("""{"outline":[]}""");
    }

    [Fact]
    public void AListTooLongForTheCaller_IsCut()
    {
        var address = new string('a', 3000);
        var annotations = string.Join(' ', Enumerable.Repeat(Link($"/A << /S /URI /URI (https://example.com/{address}) >>"), 7000));
        using var program = Conversation.About(TwoPages("", $"/Annots [{annotations}]"));

        var answer = program.Ask("""{"ask":"links","page":0}""");

        answer["links"].GetArrayLength().Should().BeInRange(4000, 6999);
        JsonSerializer.SerializeToUtf8Bytes(answer.Json).Length.Should().BeLessThan(Message.MaxJsonBytes);
    }

    private static string Link(string target, string more = "") =>
        $"<< /Type /Annot /Subtype /Link /Rect [72 700 300 720] {target} {more} >>";

    /// <summary>The first page, object 3, has <paramref name="first"/> among its entries, and the second is object 7.</summary>
    private static byte[] TwoPages(string second, string first)
    {
        var pdf = new RawPdf();
        pdf.Set(2, "<< /Type /Pages /Kids [3 0 R 7 0 R] /Count 2 >>");
        pdf.Set(3, RawPdf.Page(first));
        pdf.Set(7, RawPdf.Page(second));
        return pdf.Build();
    }
}
