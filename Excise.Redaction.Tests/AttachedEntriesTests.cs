using System.Text.Json;
using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Redaction.AttachedFiles;
using Xunit;
using static Excise.Redaction.AttachedFiles.AttachedText;
using static Excise.Redaction.AttachedFiles.WrittenText;

namespace Excise.Redaction.Tests;

/// <summary>Kept data files lose the whole entry where a cut word could be read back from the rest of it.</summary>
public class AttachedEntriesTests
{
    private static Result Redact(string text, Syntax syntax, string term = "name") =>
        AttachedText.Redact(text, syntax, [term], new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Default));

    [Theory]
    [InlineData("""{"applicant_name":"x","b":1}""", """{"b":1}""")]
    [InlineData("""{"a":1, "applicant_name": {"b":[1,2]}}""", """{"a":1}""")]
    [InlineData("""{"applicant_name":1,"name2":2}""", "{}")]
    [InlineData("""{"a":1,"name1":1,"b":2,"name2":2,"name3":3}""", """{"a":1,"b":2}""")]
    [InlineData("""{"field":"applicant_name","b":"My name is here"}""", """{"b":"My  is here"}""")]
    [InlineData("""{"field":"applicant_\u006eame","b":"name"}""", """{"b":""}""")]
    [InlineData("""["applicant_name","b"]""", """["","b"]""")]
    [InlineData("""{"a":{"b":{"first_name":1},"c":2}}""", """{"a":{"b":{},"c":2}}""")]
    [InlineData("""{"b":"see https:\/\/example.org\/your-name now"}""", """{"b":"see  now"}""")]
    public void Json_LosesTheEntry_AndStaysValid(string json, string expected)
    {
        var result = Redact(json, Syntax.Json);

        result.Text.Should().Be(expected);
        result.Doubt.Should().BeNull();
        JsonDocument.Parse(result.Text!).Dispose();
    }

    [Theory]
    [InlineData("true", """{"a":true,"b":[true,1]}""", """{"b":[null,1]}""")]
    [InlineData("529,87", """{"a":529.87,"b":1}""", """{"b":1}""")]
    public void JsonLiterals_CannotBeCut_SoTheEntryGoes(string term, string json, string expected) =>
        Redact(json, Syntax.Json, term).Text.Should().Be(expected);

    [Theory]
    [InlineData("<a><first_name>x<b/></first_name><c>1</c></a>", "<a><c>1</c></a>")]
    [InlineData("<a><c field=\"first_name\" d=\"1\">x</c></a>", "<a><c d=\"1\">x</c></a>")]
    [InlineData("<a><c first_name=\"1\">x</c></a>", "<a><c>x</c></a>")]
    [InlineData("<a><c>first_name</c><d>My name is</d></a>", "<a><d>My  is</d></a>")]
    [InlineData("<a><c><![CDATA[first_name]]></c><d label=\"My name is\"/></a>", "<a><d label=\"My  is\"/></a>")]
    [InlineData("<a><!-- first_name --><?first_name x?><c/></a>", "<a><c/></a>")]
    [InlineData("<a xmlns:n=\"http://name.org/x\"><n:c>1</n:c></a>", "<a xmlns:n=\"urn:x:1\"><n:c>1</n:c></a>")]
    [InlineData("<a xmlns:name=\"urn:q\"><name:c>1</name:c><d/></a>", "<a><d/></a>")]
    [InlineData("<a><c>name</c></a>", "<a><c></c></a>")]
    public void Xml_LosesTheEntry_AndStaysWellFormed(string xml, string expected)
    {
        var result = Redact(xml, Syntax.Markup);

        result.Text.Should().Be(expected);
        XDocument.Parse(result.Text!);
    }

    [Fact]
    public void AnXmlFileNamedAfterTheTerm_GoesEmpty() =>
        Redact("<?xml version=\"1.0\"?><first_name><c>1</c></first_name>", Syntax.Markup).Text.Should().BeEmpty();

    [Theory]
    [InlineData("table", "<p>a</p><table class=x><tr><td>b</td></tr></table>", "<p>a</p><tr><td>b</td></tr>")]
    [InlineData("function", "<p>My function is</p><script>function a() { if (1<2) b(); }</script>", "<p>My  is</p>")]
    [InlineData("name", "<a href=\"https://example.org/your-name\" title=\"My name is\">x</a>", "<a title=\"My  is\">x</a>")]
    [InlineData("name", "<p style='font-name: x y' id=first_name>x<br>y < z</p>", "<p>x<br>y < z</p>")]
    [InlineData("script", "<p>a</p><script>alert(1)</script>b", "<p>a</p>b")]
    public void Html_LosesTheTagOrAttribute_AndKeepsItsText(string term, string html, string expected) =>
        Redact(html, Syntax.Html, term).Text.Should().Be(expected);

    [Theory]
    [InlineData("id,first_name,c\n1,x,My name is\n", "id,,c\n1,x,My  is\n")]
    [InlineData("id;\"first_name\";c\r\n1;\"a;b\"\"name\";3", "id;;c\r\n1;;3")]
    [InlineData("a b see https://x.org/name,c", "a b see ,c")]
    public void Csv_LosesTheCell_AndKeepsItsColumns(string csv, string expected) =>
        Redact(csv, Syntax.Csv).Text.Should().Be(expected);

    [Theory]
    [InlineData("See [this](https://example.org/your-name) and www.name.org.", "See [this]() and .")]
    [InlineData("Write to first.name@example.org today", "Write to  today")]
    [InlineData("See https://example.org/%6Eame now", "See  now")]
    public void AnAddressInText_GoesWhole(string text, string expected) =>
        Redact(text, Syntax.Plain).Text.Should().Be(expected);

    [Theory]
    [InlineData(nameof(Syntax.Json), "{\"name\":")]
    [InlineData(nameof(Syntax.Json), "")]
    [InlineData(nameof(Syntax.Markup), "<a name=\"")]
    [InlineData(nameof(Syntax.Html), "<name <!-- <![CDATA[ name")]
    [InlineData(nameof(Syntax.Html), "<!DOCTYPE name [ <!ENTITY")]
    [InlineData(nameof(Syntax.Csv), "\"name")]
    public void ADamagedFile_IsStillCut(string syntax, string text) =>
        (Redact(text, Enum.Parse<Syntax>(syntax)).Text ?? "").Should().NotContain("name");

    [Fact]
    public void DeepNesting_IsNoProblem()
    {
        Redact(new string('[', 100_000) + "\"name\"", Syntax.Json).Text.Should().NotContain("name");
        Redact(string.Concat(Enumerable.Repeat("<a>", 20_000)) + "name" + string.Concat(Enumerable.Repeat("</a>", 20_000)), Syntax.Markup)
            .Text.Should().NotContain("name");
    }
}
