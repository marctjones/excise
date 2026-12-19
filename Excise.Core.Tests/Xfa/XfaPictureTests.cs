using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Xfa;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2019 / #2033: the picture-clause engine against the XFA 3.3 specification's own worked examples
/// (chapter 26, p1150-1185, and p163-165), transcribed from the page cited. Where the spec contradicts
/// itself the row says which reading is pinned. Locale data comes from the root locale (en_US, p154)
/// or from a <c>localeSet</c> written here, never from the machine.
/// </summary>
public class XfaPictureTests
{
    private const string LocaleNs = "http://www.xfa.org/schema/xfa-locale-set/2.7/";

    private static readonly XfaLocaleSet Root = new(null);

    /// <summary>fr_FR as the HSBC form's localeSet defines it, also registered as "fr" for <c>date(fr){}</c>.</summary>
    private static readonly XfaLocaleSet French = new(XElement.Parse(
        $"""
        <localeSet xmlns="{LocaleNs}">
          <locale name="fr_FR">{FrenchBody}</locale>
          <locale name="fr">{FrenchBody}</locale>
        </localeSet>
        """, LoadOptions.PreserveWhitespace));

    private const string FrenchBody =
        "<calendarSymbols name=\"gregorian\">"
        + "<monthNames><month>janvier</month><month>février</month><month>mars</month><month>avril</month><month>mai</month><month>juin</month><month>juillet</month><month>août</month><month>septembre</month><month>octobre</month><month>novembre</month><month>décembre</month></monthNames>"
        + "<monthNames abbr=\"1\"><month>janv.</month><month>févr.</month><month>mars</month><month>avr.</month><month>mai</month><month>juin</month><month>juil.</month><month>août</month><month>sept.</month><month>oct.</month><month>nov.</month><month>déc.</month></monthNames>"
        + "<dayNames><day>dimanche</day><day>lundi</day><day>mardi</day><day>mercredi</day><day>jeudi</day><day>vendredi</day><day>samedi</day></dayNames>"
        + "</calendarSymbols>"
        + "<datePatterns><datePattern name=\"full\">EEEE D MMMM YYYY</datePattern><datePattern name=\"long\">D MMMM YYYY</datePattern><datePattern name=\"med\">D MMM YY</datePattern><datePattern name=\"short\">DD/MM/YY</datePattern></datePatterns>"
        + "<numberPatterns><numberPattern name=\"numeric\">z,zz9.zzz</numberPattern><numberPattern name=\"currency\">z,zz9.99 $</numberPattern><numberPattern name=\"percent\">z,zz9%</numberPattern></numberPatterns>"
        + "<numberSymbols><numberSymbol name=\"decimal\">,</numberSymbol><numberSymbol name=\"grouping\"> </numberSymbol></numberSymbols>"
        + "<currencySymbols><currencySymbol name=\"symbol\">€</currencySymbol><currencySymbol name=\"isoname\">EUR</currencySymbol></currencySymbols>";

    private static string Format(string picture, string canonical, XfaLocaleSet? set = null, string? locale = null)
    {
        var parsed = XfaPicture.Parse(picture);
        parsed.Should().NotBeNull();
        parsed!.Unsupported.Should().BeNull();
        parsed.TryFormat(canonical, set ?? Root, locale, out var text).Should().BeTrue($"{canonical} fits {picture}");
        return text;
    }

    private static string? ParseInput(string picture, string input, XfaLocaleSet? set = null, string? locale = null)
    {
        var parsed = XfaPicture.Parse(picture)!;
        parsed.Unsupported.Should().BeNull();
        return parsed.TryParse(input, set ?? Root, locale, out var canonical) ? canonical : null;
    }

    // ------------------------------------------------------------------------------ numeric (p1177-1182)

