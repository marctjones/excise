using System.Net;
using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using AwesomeAssertions.Execution;
using Excise.Attachments;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.Xfa;

namespace Excise.Core.Tests.Security;

/// <summary>
/// The engine reads <see cref="UnsafeFeatureFixtures"/> without doing what they ask. The app's half is
/// <c>UI/UnsafeFeatureTests</c> in Excise.App.Tests; <c>Repository/OutsideReachTests</c> lists the
/// code that can reach outside a document at all.
/// </summary>
public class UnsafeFeatureTests
{
    public static TheoryData<string> ActionNames => new(UnsafeFeatureFixtures.Actions.Select(a => a.Name));

    public static TheoryData<string> FileNames => new(UnsafeFeatureFixtures.All().Select(f => f.Name));

    [Theory]
    [MemberData(nameof(ActionNames))]
    public void AClickedAction_IsRefusedAskedAboutOrIgnored(string name)
    {
        var action = UnsafeFeatureFixtures.Actions.Single(a => a.Name == name);
        using var document = PdfDocument.Open(UnsafeFeatureFixtures.Clicks(action));

        var links = document.GetPage(1).GetLinks();
        var chained = links[^1];

        using var scope = new AssertionScope();
        links.Should().HaveCount(action.Click == ClickResult.Nothing ? 1 : 2);
        if (action.Click == ClickResult.Refused)
        {
            links[0].Kind.Should().Be(PdfLinkKind.Dangerous);
            links[0].DangerousActionType.Should().Be(action.RefusedAs);
        }
        else if (action.Click == ClickResult.AsksFirst)
        {
            links[0].Kind.Should().Be(PdfLinkKind.ExternalUri);
        }
        chained.Kind.Should().Be(PdfLinkKind.InternalDestination, "only the jump is followed, never what is chained after it");
        chained.DestinationPage.Should().Be(2);
        PdfOutlineParser.Parse(document).Should().ContainSingle().Which.PageNumber.Should().BeNull(
            "a bookmark can only go to a page of this document");
    }

    /// <summary>
    /// Open, read, lay out, save and reopen each file, with its web addresses pointing at a listener on
    /// this computer. A connection to it is a failure.
    /// </summary>
    [Theory]
    [MemberData(nameof(FileNames))]
    public void ReadingAndSaving_ContactsNothingAndChangesNoField(string name)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var web = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var bytes = UnsafeFeatureFixtures.All(web).Single(f => f.Name == name).Bytes;

        using var document = PdfDocument.Open(bytes);
        document.LoadWarnings.Should().BeEmpty("the files in the suite are valid PDFs");
        ReadEverything(document);

        using var reopened = PdfDocument.Open(document.SaveToBytes());
        ReadEverything(reopened);

