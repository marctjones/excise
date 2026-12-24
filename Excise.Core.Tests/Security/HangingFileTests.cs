using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Tests.Parsing;

namespace Excise.Core.Tests.Security;

/// <summary>
/// #2704: loops from the denial-of-service list of the study named in <see cref="HangingFileFixtures"/>
/// that no other test covers. Excise.Cli.Tests runs every file of the list with little memory.
/// </summary>
public class HangingFileTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    [Fact]
    public Task ActionLoop_EndsAndTheLinkStillWorks() => WithinBudget("action loop", () =>
    {
        using var document = PdfDocument.Open(HangingFileFixtures.ActionLoop());

        document.OpenAction!.Type.Should().Be("GoTo");
        document.GetPage(1).GetLinks().Should().ContainSingle().Which.DestinationPage.Should().Be(1);
        document.SaveToBytes().Should().NotBeEmpty();
    });

    [Fact]
    public Task OutlineLoop_EndsAndSaves() => WithinBudget("outline loop", () =>
    {
        using var document = PdfDocument.Open(HangingFileFixtures.OutlineLoop());

        PdfOutlineParser.Parse(document).Should().NotBeEmpty();
        document.SaveToBytes().Should().NotBeEmpty();
    });

    [Fact]
    public Task ObjectStreamsThatExtendEachOther_AreReadAndSaved() => WithinBudget("/Extends loop", () =>
    {
        using var document = PdfDocument.Open(HangingFileFixtures.ObjectStreamsExtendEachOther());
        document.GetPage(1).Text.Should().Contain(HangingFileFixtures.PageText);

        using var saved = PdfDocument.Open(document.SaveToBytes());
        saved.GetPage(1).Text.Should().Contain(HangingFileFixtures.PageText);
    });

    [Fact]
    public Task ObjectStreamsInsideEachOther_AreRefused_AndThePageIsRead() => WithinBudget("object streams inside each other", () =>
    {
        using var document = PdfDocument.Open(HangingFileFixtures.ObjectStreamsInsideEachOther());

        document.GetPage(1).Text.Should().Contain(HangingFileFixtures.PageText);
        var read = () => document.GetObject(12);
        read.Should().Throw<Excise.Core.Parsing.PdfParseException>().WithMessage("*Object stream*");
    });

    private static Task WithinBudget(string what, Action body) => AdversarialInputContract.WithinBudget(what, Budget, body);
}