    [Theory]
    // Example 26.3 (p1152); 26.1 prints "2,157.5" for the same picture, which its '9' symbols rule out.
    [InlineData("num{'You owe' zz,zz9.99'!'}", "2157.5", "You owe 2,157.50!")]
    [InlineData("num{'You owe' zz,zz9.99'!'}", "50.6", "You owe 50.60!")]
    // Example 26.25 (p1180), lowercase z.
    [InlineData("num{zz9.zzz}", "1.234", "1.234")]
    [InlineData("num{zz9.zzz}", "123.456", "123.456")]
    [InlineData("num{zz9.zzz}", "123", "123")]
    [InlineData("num{zz9.zzz}", "123.", "123.")]
    [InlineData("num{zz9.zzz}", "123.0", "123.0")]
    [InlineData("num{zz9.zzz}", "123.000", "123.000")]
    [InlineData("num{ZZ9.ZZZ}", "123", "123.")]
    [InlineData("num{ZZ9.ZZZ}", "123.456", "123.456")]
    // Example 26.26 (p1180), the 8 symbol.
    [InlineData("num{zzz,zz9.8888}", "123456.000", "123,456.000")]
    [InlineData("num{zzz,zz9.8888}", "123456.0", "123,456.0")]
    [InlineData("num{zzz,zz9.8888}", "123456", "123,456")]
    [InlineData("num{zzz,zz9.88}", "123456", "123,456")]
    [InlineData("num{zzz,zz9.88888888}", "12345.67", "12,345.67")]
    [InlineData("num{zzz,zz9.88888888}", "12345.0000", "12,345.0000")]
    [InlineData("num{zzz,zz9.8}", "12345.6789", "12,345.6789")]
    [InlineData("num{zzz,zz9.8}", "12345.", "12,345")]
    // Example 26.27 (p1181), percent.
    [InlineData("num{zz9%}", "0.12", "12%")]
    [InlineData("num{zzz,zz9.99%}", "12.345", "1,234.50%")]
    // Example 26.28 (p1181-1182), signs and radix.
    [InlineData("num{S999v99}", "-1.23", "-00123")]
    [InlineData("num{S999V99}", "1.23", " 001.23")]
    [InlineData("num{S999V99}", "123", " 123.00")]
    [InlineData("num{SZZ9.99}", "-12.3", "- 12.30")]
    [InlineData("num{szz9.99}", "123", "123.00")]
    [InlineData("num{szz9.99}", "-123", "-123.00")]
    // The table (p1178) writes DB as "spaces otherwise"; this row of the example prints none, its CR row
    // prints them. The table is pinned.
    [InlineData("num{$z,zz9.99DB}", "1234", "$1,234.00  ")]
    [InlineData("num{$z,zz9.99db}", "1234", "$1,234.00")]
    [InlineData("num{$z,zz9.99DB}", "-1234", "$1,234.00DB")]
    // The corpus: Ohio's bind picture (parentheses are spaces for a positive value, p1178) and IMM's num{99}.
    [InlineData("num{($zzzz9.999)}", "12.5", " $12.500 ")]
    [InlineData("num{($zzzz9.999)}", "-12.5", "($12.500)")]
    [InlineData("num{99}", "5", "05")]
    // Rounding to the picture's fraction digits.
    [InlineData("num{z,zz9.99}", "0.00000000", "0.00")]
    [InlineData("num{z,zz9.99}", "2.005", "2.01")]
    [InlineData("num{z,zz9.99}", "999.995", "1,000.00")]
    // A grouped picture is open-ended (the locale patterns, p1156); the integer is grouped as the picture groups.
    [InlineData("num{z,zz9.99}", "9999.995", "10,000.00")]
    [InlineData("num.integer{}", "1234567", "1,234,567")]
    public void Numeric_Format(string picture, string canonical, string expected)
        => Format(picture, canonical).Should().Be(expected);

    [Theory]
    [InlineData("num{99}", "123")]           // more integer digits than the picture has
    [InlineData("num{zz9.99}", "999.995")]   // rounding carries into a fourth integer digit
    [InlineData("num{zz9.99}", "-1")]        // negative, and the picture has no sign symbol
    [InlineData("num{zz9}", "abc")]          // not a canonical number
    public void Numeric_ValueThatDoesNotFit_IsNoMatch(string picture, string canonical)
        => XfaPicture.Parse(picture)!.TryFormat(canonical, Root, null, out _).Should().BeFalse();