        listener.Pending().Should().BeFalse("nothing in a PDF makes Excise contact an address");
    }

    private static void ReadEverything(PdfDocument document)
    {
        var xfa = document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        xfa.Status.Should().NotBe(XfaLayoutStatus.Failed, xfa.FailureReason);

        _ = document.OpenAction;
        _ = document.AdditionalActions;
        _ = document.DocumentJavaScriptActions;
        PdfOutlineParser.Parse(document);
        for (var number = 1; number <= document.PageCount; number++)
        {
            var page = document.GetPage(number);
            page.GetLinks();
            page.GetAnnotations();
            if (number == 1)
                page.Text.Should().Contain(UnsafeFeatureFixtures.PageText);
        }

        if (document.GetAcroForm()?.FindField(UnsafeFeatureFixtures.FieldName) is { } field)
            field.Value.Should().Be(UnsafeFeatureFixtures.FieldValue, "no script, reset or import ran");
    }

    public static TheoryData<string> ShareAddresses => new(UnsafeFeatureFixtures.ShareAddresses);

    [Theory]
    [MemberData(nameof(ShareAddresses))]
    public void ALinkToANetworkShare_IsRefused(string address)
    {
        using var document = PdfDocument.Open(UnsafeFeatureFixtures.NamesAShare(address));

        document.GetPage(1).GetLinks().Should().HaveCount(5).And.OnlyContain(link => link.Kind == PdfLinkKind.Dangerous);
        document.GetEmbeddedFiles().Should().ContainSingle().Which.FileName.Should().Be(address, "the address was read as written");
        ReadEverything(document);
        using var reopened = PdfDocument.Open(document.SaveToBytes());
        ReadEverything(reopened);
    }

    [Theory]
    [MemberData(nameof(ShareAddresses))]
    public void AnXfaPictureOnANetworkShare_IsLeftOutAndReported(string address)
    {
        var pdf = UnsafeFeatureFixtures.XfaLinkedImage(address);

        LayOut(pdf).Omissions.Should().Contain(note => note.Contains("linked images outside the document"));
        using var document = PdfDocument.Open(pdf);
        ReadEverything(document);
    }

    [Theory]
    [MemberData(nameof(ShareAddresses))]
    public void AnXfaFormThatNamesANetworkShare_ContactsNothing(string address)
    {
        foreach (var pdf in new[]
        {
            UnsafeFeatureFixtures.XfaSubmit(address),
            UnsafeFeatureFixtures.XfaWebService(address),
            UnsafeFeatureFixtures.XfaFormulaContactsTheWeb(address),
        })
        {
            using var document = PdfDocument.Open(pdf);
            ReadEverything(document);
        }
        LayOut(UnsafeFeatureFixtures.XfaWebService(address)).Omissions
            .Should().Contain(note => note.Contains("no web service is contacted"));
        LayOut(UnsafeFeatureFixtures.XfaFormulaContactsTheWeb(address)).FieldsWrittenByScripts.Should().BeEmpty();
    }

    /// <summary>
    /// The picture is a real file here, so reading it would show. An address on a share goes the same way,
    /// where a failed attempt to open it would leave no trace.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnXfaPictureInAnotherFile_IsNotRead(bool asAddress)
    {
        var folder = Directory.CreateTempSubdirectory("excise-outside-");
        try
        {
            var path = Path.Combine(folder.FullName, "image.png");
            File.WriteAllBytes(path, [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0]);
            var where = asAddress ? new Uri(folder.FullName).AbsoluteUri : folder.FullName.Replace('\\', '/');
            var decoder = new RecordingDecoder();
            using var document = PdfDocument.Open(UnsafeFeatureFixtures.XfaLinkedImage(where));

            var result = document.ApplyXfaLayout(new XfaLayoutOptions { ImageDecoder = decoder }, TestContext.Current.CancellationToken);

            result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
            result.Omissions.Should().Contain(note => note.Contains("linked images outside the document"));
            decoder.Asked.Should().BeFalse("the file was not read");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private sealed class RecordingDecoder : IXfaImageDecoder
    {
        public bool Asked { get; private set; }

        public (int Width, int Height)? ReadSize(byte[] bytes)
        {
            Asked = true;
            return null;
        }

        public XfaDecodedImage? Decode(byte[] bytes)
        {
            Asked = true;
            return null;
        }
    }

    [Fact]
    public void ContentInAnotherFile_IsNotRead()
    {
        const string outside = "Text from another file";
        var path = Path.Combine(Path.GetTempPath(), $"excise-outside-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, $"BT /F1 12 Tf 72 300 Td ({outside}) Tj ET", Encoding.Latin1);
        try
        {
            var specification = UnsafeFeatureFixtures.LocalFile(path.Replace('\\', '/'));
            using var document = PdfDocument.Open(UnsafeFeatureFixtures.ContentInOtherFile(specification));

            var text = document.GetPage(1).Text;

            text.Should().Contain(UnsafeFeatureFixtures.PageText);
            text.Should().NotContain(outside);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void XfaLinkedImage_IsLeftOutAndReported() =>
        LayOut(UnsafeFeatureFixtures.XfaLinkedImage()).Omissions
            .Should().Contain(note => note.Contains("linked images outside the document"));

    [Fact]
    public void XfaWebService_IsNotCalledAndReported() =>
        LayOut(UnsafeFeatureFixtures.XfaWebService()).Omissions
            .Should().Contain(note => note.Contains("no web service is contacted"));

    [Fact]
    public void XfaFormulasThatNameAnAddress_Fail()
    {
        var result = LayOut(UnsafeFeatureFixtures.XfaFormulaContactsTheWeb());

        foreach (var field in new[] { "Fetched", "Posted", "Stored" })
            result.ScriptFailures.Should().Contain(failure => failure.Contains($"'{field}'"));
        result.FieldsWrittenByScripts.Should().BeEmpty();
    }

    [Fact]
    public void XfaJavaScript_CannotOpenAWebAddress_AndIsReported()
    {
        // #2878: the script may change its own field. It stops where it asks for something outside the form.
        var result = LayOut(UnsafeFeatureFixtures.XfaJavaScript());

        result.ScriptsNotRun.Should().ContainKey("initialize");
        result.ScriptsRun.Should().BeEmpty();
    }

    private static XfaLayoutResult LayOut(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var result = document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return result;
    }
}
