using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Interchange.Invoices;
using Excise.TestSupport;
using Xunit;

namespace Excise.Interchange.Tests.Invoices;

/// <summary>#2762: the same values written another way are the same, and a changed one is pointed out.</summary>
public class InvoicePageComparisonTests
{
    private static InvoicePageComparison Compare(string xml, params string[] page) =>
        InvoicePageComparison.Compare(InvoiceReader.Read(Encoding.UTF8.GetBytes(xml), "x.xml")!, [string.Join("\n", page)]);

    private static string[] PageWith(string old, string changed) => [.. InvoiceFixtures.Page.Select(l => l.Replace(old, changed))];

    private static InvoiceComparedValue Only(InvoicePageComparison comparison) =>
        comparison.Values.Should().ContainSingle(v => v.Result != InvoiceCheck.Found).Subject;

    [Fact]
    public void APageThatSaysTheSame_HasNoDifference()
    {
        using var document = PdfDocument.Open(InvoiceFixtures.Pdf());

        var comparison = InvoicePageComparison.Compare(InvoiceReader.Find(document)!, [document.GetPage(1).Text]);

        comparison.HasDifference.Should().BeFalse();
        comparison.Values.Select(v => v.Value).Should().Equal(
            [InvoiceValue.Number, InvoiceValue.Issued, InvoiceValue.NetTotal, InvoiceValue.TaxTotal, InvoiceValue.GrandTotal, InvoiceValue.Account],
            "what is still to pay is the total, so it is looked for once");
    }

    [Fact]
    public void AnEnglishPage_HasNoDifference() =>
        Compare(InvoiceFixtures.Xml(), "Invoice RE-2026-0042", "Invoice date: March 5, 2026", "Subtotal 1,234.56", "VAT 234.57",
            "Total amount EUR 1,469.13", "IBAN: " + InvoiceFixtures.Iban).HasDifference.Should().BeFalse();

    [Fact]
    public void AnotherTotal_SaysWhatThePageShows()
    {
        var comparison = Compare(InvoiceFixtures.Xml(total: "2469.13"), InvoiceFixtures.Page);

        Only(comparison).Should().Be(new InvoiceComparedValue(InvoiceValue.GrandTotal, "2469.13", InvoiceCheck.OtherShown, "1.469,13"));
        comparison.NeedsAttention.Should().BeTrue();
    }

    [Fact]
    public void AnotherDate_SaysWhatThePageShows() =>
        Only(Compare(InvoiceFixtures.Xml(date: "20260315"), InvoiceFixtures.Page))
            .Should().Be(new InvoiceComparedValue(InvoiceValue.Issued, "20260315", InvoiceCheck.OtherShown, "05.03.2026"));

    [Fact]
    public void AnotherAccount_SaysWhatThePageShows() =>
        Only(Compare(InvoiceFixtures.Xml(iban: InvoiceFixtures.OtherIban), InvoiceFixtures.Page))
            .Should().Be(new InvoiceComparedValue(InvoiceValue.Account, InvoiceFixtures.OtherIban, InvoiceCheck.OtherShown, InvoiceFixtures.Iban));

    [Fact]
    public void AValueThePageDoesNotShow_IsNotFound_WhichIsNotAnotherValue()
    {
        var comparison = Compare(InvoiceFixtures.Xml(), PageWith("Rechnungsbetrag 1.469,13 EUR", ""));

        Only(comparison).Should().Be(new InvoiceComparedValue(InvoiceValue.GrandTotal, "1469.13", InvoiceCheck.NotFound));
        comparison.NeedsAttention.Should().BeTrue("every invoice shows its total");
        Compare(InvoiceFixtures.Xml(), PageWith("RE-2026-0042", "")).NeedsAttention.Should().BeFalse("insurers show the contract's number");
    }

    [Fact]
    public void ALongerNumber_IsAnotherNumber() =>
        Only(Compare(InvoiceFixtures.Xml(), PageWith("RE-2026-0042", "RE-2026-00421"))).Value.Should().Be(InvoiceValue.Number);

    [Fact]
    public void APictureOfAPage_CannotBeCompared()
    {
        var comparison = Compare(InvoiceFixtures.Xml(), "Page 1");

        comparison.CanCompare.Should().BeFalse();
        comparison.Values.Should().BeEmpty();
        comparison.NeedsAttention.Should().BeFalse();
    }
}