    [Theory]
    // Example 26.29 (p1182).
    [InlineData("num{99V99}", "1050", "10.50")]
    [InlineData("num{99V99}", "3125", "31.25")]
    [InlineData("num{z999}", "150", "150")]
    [InlineData("num{z999}", "0150", "150")]
    [InlineData("num{z,zz9.99}", "10.50", "10.50")]
    [InlineData("num{z,zz9.99}", "3,125.00", "3125.00")]
    [InlineData("num{$z,zz9.99DB}", "$1,234.00", "1234.00")]
    [InlineData("num{$z,zz9.99DB}", "$1,234.00DB", "-1234.00")]
    // Example 26.4 (p1153).
    [InlineData("num{'You owe' zz,zz9.99'!'}", "You owe 2,157.50!", "2157.50")]
    // Example 26.27 (p1181).
    [InlineData("num{zz9%}", "12%", "0.12")]
    // p1182: S9999 accepts -5000, +5000 and 5000.
    [InlineData("num{S9999}", "-5000", "-5000")]
    [InlineData("num{S9999}", "+5000", "5000")]
    [InlineData("num{S9999}", "5000", "5000")]
    // The corpus.
    [InlineData("num{($zzzz9.999)}", "($12.500)", "-12.500")]
    [InlineData("num{($zzzz9.999)}", " $12.500 ", "12.500")]
    [InlineData("num{99}", "05", "5")]
    [InlineData("num.integer{}", "1,234,567", "1234567")]
    public void Numeric_Parse(string picture, string input, string canonical)
        => ParseInput(picture, input).Should().Be(canonical);

    [Theory]
    [InlineData("num{99}", "5")]             // two digits required
    [InlineData("num{z,zz9.99}", "1234.5")]  // p163 Rule 2: canonical input does not match; the caller keeps it as is
    public void Numeric_InputThatDoesNotMatch_IsNoMatch(string picture, string input)
        => ParseInput(picture, input).Should().BeNull();

    // ---------------------------------------------------------------------------------- text (p1183-1184)

    [Theory]
    // Example 26.31 (p1183).
    [InlineData("text{A9A 9A9}", "K1S5K2", "K1S 5K2")]
    [InlineData("text{'+1 ('999') '999-9999}", "6135551212", "+1 (613) 555-1212")]
    [InlineData("text{999.999.9999}", "6135551212", "613.555.1212")]
    // The corpus: Ohio's telephone, IMM's postal code (alternatives, p1159).
    [InlineData("text{'('999')' 999-9999}", "6145551234", "(614) 555-1234")]
    [InlineData("text{99999-9999}|text{99999}", "123456789", "12345-6789")]
    [InlineData("text{99999-9999}|text{99999}", "12345", "12345")]
    public void Text_Format(string picture, string canonical, string expected)
        => Format(picture, canonical).Should().Be(expected);

    [Theory]
    // Example 26.32 (p1184).
    [InlineData("text{AAA-9999-X}", "ABC-1234-5", "ABC12345")]
    [InlineData("text{AAA-9999-X}", "ABC-1234-D", "ABC1234D")]
    [InlineData("text{AAA-9999-X}", "123-4567-8", null)]
    [InlineData("text{'('999')' 999-9999}", "(614) 555-1234", "6145551234")]
    public void Text_Parse(string picture, string input, string? canonical)
        => ParseInput(picture, input).Should().Be(canonical);

    // -------------------------------------------------- alternatives, null and zero (p1158-1159, p1184-1185)

    private const string Telephone = "null{'No data'} | null{} | text{999*9999} | text{999*999*9999}";

    [Theory]
    // Example 26.11 (p1159); "" and "No data" are the null value.
    [InlineData("555 1212", "5551212")]
    [InlineData("613 555 1212", "6135551212")]
    [InlineData("", "")]
    [InlineData("No data", "")]
    [InlineData("Hello", null)]
    public void Alternatives_Parse(string input, string? canonical)
        => ParseInput(Telephone, input).Should().Be(canonical);

    [Theory]
    // Example 26.12 (p1159): the null value formats through the first null clause.
    [InlineData("5551212", "555 1212")]
    [InlineData("6135551212", "613 555 1212")]
    [InlineData("", "No data")]
    public void Alternatives_Format(string canonical, string expected)
        => Format(Telephone, canonical).Should().Be(expected);

    [Fact]
    public void Alternatives_ValueThatFitsNone_IsNoMatch()
        => XfaPicture.Parse(Telephone)!.TryFormat("Hello", Root, null, out _).Should().BeFalse("Example 26.12: passed through unchanged by the caller");

