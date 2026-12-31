using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Redaction.AttachedFiles;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>Kept text attachments: text written with codes (#2763), amounts and dates written another way (#2764).</summary>
public class AttachedTextTests
{
    private static AttachedText.Result Redact(
        string text, string term, WrittenText.Syntax syntax = WrittenText.Syntax.Markup, bool captured = false) =>
        AttachedText.Redact(text, syntax, [term], new MatchRules(CaseSensitive: false, WholeWord: false, captured ? SeparatorMatching.Default with { IgnoreSeparators = true } : SeparatorMatching.Default));

    [Theory]
    [InlineData("<n>Test GmbH &amp; Co. KG</n>")]
    [InlineData("<n>Test GmbH &#38; Co. KG</n>")]
    [InlineData("<n>Test GmbH &#x26; Co. KG</n>")]
    [InlineData("<n>Test&nbsp;GmbH &amp; Co.&#160;KG</n>")]
    [InlineData("<n><![CDATA[Test GmbH & Co. KG]]></n>")]
    public void ATermWrittenWithCodes_IsCut_AndNothingElse(string markup)
    {
        var result = Redact("<a>x &lt; y &amp; z</a>" + markup, "Test GmbH & Co. KG");

        result.Doubt.Should().BeNull();
        result.Text.Should().StartWith("<a>x &lt; y &amp; z</a><n>").And.EndWith("</n>");
        result.Text.Should().NotContain("Test").And.NotContain("KG");
    }

    [Fact]
    public void ACharacterCodeOfTwoUnits_GoesWhole() =>
        Redact("<n>a &#x1F600;b</n>", "\U0001F600b").Text.Should().Be("<n>a </n>");

    [Theory]
    [InlineData("{\"n\":\"Test GmbH \\u0026 Co. KG\"}", "Test GmbH & Co. KG", "{\"n\":\"\"}")]
    [InlineData("{\"n\":\"M\\u00fcller\\/S\\u00f6hne\"}", "Müller/Söhne", "{\"n\":\"\"}")]
    public void JsonEscapes_AreRead(string json, string term, string expected) =>
        Redact(json, term, WrittenText.Syntax.Json).Text.Should().Be(expected);

    [Theory]
    [InlineData("529,87", "529.87")]
    [InlineData("529,87 €", "529.8700")]
    [InlineData("EUR 1.234,50", "1234.5")]
    [InlineData("1,234.50", "1.234,50")]
    [InlineData("1 234,50", "1234.50")]
    [InlineData("1.234", "1234.00")]
    [InlineData("300", "300.00")]
    [InlineData("Summe 529,87", "529.87")]
    [InlineData("-529,87", "529.87")]
    [InlineData("05.03.2018", "20180305")]
    [InlineData("05.03.2018", "2018-03-05")]
    [InlineData("5.3.18", "20180305")]
    [InlineData("20180305", "05.03.2018")]
    [InlineData("5. März 2018", "20180305")]
    [InlineData("March 5, 2018", "2018-03-05")]
    [InlineData("5 mars 2018", "20180305")]
    [InlineData("03/05/2018", "20180305")]
    [InlineData("Datum: 05.03.2018", "20180305")]
    [InlineData("DE02 1203 0000 0000 2020 51", "DE02120300000000202051")]
    [InlineData("DE02120300000000202051", "DE02 1203 0000 0000 2020 51")]
    public void AValueWrittenAnotherWay_IsCutWhole(string onPage, string inFile)
    {
        var result = Redact($"<?xml version=\"1.0\"?><a id=\"7\"><v c=\"EUR\">{inFile}</v><w>88.12</w></a>", onPage);

        result.Text.Should().Be("<?xml version=\"1.0\"?><a id=\"7\"><v c=\"EUR\"></v><w>88.12</w></a>");
        result.Doubt.Should().BeNull();
    }

    [Fact]
    public void AnAmount_IsFoundBetweenCsvCommas() =>
        Redact("a,529.87,20180305\n", "529,87", WrittenText.Syntax.Plain).Text.Should().Be("a,,20180305\n");

    [Fact]
    public void ADateWithATime_LosesTheDate() =>
        Redact("<d>2018-03-05T10:00:00</d><e>201803051000</e>", "05.03.2018").Text.Should().Be("<d>T10:00:00</d><e>1000</e>");

    [Theory]
    [InlineData("529,87", "<v>1529.87</v><v>529.88</v><v>5.2987</v>")]
    [InlineData("5,03", "<v>05.03.2018</v>")]
    [InlineData("05.03.2018", "<v>20180306</v><v>120180305</v>")]
    [InlineData("1,00", "<?xml version=\"1.0\"?><v x=\"urn:example:Entity:100\">2.00</v>")]
    [InlineData("Main Street 15", "<v>15.00</v><v>15</v>")]
    public void OtherValues_StayAndRaiseNoDoubt(string onPage, string file) =>
        Redact(file, onPage).Should().Be(new AttachedText.Result(null, false, null));

    [Fact]
    public void AnEqualWholeNumber_IsLeft_AndSaid()
    {
        var result = Redact("<v>300</v>", "300,00");

        result.Text.Should().BeNull();
        result.Doubt.Should().Contain("whole number").And.NotContain("300");
    }

    [Theory]
    [InlineData("<p>Kunden <b>AG</b> Mitte</p>")]
    [InlineData("<p>Kun<i>den</i> AG Mitte</p>")]
    [InlineData("<a>Kunden</a><a>AG Mitte</a>")]
    public void ATermSplitAcrossElements_IsSaid(string markup) =>
        Redact(markup, "Kunden AG Mitte").Doubt.Should().Contain("several elements");

    [Fact]
    public void ACodeExciseCannotRead_IsSaid() =>
        Redact("<n>&company;</n>", "Kunden AG Mitte").Doubt.Should().Contain("cannot read");

    [Fact]
    public void ACutThatJoinsTheTermAgain_IsCutAgain() =>
        Redact("<n>KESKESTRELTREL &amp;</n>", "KESTREL", captured: true).Text.Should().Be("<n> &amp;</n>");

    [Fact]
    public void WordForms_AreCutInCodedText() =>
        AttachedText.Redact("<n>&quot;geese&quot;</n>", WrittenText.Syntax.Markup, ["goose"], new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Default with { WordForms = true })).Text.Should().Be("<n>&quot;&quot;</n>");
}
