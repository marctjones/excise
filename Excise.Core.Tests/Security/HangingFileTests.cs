using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Tests.Parsing;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;
using Excise.TestSupport;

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
        document.GetObject(12).Should().Be(Excise.Objects.Primitives.PdfNull.Instance);
        document.GetPage(1).GetLinks().Should().ContainSingle().Which.Uri.Should().Be("https://example.com/");
        document.DescribeUnreadableObjects().Should().StartWith("One part of this file is damaged");
        document.SaveToBytes().Should().NotBeEmpty();
    });

    [Fact]
    public void AFunctionThatSharesItsParts_IsRefusedWithoutWalkingEveryPath()
    {
        PdfObject function = new PdfDictionary { ["FunctionType"] = new PdfInteger(2), ["N"] = new PdfInteger(1) };
        for (var level = 0; level < 8; level++)
        {
            function = new PdfDictionary
            {
                ["FunctionType"] = new PdfInteger(3),
                ["Functions"] = new PdfArray(Enumerable.Repeat(function, 50).ToArray()),
            };
        }

        PdfFunctionEvaluator.IsUsable(function, resolve: null).Should().BeFalse();
    }

    [Fact]
    public void DecodedStreams_OverTheTotal_DropTheOldestButNotWhatIsKeptOrEdited()
    {
        var budget = new DecodedStreamBudget(maxBytes: 250);
        PdfStream[] streams = [.. Enumerable.Range(0, 5).Select(_ => Decoded(100))];
        budget.Keep(streams[0]);
        streams[1]["Edited"] = new PdfInteger(1);

        foreach (var stream in streams)
            budget.Add(stream, 100);

        streams.Select(s => s.IsDecoded).Should().Equal(true, true, false, true, true);
        streams[2].DecodedData.Should().HaveCount(100, "it decodes again when it is read");
    }

    /// <summary>#2908: a page decodes a stream only as far as it has room, and never just to let it go.</summary>
    [Fact]
    public void AStreamOverWhatThePageHasLeft_StaysUndecoded_AndStillReadsForOthers()
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page(contents: "[5 0 R 6 0 R]"));
        pdf.SetStream(5, "/Filter /FlateDecode", BasicStreamFilters.EncodeFlate(new byte[100_000]));
        // Encoded twice: the bytes in between are more than the 1,000 that come out.
        pdf.SetStream(6, "/Filter [/FlateDecode /ASCIIHexDecode]", BasicStreamFilters.EncodeFlate(Encoding.ASCII.GetBytes(new string('4', 2000))));
        using var document = PdfDocument.Open(pdf.Build());
        PdfStream Stream(int number) => (PdfStream)document.ResolveUndecoded(new PdfReference(number, 0));

        document.GetPage(1).ReleaseDecodedContentStreams().Should().Be(0);
        Stream(5).IsDecoded.Should().BeFalse("releasing a page's content must not read it first");

        Stream(5).DecodesToMoreThan(99_999).Should().BeTrue();
        Stream(5).IsDecoded.Should().BeFalse();
        Stream(5).DecodeFailureReason.Should().BeNull("nothing is wrong with the stream");
        Stream(5).DecodesToMoreThan(100_000).Should().BeFalse();
        Stream(6).DecodesToMoreThan(1000).Should().BeFalse();
        Stream(6).DecodesToMoreThan(999).Should().BeTrue();

        document.GetPage(1).GetContentStreamBytes().Should().HaveCount(100_000 + 1 + 1000 + 1);
    }

    private static PdfStream Decoded(int length)
    {
        var stream = new PdfStream(new PdfDictionary { ["Filter"] = new PdfName("FlateDecode") }, new byte[10]);
        stream.SetDecodedData(new byte[length]);
        stream.MarkReleasable(s => s.SetDecodedData(new byte[length]));
        stream.MarkPristine();
        return stream;
    }

    private static Task WithinBudget(string what, Action body) => AdversarialInputContract.WithinBudget(what, Budget, body);
}