    [Theory]
    // Example 26.35 (p1185) and the IMM form's null{}|num{$zzz,zzz,zzz,zz9.zz}.
    [InlineData("zero{9} | num{$z,zz9.99}", "0", "0")]
    [InlineData("zero{9} | num{$z,zz9.99}", "12", "$12.00")]
    [InlineData("null{}|num{$zzz,zzz,zzz,zz9.zz}", "", "")]
    [InlineData("null{}|num{$zzz,zzz,zzz,zz9.zz}", "1234.5", "$1,234.5")]
    public void NullAndZero_Format(string picture, string canonical, string expected)
        => Format(picture, canonical).Should().Be(expected);

    // ------------------------------------------------------------------------------- date (p1167-1172)

    [Theory]
    // Example 26.19 (p1172).
    [InlineData("date{MMMM DD, YYYY}", "2002-10-25", "October 25, 2002")]
    [InlineData("date{e 'days after Sunday'}", "20040722", "4 days after Sunday")]
    [InlineData("date{YYYY-'W'WW-e}", "20040722", "2004-W30-4")]
    [InlineData("date{E 'days after Saturday'}", "20040722", "5 days after Saturday")]
    [InlineData("date{EEEE, 'the' D 'of' MMMM, YYYY}", "2000-01-01", "Saturday, the 1 of January, 2000")]
    // Example 26.7 (p1157), a compound clause.
    [InlineData("date{DD/MM/YY} '('date{MMM DD, YYYY}')'", "1999-07-16", "16/07/99 (Jul 16, 1999)")]
    // The corpus: Ohio, HSBC.
    [InlineData("date{MM/DD/YYYY}", "2026-10-20", "10/20/2026")]
    [InlineData("date{DD/MM/YYYY}", "20261020", "20/10/2026")]
    // A date-time value formats its date part (p1157).
    [InlineData("date{DD.MM.YYYY}", "2026-10-20T10:30:00", "20.10.2026")]
    public void Date_Format(string picture, string canonical, string expected)
        => Format(picture, canonical).Should().Be(expected);

    [Theory]
    // Example 26.20 (p1172).
    [InlineData("date{MM/D/YY}", "12/2/99", "1999-12-02")]
    [InlineData("date{MMM D, YYYY}", "Jan 10, 1999", "1999-01-10")]
    // p1171 century split: 00-29 are 2000-2029.
    [InlineData("date{MM/DD/YY}", "01/02/29", "2029-01-02")]
    [InlineData("date{DD/MM/YYYY}", "20/10/2026", "2026-10-20")]
    [InlineData("date{DD/MM/YYYY}", "31/02/2026", null)]
    [InlineData("date{YYYY-MM-DD}|date{YYYYMMDD}|date{YYYY/MM/DD}", "2026/10/20", "2026-10-20")]
    public void Date_Parse(string picture, string input, string? canonical)
        => ParseInput(picture, input).Should().Be(canonical);

    [Fact]
    public void Date_ExplicitLocale_UsesThatLocalesNames()
    {
        // Example 26.10 (p1158), with month names from a localeSet; p163-164 Example 4.41.
        Format("date(fr){DD MMMM, YYYY}", "2002-10-25", French).Should().Be("25 octobre, 2002");
        ParseInput("date{D-MMMM-YYYY}", "12-janvier-2004", French, "fr_FR").Should().Be("2004-01-12");
    }

    // ------------------------------------------------------------------------------- time (p1173-1176)

    [Theory]
    // Example 26.22 (p1174); the rows with Z need a zone the value does not carry.
    [InlineData("time{h:MM A}", "11:11:11", "11:11 AM")]
    [InlineData("time{h:MM A}", "14:30:59", "2:30 PM")]
    [InlineData("time{HH:MM:SS.FFF zz}", "14:30:59.5+01:00", "14:30:59.500 +01:00")]
    public void Time_Format(string picture, string canonical, string expected)
        => Format(picture, canonical).Should().Be(expected);

    [Theory]
    // Example 26.23 (p1176), written as HH:MM:SS.
    [InlineData("time{H.MM 'Uhr'}", "12.59 Uhr", "12:59:00")]
    [InlineData("time{HH:MM}", "18:00", "18:00:00")]
    [InlineData("time{h:MM A}", "2:30 PM", "14:30:00")]
    public void Time_Parse(string picture, string input, string canonical)
        => ParseInput(picture, input).Should().Be(canonical);

