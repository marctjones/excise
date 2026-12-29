using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>Word lists for testing gaps come from files the person gives, and say where each word was found.</summary>
public class CandidateWordsTests
{
    private static CandidateWord? Find(CandidateWords words, string text) => words.Words.FirstOrDefault(w => w.Text == text);

    [Fact]
    public void Text_GivesWordsAndNamesOfSeveralWords()
    {
        var words = new CandidateWords();
        words.AddText("The payment went to Maria da Silva\nLopes, and J. O'Brien signed on 12/03/2021 for $1,200.50.", "letter.txt");

        Find(words, "Maria da Silva").Should().NotBeNull();
        Find(words, "Silva Lopes")!.IsName.Should().BeTrue("a name can be broken over two lines");
        Find(words, "J. O'Brien").Should().NotBeNull();
        Find(words, "12/03/2021").Should().NotBeNull();
        Find(words, "$1,200.50").Should().NotBeNull();
        Find(words, "payment")!.IsName.Should().BeFalse();
        words.Words.Select(w => w.Text).Should().NotContain(w => w.Contains("Lopes and"));
    }

    [Fact]
    public void AWordThatIsAlsoWrittenSmall_IsNoName()
    {
        var words = new CandidateWords();
        words.AddText("Payment is due. The payment to Harper is late.", "a.txt");

        Find(words, "Payment")!.IsName.Should().BeFalse();
        Find(words, "Harper")!.IsName.Should().BeTrue();
    }

    [Fact]
    public void AWordInSeveralFiles_ComesFirstAndNamesThem()
    {
        var words = new CandidateWords();
        words.AddText("Harper Harper Harper Harper met Quill.", "one.txt");
        words.AddText("Quill left.", "two.txt");

        var first = words.Words[0];
        first.Text.Should().Be("Quill");
        first.SourceCount.Should().Be(2);
        first.Sources.Should().Equal("one.txt", "two.txt");
        Find(words, "Harper")!.Mentions.Should().Be(4);
    }

    [Fact]
    public void ASavedWebPage_GivesItsTextOnly()
    {
        var words = new CandidateWords();
        words.AddFileText("<!DOCTYPE html><html><head><style>.Hidden{}</style><script>var Tracker='<b>Zed</b>';</script></head>" +
                          "<body><!-- Remark --><p title=\"Tooltip > Text\">Caf&eacute; owner <b>Anna</b> <a href=x>Quill</a></p><td>Harper</td></body></html>", "page.html");

        words.Words.Select(w => w.Text).Should().Contain(["Café", "Anna Quill", "Harper"])
            .And.NotContain(["Hidden", "Tracker", "Zed", "Remark", "Tooltip", "Quill Harper"]);
    }

    [Fact]
    public void ALanguageList_MarksNamesAndNeverOutranksAFile()
    {
        var words = new CandidateWords();
        words.AddFileText(CandidateWords.ListHeader + "\n# License: CC0\nSmith\tsurname\t900\nhouse\tword\t5000\nQuill\tsurname\t1\n", "en.tsv");
        words.AddText("Quill wrote.", "letter.txt");

        words.Words[0].Text.Should().Be("Quill");
        Find(words, "Quill")!.Sources.Should().Equal("letter.txt");
        Find(words, "Smith")!.IsName.Should().BeTrue();
        Find(words, "Smith")!.SourceCount.Should().Be(0);
        Find(words, "house")!.IsName.Should().BeFalse();
        words.Words.Select(w => w.Text).Should().NotContain("License");
    }

    [Fact]
    public void AFileWithANameOnEachLine_IsAListAndNoRunningText()
    {
        var words = new CandidateWords();
        words.AddFileText("# my names\nAnna Quill\r\nHarper\nvan der Berg\n", "names.txt");

        words.Words.Select(w => w.Text).Should().BeEquivalentTo("Anna Quill", "Harper", "van der Berg");
    }

    [Fact]
    public void APdf_GivesTheTextOfItsPages()
    {
        using var document = PdfDocument.Open(new RawPdf("Signed by Anna Quill").Build());
        var words = new CandidateWords();

        words.AddPdf(document, CandidateWords.ThisFile).Should().Be(0);

        Find(words, "Anna Quill")!.Sources.Should().Equal(CandidateWords.ThisFile);
    }
}
