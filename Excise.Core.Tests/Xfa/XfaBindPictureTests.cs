using AwesomeAssertions;
using Excise.Core.Xfa;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2019 / #2029: the bind-picture subset a user value is written through (XFA 3.3 p176: the bind
/// picture is the data's local format; p163 Rule 2: input that does not match the picture is canonical).
/// The corpus pictures are IMM 5257e's <c>date{YYYY-MM-DD}</c>, <c>num{99}</c> and
/// <c>text{999999999}|text{99999}</c>, and Ohio's <c>date{MM/DD/YYYY}</c>.
/// </summary>
public class XfaBindPictureTests
{
    [Theory]
    [InlineData("date{YYYY-MM-DD}")]
    [InlineData("date{MM/DD/YYYY}")]
    [InlineData("date{DD.MM.YYYY}")]
    [InlineData("num{99}")]
    [InlineData("text{999999999}|text{99999}")]
    public void TheSubset_IsSupported(string picture) => XfaBindPicture.TryCreate(picture).Should().NotBeNull();

    [Theory]
    [InlineData("num.integer{}")]          // the locale's integer pattern (p1150)
    [InlineData("num{($zzzz9.999)}")]      // currency, suppression, sign
    [InlineData("text{'('999')' 999-9999}")]
    [InlineData("date(fr){DD MMMM YYYY}")] // a locale and month names
    [InlineData("date{YYYY-MM-DD}|date{YYYYMMDD}")]
    [InlineData("time{HH:MM}")]
    [InlineData("date{YY-MM-DD}")]
    public void OutsideTheSubset_IsNotSupported(string picture) => XfaBindPicture.TryCreate(picture).Should().BeNull();

    [Theory]
    [InlineData("date{YYYY-MM-DD}", "2026-10-20", "2026-10-20")]
    [InlineData("date{YYYY-MM-DD}", "20261020", "2026-10-20")]
    [InlineData("date{MM/DD/YYYY}", "2026-10-20", "10/20/2026")]
    [InlineData("date{MM/DD/YYYY}", "10/20/2026", "10/20/2026")]
    [InlineData("num{99}", "5", "05")]
    [InlineData("num{99}", "05", "05")]
    [InlineData("num{99}", "12", "12")]
    [InlineData("text{999999999}|text{99999}", "12345", "12345")]
    [InlineData("text{999999999}|text{99999}", "123456789", "123456789")]
    [InlineData("num{99}", "", "")]
    public void Localize(string picture, string input, string data)
    {
        XfaBindPicture.TryCreate(picture)!.TryLocalize(input, out var result, out var error).Should().BeTrue(error);
        result.Should().Be(data);
    }

    [Theory]
    [InlineData("date{YYYY-MM-DD}", "2026-02-30")]
    [InlineData("date{YYYY-MM-DD}", "20/10/2026")]
    [InlineData("date{MM/DD/YYYY}", "20/10/2026")]
    [InlineData("num{99}", "123")]
    [InlineData("num{99}", "-1")]
    [InlineData("num{99}", "1.5")]
    [InlineData("text{999999999}|text{99999}", "1234")]
    [InlineData("text{999999999}|text{99999}", "12345-6789")]
    public void InputOfNeitherForm_IsRefused(string picture, string input)
        => XfaBindPicture.TryCreate(picture)!.TryLocalize(input, out _, out _).Should().BeFalse();
}
