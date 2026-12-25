using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Xfa;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2636 / #2638: typed numbers and dates are read the way the field shows them, and never guessed.</summary>
public class XfaTypedValueTests
{
    private static XElement Field(string widget, string value, string? format, string? ui, string locale)
    {
        var numbers = locale switch
        {
            "pl_PL" => (",", "\u00a0"),
            "de_DE" => (",", "."),
            _ => (".", ","),
        };
        var field = new XElement("field", new XAttribute("locale", locale),
            new XElement("ui", new XElement(widget), ui == null ? null : new XElement("picture", ui)),
            new XElement("value", new XElement(value)),
            format == null ? null : new XElement("format", new XElement("picture", format)));
        var root = new XElement("subform", field);
        XfaLocaleSet.Attach(root, new XElement("localeSet", new XElement("locale", new XAttribute("name", locale),
            new XElement("numberSymbols",
                new XElement("numberSymbol", new XAttribute("name", "decimal"), numbers.Item1),
                new XElement("numberSymbol", new XAttribute("name", "grouping"), numbers.Item2)))));
        return field;
    }

    [Theory]
    [InlineData("integer", "num{z,zzz,zzz,zz9}", "en_US", "1,234", "1234")]
    [InlineData("integer", "num{z,zzz,zzz,zz9}", "en_US", "1234", "1234")]
    [InlineData("integer", "num{zz9}", "en_US", "1,234,567", "1234567")]
    [InlineData("decimal", null, "en_US", "1,234.50", "1234.50")]
    [InlineData("decimal", null, "pl_PL", "1234,50", "1234.50")]
    [InlineData("decimal", null, "pl_PL", "1 234,50", "1234.50")]
    [InlineData("decimal", null, "pl_PL", "1234.50", "1234.50")]
    [InlineData("decimal", null, "de_DE", "1.234,50", "1234.50")]
    [InlineData("integer", null, "de_DE", "1.234", "1234")]
    public void ANumber_IsReadInTheFieldsStyle(string value, string? ui, string locale, string typed, string canonical)
    {
        XfaTypedValue.TryRead(Field("numericEdit", value, null, ui, locale), typed, held: false, out var read, out var problem)
            .Should().BeTrue(problem);
        read.Should().Be(canonical);
    }

    [Theory]
    [InlineData("integer", "num{z,zzz,zzz,zz9}", "en_US", "1234,50")]
    [InlineData("integer", "num{z,zzz,zzz,zz9}", "en_US", "1,2345")]
    [InlineData("integer", "num{z,zzz,zzz,zz9}", "en_US", "1234,567")]
    [InlineData("decimal", null, "en_US", "12,5")]
    [InlineData("decimal", null, "en_US", "abc")]
    [InlineData("decimal", null, "de_DE", "1.234")]   // 1234 or 1.234
    public void ANumberThatIsUnclear_IsRefused(string value, string? ui, string locale, string typed)
        => XfaTypedValue.TryRead(Field("numericEdit", value, null, ui, locale), typed, held: false, out _, out _).Should().BeFalse();

    /// <summary>#2674: Canada's IMM 5650 keeps a date as a number, shown through num{zzzz-zz-zz}.</summary>
    [Theory]
    [InlineData("num{zzzz-zz-zz}", "2020-01-31", "20200131", "2026-12-31")]
    [InlineData("num{zzzz-zz-zz}", "20200131", "20200131", "2026-12-31")]
    [InlineData("num{999-9999}", "555-0143", "5550143", "123-4567")]
    [InlineData("num{zzz,zz9.99}", "1234.50", "1234.50", "1234.5")]
    public void ANumberShownInGroups_IsReadThatWay_AndSaysSo(string format, string typed, string canonical, string example)
    {
        var field = Field("numericEdit", "decimal", format, null, "en_US");

        XfaTypedValue.TryRead(field, typed, held: false, out var read, out var problem).Should().BeTrue(problem);
        read.Should().Be(canonical);

        XfaTypedValue.TryRead(field, "hier", held: false, out _, out problem).Should().BeFalse();
        problem.Should().EndWith($"like {example}");
    }

    [Fact]
    public void AHeldValue_IsTakenAsItIs()
    {
        XfaTypedValue.TryRead(Field("numericEdit", "decimal", null, null, "de_DE"), "1.234", held: true, out var read, out _).Should().BeTrue();
        read.Should().Be("1.234", "undo puts back the value, not a reading of it");
    }

    [Theory]
    [InlineData("DD/MM/YYYY", "31/01/2020", "2020-01-31")]
    [InlineData("DD/MM/YYYY", "5/3/2020", "2020-03-05")]
    [InlineData("DD/MM/YYYY", "2020-01-31", "2020-01-31")]
    [InlineData(null, "Jan 31, 2020", "2020-01-31")]
    public void ADate_IsReadInTheFieldsStyle(string? format, string typed, string canonical)
    {
        XfaTypedValue.TryRead(Field("dateTimeEdit", "date", format, null, "en_US"), typed, held: false, out var read, out var problem)
            .Should().BeTrue(problem);
        read.Should().Be(canonical);
    }

    [Fact]
    public void ADateTheFieldCannotRead_IsRefusedInTheFormsOwnStyle()
    {
        XfaTypedValue.TryRead(Field("dateTimeEdit", "date", "DD/MM/YYYY", null, "en_US"), "01/31/2020", held: false, out _, out var problem)
            .Should().BeFalse();
        problem.Should().Contain("DD/MM/YYYY");
    }
}
