using AwesomeAssertions;
using Excise.App.Services;
using Excise.Objects.Encryption;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #2086: the one reading of /P behind the status-bar lock, Remove Restrictions' enablement and its
/// confirmation, and the Security dialog's boxes. The masks are qpdf-confirmed corpus values
/// (poppler <c>Gday garçon - owner.pdf</c> -3392, <c>- open.pdf</c> -1028, pdfium <c>bug_644.pdf</c> 4092).
/// </summary>
public sealed class DocumentRestrictionsTests
{
    [Fact]
    public void EverythingButAccessibility_Denied_ListsEachRestriction()
    {
        DocumentRestrictions.Denied(new PdfPermissions(-3392)).Should().Equal(
            "printing", "copying text and images", "changing the content", "adding comments",
            "filling in forms", "rearranging pages");
    }

    [Fact]
    public void AssemblyOnly_Denied_ListsOnlyRearranging()
    {
        DocumentRestrictions.Denied(new PdfPermissions(-1028)).Should().Equal("rearranging pages");
    }

    [Theory]
    [InlineData(-4L)]
    [InlineData(4092L)]                 // unsigned spelling of the all-allowed bits
    [InlineData(-4L & ~512L)]           // bit 10 only: deprecated, readers ignore it
    public void AllAllowedMasks_RestrictNothing(long permissions)
    {
        DocumentRestrictions.Restricts(new PdfPermissions(permissions)).Should().BeFalse();
    }

    [Fact]
    public void PrintAllowedButNotHighQuality_ListsHighQualityPrinting()
    {
        DocumentRestrictions.Denied(new PdfPermissions(-4 & ~2048L)).Should().Equal("high-quality printing");
    }

    [Fact]
    public void FillFormsIsAllowedByEitherBit()
    {
        DocumentRestrictions.Denied(new PdfPermissions(-4 & ~32L)).Should().Equal("adding comments");
        DocumentRestrictions.Denied(new PdfPermissions(-4 & ~(32L | 256L))).Should().Equal("adding comments", "filling in forms");
    }

    [Fact]
    public void Describe_JoinsThePhrases()
    {
        DocumentRestrictions.Describe(new[] { "printing" }).Should().Be("Printing");
        DocumentRestrictions.Describe(new[] { "printing", "copying text and images", "adding comments" })
            .Should().Be("Printing, copying text and images and adding comments");
    }

    [Theory]
    [InlineData(-3392L)]
    [InlineData(-1028L)]
    [InlineData(-24L)]
    [InlineData(-4L)]
    public void Choices_RoundTripSpecConformingMasks(long permissions)
    {
        PermissionChoices.From(new PdfPermissions(permissions)).ToRawValue()
            .Should().Be(new PdfPermissions(permissions).RawValue);
    }

    [Fact]
    public void Choices_BuildFromMinusFour_SoReservedBitsAndBitTenStaySet()
    {
        var raw = (PermissionChoices.AllAllowed with { Print = false }).ToRawValue();

        raw.Should().Be(-8);
        new PdfPermissions(raw).Allows(DocumentAction.ExtractForAccessibility).Should().BeTrue();
    }
}