    [Fact]
    public void Time_ZoneNameWithoutAZoneInTheValue_IsNoMatch()
        => XfaPicture.Parse("time{h:MM A Z}")!.TryFormat("11:11:11", Root, null, out _).Should().BeFalse();

    // -------------------------------------------------------------- predefined clauses and locales (p1155)

    [Theory]
    // Example 26.5 (p1155-1156), en_US.
    [InlineData("date.short{}", "2006-07-01", "7/1/06")]
    [InlineData("date.medium{}", "2006-07-01", "Jul 1, 2006")]
    [InlineData("date.default{}", "2006-07-01", "Jul 1, 2006")]
    [InlineData("date.long{}", "2006-07-01", "July 1, 2006")]
    [InlineData("date.full{}", "2006-07-01", "Saturday, July 1, 2006")]
    [InlineData("time.short{}", "17:23:52", "5:23 PM")]
    [InlineData("time.medium{}", "17:23:52", "5:23:52 PM")]
    [InlineData("num.integer{}", "1234", "1,234")]
    [InlineData("num.decimal{}", "1234.56", "1,234.56")]
    [InlineData("num.currency{}", "1234.56", "$1,234.56")]
    [InlineData("num.percent{}", "12.34", "1,234%")]
    // The root currency pattern's second alternative takes negatives; Ohio's 0.00000000 totals.
    [InlineData("num.currency{}", "-1234.5", "($1,234.50)")]
    [InlineData("num.currency{}", "0.00000000", "$0.00")]
    public void Predefined_RootLocale(string picture, string canonical, string expected)
        => Format(picture, canonical).Should().Be(expected);

    [Theory]
    // Example 26.6 (p1155-1156), fr_FR as the HSBC form defines it (its med pattern is D MMM YY, and its
    // grouping is a space: the form's localeSet overrides the database, p153-154).
    [InlineData("date.short{}", "2006-07-01", "01/07/06")]
    [InlineData("date.long{}", "2006-07-01", "1 juillet 2006")]
    [InlineData("num.decimal{}", "1234.56", "1 234,56")]
    [InlineData("num.currency{}", "1234.56", "1 234,56 €")]
    [InlineData("num{99999}", "30056", "30056")]
    public void Predefined_FormLocale(string picture, string canonical, string expected)
        => Format(picture, canonical, French, "fr_FR").Should().Be(expected);

    [Fact]
    public void Locales_InheritFromTheLanguageAndTheRoot_AndAnUnknownOneResolvesToNothing()
    {
        // p158: fr_CA is not defined, so it inherits fr; en_GB inherits the root.
        French.Resolve("fr_CA")!.MonthNames[0].Should().Be("janvier");
        French.Resolve("en_GB")!.CurrencySymbol.Should().Be("$");
        French.Resolve("de_DE").Should().BeNull("excise has no locale database beyond the form's and the root");
        French.Resolve("ambient")!.Name.Should().Be("en_US");
        XfaPicture.Parse("num.currency{}")!.TryFormat("1", French, "de_DE", out _).Should().BeFalse();
    }

    // ------------------------------------------------------------------------------------ unsupported

    [Theory]
    [InlineData("num{99.999E}")]             // exponent
    [InlineData("date{gY/M/D}")]             // Asian era
    [InlineData("date{'Week' w}")]           // week of the month (its example contradicts its definition)
    [InlineData("999-9999")]                 // a bare picture with no category implied
    [InlineData("datetime{YYYY}")]           // datetime is predefined only
    [InlineData("money{99}")]
    [InlineData("num{99}date{YYYY}")]        // compounds of different categories
    public void OutsideTheEngine_IsUnsupported_WithAReason(string picture)
        => XfaPicture.Parse(picture)!.Unsupported.Should().NotBeNullOrEmpty();

    [Fact]
    public void BarePicture_TakesTheImpliedCategory()
    {
        XfaPicture.Parse("z,zz9.99", XfaPictureCategory.Num)!.TryFormat("1234", Root, null, out var text).Should().BeTrue();
        text.Should().Be("1,234.00");
    }
}
