using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Text.Segmentation;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>
/// A self-referencing optional-content graph must not overflow the stack (#2262):
/// it opens, extracts and redacts, and the cycle counts as visible, like an
/// unresolvable reference. A StackOverflow cannot be caught, so a regression
/// here kills the test host rather than failing one test.
/// </summary>
public sealed class OptionalContentCycleTests
{
    public static TheoryData<string> CyclicFixtureNames => new()
    {
        nameof(OptionalContentCycleFixtures.OcmdVeNamesItself),
        nameof(OptionalContentCycleFixtures.VeArrayNestsBackToItself),
        nameof(OptionalContentCycleFixtures.OcWrapperPointsAtItself),
        nameof(OptionalContentCycleFixtures.OcmdsPointAtEachOther),
    };

    private static byte[] Fixture(string name) => name switch
    {
        nameof(OptionalContentCycleFixtures.OcmdVeNamesItself) => OptionalContentCycleFixtures.OcmdVeNamesItself(),
        nameof(OptionalContentCycleFixtures.VeArrayNestsBackToItself) => OptionalContentCycleFixtures.VeArrayNestsBackToItself(),
        nameof(OptionalContentCycleFixtures.OcWrapperPointsAtItself) => OptionalContentCycleFixtures.OcWrapperPointsAtItself(),
        nameof(OptionalContentCycleFixtures.OcmdsPointAtEachOther) => OptionalContentCycleFixtures.OcmdsPointAtEachOther(),
        _ => throw new System.ArgumentException(name),
    };

    [Theory]
    [MemberData(nameof(CyclicFixtureNames))]
    public void CyclicOptionalContent_ExtractsAsVisible(string name)
    {
        using var doc = PdfDocument.Open(Fixture(name));
        var letters = doc.GetPage(1).Letters;

        string.Concat(letters.Select(l => l.Value)).Should().Contain(OptionalContentCycleFixtures.Secret);
        letters.Should().OnlyContain(l => !l.IsInHiddenOptionalContent);
    }

    [Theory]
    [MemberData(nameof(CyclicFixtureNames))]
    public void CyclicOptionalContent_Redacts(string name)
    {
        using var doc = PdfDocument.Open(Fixture(name));
        doc.RedactText(OptionalContentCycleFixtures.Secret, RedactionOptions.Default).VerifiedRemovals.Should().BeGreaterThan(0);

        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, OptionalContentCycleFixtures.Secret).Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "VISIBLE").Should().NotBeEmpty();
    }

    [Fact]
    public void BareNameProperty_NamingAHiddenLayer_IsHidden()
    {
        using var doc = PdfDocument.Open(OptionalContentCycleFixtures.BareNamePropertyForHiddenLayer());
        var hidden = string.Concat(doc.GetPage(1).Letters.Where(l => l.IsInHiddenOptionalContent).Select(l => l.Value));

        hidden.Should().Be(OptionalContentCycleFixtures.Secret);
    }
}
