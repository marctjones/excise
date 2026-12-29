using AwesomeAssertions;
using Excise.TestSupport;
using Xunit;

namespace Excise.Pages.Tests;

/// <summary>A page asked for with a turn (#2805) answers as the page would if the file turned it as well.</summary>
public class TurnTests
{
    [Theory]
    [InlineData(0, 90)]
    [InlineData(0, 180)]
    [InlineData(0, 270)]
    [InlineData(90, 90)]
    [InlineData(270, 180)]
    public void ATurn_IsOnTopOfTheFilesOwn(int rotation, int turn)
    {
        using var asked = Conversation.About(Pdf(rotation));
        using var expected = Conversation.About(Pdf((rotation + turn) % 360));

        asked.Ask(Draw(turn)).Rest.Should().Equal(expected.Ask(Draw(0)).Rest);
        var (words, others) = (asked.Ask(About("words", turn)), expected.Ask(About("words", 0)));
        words["text"].GetString().Should().Be("Some words\nin two lines");
        words.Places().Should().BeEquivalentTo(others.Places(), options => options.WithStrictOrdering());
        words.Places()[0].Should().Match<float[]>(box => box[0] < box[2] && box[1] < box[3]);
        var link = asked.Ask(About("links", turn))["links"][0];
        link.GetProperty("boxes").GetRawText().Should().Be(expected.Ask(About("links", 0))["links"][0].GetProperty("boxes").GetRawText());
    }

    [Theory]
    [InlineData(0, 90)]
    [InlineData(0, 180)]
    [InlineData(0, 270)]
    [InlineData(90, 90)]
    [InlineData(270, 180)]
    public void Marks_AreWhereTheyShowOnTheTurnedPage(int rotation, int turn)
    {
        using var asked = Conversation.About(Pdf(rotation));
        using var expected = Conversation.About(Pdf((rotation + turn) % 360));

        var marks = asked.Ask(About("marks", turn))["marks"];

        marks.GetArrayLength().Should().Be(2);
        marks.GetRawText().Should().Be(expected.Ask(About("marks", 0))["marks"].GetRawText());
        marks.GetRawText().Should().NotBe(asked.Marks()["marks"].GetRawText());
    }

    [Fact]
    public void HowFarDownALinkLeads_IsWithoutTheTurn()
    {
        using var program = Conversation.About(Pdf(0));

        foreach (var turn in new[] { 0, 90, 180, 270 })
            program.Ask(About("links", turn))["links"][0].GetProperty("top").GetDouble().Should().Be(92);
    }

    [Fact]
    public void ATurn_IsForOneQuestionOnly()
    {
        using var program = Conversation.About(Pdf(0));
        var upright = program.Ask(Draw(0)).Rest;

        program.Ask(Draw(90)).Rest.Should().NotEqual(upright);

        program.Ask("""{"ask":"draw","page":0,"scale":0.5,"x":0,"y":0,"width":400,"height":400}""").Rest.Should().Equal(upright);
    }

    [Theory]
    [InlineData("45")]
    [InlineData("360")]
    [InlineData("-90")]
    [InlineData("90.5")]
    [InlineData("\"90\"")]
    public void AnotherTurn_IsUnsupported(string turn)
    {
        using var program = Conversation.About(Pdf(0));

        foreach (var ask in new[] { "draw", "words", "links", "marks" })
            program.Ask($$"""{"ask":"{{ask}}","page":0,"turn":{{turn}},"scale":1,"x":0,"y":0,"width":9,"height":9}""")
                .Error.Should().Be("unsupported");
    }

    private static string Draw(int turn) =>
        $$"""{"ask":"draw","page":0,"turn":{{turn}},"scale":0.5,"x":0,"y":0,"width":400,"height":400}""";

    private static string About(string ask, int turn) => $$"""{"ask":"{{ask}}","page":0,"turn":{{turn}}}""";

    private static byte[] Pdf(int rotation)
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page($"/Rotate {rotation} /Annots [<< /Type /Annot /Subtype /Link /Rect [72 600 200 620] /Dest [3 0 R /XYZ 0 700 0] >> 8 0 R 9 0 R]"));
        pdf.Set(8, "<< /Type /Annot /Subtype /Highlight /C [1 1 0] /Rect [72 700 200 720] /QuadPoints [72 720 200 720 72 700 200 700] >>");
        pdf.Set(9, "<< /Type /Annot /Subtype /Text /Rect [300 700 318 718] /Contents (A note) >>");
        pdf.SetStream(5, "", RawPdf.ShowText("Some words") + " " + RawPdf.ShowText("in two lines", 700));
        return pdf.Build();
    }
}
