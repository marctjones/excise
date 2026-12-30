using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Xfa;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2019 / #2029: a user value written into the data file through a field's bind picture (XFA 3.3 p176:
/// the data file holds the bind picture's local form; p163 Rule 2: the user's text is read through the
/// ui picture, then the bind picture, and is canonical when it matches neither). The pictures are the
/// corpus's: IMM 5257e (<c>date{YYYY-MM-DD}</c> with a ui picture, <c>num{99}</c>,
/// <c>text{999999999}|text{99999}</c>), Ohio (<c>date{MM/DD/YYYY}</c>, <c>num.integer{}</c>,
/// <c>num{($zzzz9.999)}</c>, <c>text{'('999')' 999-9999}</c>) and HSBC (<c>date{DD/MM/YYYY}</c>).
/// </summary>
public class XfaBindPictureTests
{
    private static XElement Field(string bind, string? ui = null, string? locale = null)
    {
        var field = new XElement("field", new XAttribute("name", "F"),
            new XElement("bind", new XAttribute("match", "once"), new XElement("picture", bind)));
        if (ui != null)
            field.Add(new XElement("ui", new XElement("picture", ui), new XElement("textEdit")));
        if (locale != null)
            field.SetAttributeValue("locale", locale);
        return field;
    }

    [Theory]
    [InlineData("date{YYYY-MM-DD}")]
    [InlineData("date{MM/DD/YYYY}")]
    [InlineData("date{DD/MM/YYYY}")]
    [InlineData("num{99}")]
    [InlineData("num.integer{}")]
    [InlineData("num{($zzzz9.999)}")]
    [InlineData("text{999999999}|text{99999}")]
    [InlineData("text{'('999')' 999-9999}")]
    [InlineData("time{HH:MM}")]
    public void TheCorpusPictures_AreApplied(string picture)
    {
        XfaBindPicture.Problem(Field(picture)).Should().BeNull();
        XfaBindPicture.TryCreate(Field(picture)).Should().NotBeNull();
    }

    [Theory]
    [InlineData("num{99.999E}", null)]           // the exponent symbol
    [InlineData("date{gY/M/D}", null)]           // an Asian era
    [InlineData("date(de){DD MMMM YYYY}", null)] // a locale the form does not define
    [InlineData("date{DD MMMM YYYY}", "de_DE")]
    public void APictureTheEngineCannotApply_HasAProblem(string picture, string? locale)
    {
        XfaBindPicture.Problem(Field(picture, locale: locale)).Should().NotBeNullOrEmpty();
        XfaBindPicture.TryCreate(Field(picture, locale: locale)).Should().BeNull();
    }

    [Theory]
    [InlineData("date{YYYY-MM-DD}", "2026-10-20", "2026-10-20")]
    [InlineData("date{YYYY-MM-DD}", "20261020", "2026-10-20")]
    [InlineData("date{MM/DD/YYYY}", "2026-10-20", "10/20/2026")]
    [InlineData("date{MM/DD/YYYY}", "10/20/2026", "10/20/2026")]
    [InlineData("date{DD/MM/YYYY}", "2026-10-20", "20/10/2026")]
    [InlineData("num{99}", "5", "05")]
    [InlineData("num{99}", "05", "05")]
    [InlineData("num{99}", "12", "12")]
    [InlineData("num.integer{}", "1234", "1,234")]
    [InlineData("num.integer{}", "1,234", "1,234")]
    [InlineData("num{($zzzz9.999)}", "12.5", " $12.500 ")]
    [InlineData("num{($zzzz9.999)}", "-3", "($3.000)")]
    [InlineData("num{($zzzz9.999)}", "($3.000)", "($3.000)")]
    [InlineData("text{999999999}|text{99999}", "12345", "12345")]
    [InlineData("text{999999999}|text{99999}", "123456789", "123456789")]
    [InlineData("text{'('999')' 999-9999}", "6145551234", "(614) 555-1234")]
    [InlineData("text{'('999')' 999-9999}", "(614) 555-1234", "(614) 555-1234")]
    [InlineData("num{99}", "", "")]
    public void Localize(string picture, string input, string data)
    {
        XfaBindPicture.TryCreate(Field(picture))!.TryLocalize(input, held: false, out var result, out var fits, out var error).Should().BeTrue(error);
        result.Should().Be(data);
        fits.Should().BeTrue();
    }

    [Fact]
    public void TheUiPicture_ReadsWhatTheUserTypes()
    {
        // IMM 5257e: bind date{YYYY-MM-DD}, ui date{YYYY-MM-DD}|date{YYYYMMDD}|date{YYYY/MM/DD}.
        var picture = XfaBindPicture.TryCreate(Field("date{YYYY-MM-DD}", "date{YYYY-MM-DD}|date{YYYYMMDD}|date{YYYY/MM/DD}"))!;
        picture.TryLocalize("2026/10/20", held: false, out var data, out _, out var error).Should().BeTrue(error);
        data.Should().Be("2026-10-20");
    }

    [Theory]
    [InlineData("date{YYYY-MM-DD}", "2026-02-30")]
    [InlineData("date{YYYY-MM-DD}", "20/10/2026")]
    [InlineData("date{MM/DD/YYYY}", "20/10/2026")]
    [InlineData("num{99V99}", "1234")]    // 12.34 through the picture, 1234 as written
    [InlineData("num{99}", "abc")]
    [InlineData("text{999999999}|text{99999}", "1234")]
    [InlineData("text{999999999}|text{99999}", "12345-6789")]
    public void InputOfNeitherForm_IsRefused(string picture, string input)
        => XfaBindPicture.TryCreate(Field(picture))!.TryLocalize(input, held: false, out _, out _, out _).Should().BeFalse();

    /// <summary>#2622: Georgia's wage fields bind through 9.99 and show zzzzzz99, so 1000 is stored plain.</summary>
    [Theory]
    [InlineData("num{9.99}", "1000", "1000")]
    [InlineData("num{9.99}", "10", "10")]
    [InlineData("num{99}", "123", "123")]
    [InlineData("num{99}", "-1", "-1")]
    [InlineData("num{99}", "1.5", "1.5")]        // the picture would round it to 02
    public void ANumberThePictureCannotHold_IsStoredPlain_AndReadsBackTheSame(string picture, string input, string data)
    {
        var field = Field(picture);
        XfaBindPicture.TryCreate(field)!.TryLocalize(input, held: false, out var result, out var fits, out var error).Should().BeTrue(error);
        result.Should().Be(data);
        fits.Should().BeFalse();
        XfaFieldPictures.Canonical(field, result).Should().Be(input);
    }
}
