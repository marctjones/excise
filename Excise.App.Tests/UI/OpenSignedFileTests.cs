using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia.Platform.Storage;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Writing;
using Excise.Objects.Primitives;
using Excise.Signatures;
using Excise.TestSupport;
using Moq;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Opening a signed <c>.p7m</c> file: the PDF inside shows, the notice says who signed, the file is never
/// written to, and what holds no PDF can be saved.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class OpenSignedFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("excise-opensigned-").FullName;
    private readonly X509Certificate2 _ann = TestSigningCertificates.CreateSelfSigned("Ann Lee");
    private readonly X509Certificate2 _bob = TestSigningCertificates.CreateSelfSigned("Bob Day");
    private readonly Dialogs _dialogs = new();
    private readonly RecordingFilePicker _picker = new();
    private readonly Mock<IDialogPresenter> _windows = new();
    private readonly ToastService _toasts = new();
    private readonly List<string> _said = [];

    public OpenSignedFileTests() => _toasts.ToastRequested += (_, toast) => _said.Add($"{toast.Message} {toast.Details}");

    public void Dispose()
    {
        _ann.Dispose();
        _bob.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private sealed class Dialogs : IUserDialogService
    {
        public List<(string Title, string Message)> Shown { get; } = [];

        public bool Confirms { get; set; }

        public Task ShowMessageAsync(string title, string message)
        {
            Shown.Add((title, message));
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Shown.Add((title, message));
            return Task.FromResult(Confirms);
        }
    }

    private MainWindowViewModel NewWindow(params X509Certificate2[] trusted) => MainWindowViewModelTestFactory.Create(
        dialogService: _dialogs, filePicker: _picker, toastService: _toasts, dialogPresenter: _windows.Object,
        signatureService: new SignatureVerificationService(null, new SignatureTrustEvaluator(trusted)));

    private string Pdf()
    {
        var path = Path.Combine(_dir, "source.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "The contract");
        return path;
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ThePdfInsideShows_AndTheNoticeSaysWhoSigned()
    {
        var signed = Write("contract.pdf.p7m", SignedEnvelopeBuilder.Sign(File.ReadAllBytes(Pdf()), _ann));
        var vm = NewWindow(_ann);

        await vm.LoadDocumentAsync(signed);
        await vm.SignatureNotice.Check;

        _dialogs.Shown.Should().BeEmpty();
        vm.DocumentName.Should().Be("contract.pdf.p7m");
        vm.PdfCoreDocument!.GetPage(1).Text.Should().Contain("The contract");
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        vm.SaveButtonText.Should().Be("Save as PDF");
        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeTrue();
        vm.SignatureNotice.SignatureNoticeSeverity.Should().Be(NoticeSeverity.Success);
        vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signed by Ann Lee");
        vm.SignatureNotice.SignatureNoticeMessage.Should().Be("Not changed since signing.");
        var copy = vm.CurrentFilePath;
        Path.GetFileName(copy).Should().Be("contract.pdf");
        await vm.CloseDocumentCommand.Execute();
        File.Exists(copy).Should().BeFalse();
        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ASignerNobodyKnows_IsNotNamedAsAFact()
    {
        var vm = NewWindow();
        await vm.LoadDocumentAsync(Write("contract.p7m", SignedEnvelopeBuilder.Sign(File.ReadAllBytes(Pdf()), _ann)));
        await vm.SignatureNotice.Check;
        vm.SignatureNotice.SignatureNoticeSeverity.Should().Be(NoticeSeverity.Warning);
        vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signed, signer not confirmed");
        vm.SignatureNotice.SignatureNoticeMessage.Should().Contain("does not recognise who issued Ann Lee's certificate");
        vm.SuggestionPath.Should().Be(Path.Combine(_dir, "contract.pdf"));
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AChangedFile_StillOpens_AndTheNoticeIsRed()
    {
        var bytes = SignedEnvelopeBuilder.Sign(File.ReadAllBytes(Pdf()), _ann);
        bytes[bytes.AsSpan().IndexOf("%PDF-1."u8) + 7] ^= 1;
        var vm = NewWindow(_ann);
        await vm.LoadDocumentAsync(Write("contract.pdf.p7m", bytes));
        await vm.SignatureNotice.Check;
        vm.IsDocumentLoaded.Should().BeTrue();
        vm.SignatureNotice.SignatureNoticeSeverity.Should().Be(NoticeSeverity.Error);
        vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signature does not match");
    }

    /// <summary>The PDF is signed itself, something is added to it, and then Bob puts an envelope around it all.</summary>
    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignaturesInThePdfAndAroundIt_AreReportedTogether(bool addedTo)
    {
        var inner = Path.Combine(_dir, "inner.pdf");
        new SignatureApplicationService().SignFile(Pdf(), inner, _ann);
        if (addedTo)
        {
            using var update = PdfIncrementalUpdate.Open(File.OpenRead(inner));
            update.Document.Catalog["OpenAction"] = new PdfArray();
            update.Include(update.Document.Catalog);
            using var file = File.Create(Path.Combine(_dir, "added.pdf"));
            update.WriteTo(file);
            inner = Path.Combine(_dir, "added.pdf");
        }
        CertificateSignaturesDialogViewModel? details = null;
        _windows.Setup(w => w.ShowDialogAsync(It.IsAny<object>()))
            .Callback((object dialog) => details = (CertificateSignaturesDialogViewModel)dialog).Returns(Task.CompletedTask);
        var vm = NewWindow(_ann, _bob);

        await vm.LoadDocumentAsync(Write("contract.pdf.p7m", SignedEnvelopeBuilder.Sign(File.ReadAllBytes(inner), _bob)));
        await vm.SignatureNotice.Check;
        await vm.SignatureNotice.ShowDetailsAsync();

        details!.Items.Select(i => i.Signer).Should().Equal("Ann Lee", "Bob Day");
        details.Items[1].CanShow.Should().BeFalse("the signature is on no page");
        details.Items[1].TechnicalDetails.Should().Contain("around the file").And.NotContain("ByteRange");
        if (addedTo)
        {
            vm.SignatureNotice.SignatureNoticeSeverity.Should().Be(NoticeSeverity.Warning);
            vm.SignatureNotice.SignatureNoticeMessage.Should().Contain("added to before Bob Day signed");
        }
        else
        {
            vm.SignatureNotice.SignatureNoticeSeverity.Should().Be(NoticeSeverity.Success);
            vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signed by 2 people");
        }
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Save_MakesAPdfWithoutTheSignature_SaysSo_AndLeavesTheSignedFileAlone()
    {
        var bytes = SignedEnvelopeBuilder.Sign(File.ReadAllBytes(Pdf()), _ann);
        var signed = Write("contract.pdf.p7m", bytes);
        var vm = NewWindow(_ann);
        await vm.LoadDocumentAsync(signed);
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("Seen");
        var output = Path.Combine(_dir, "contract.pdf");
        _picker.WillSave(output);

        await vm.SaveFileCommand.Execute();
        await vm.SignatureNotice.Check;

        _picker.SaveRequests.Should().ContainSingle().Which.SuggestedFileName.Should().Be("contract.pdf");
        File.ReadAllBytes(signed).Should().Equal(bytes);
        using (var saved = PdfDocument.Open(output))
            saved.GetPage(1).Text.Should().Contain("The contract");
        _said.Should().ContainSingle(s => s.Contains("without the signature") && s.Contains("contract.pdf.p7m"));
        vm.DocumentName.Should().Be("contract.pdf");
        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeFalse("the new file is not signed");
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileThatHoldsNoPdf_SaysWhatItIs_AndOffersToSaveIt(bool confirms)
    {
        var invoice = "<?xml version=\"1.0\"?><Invoice/>"u8.ToArray();
        var output = Path.Combine(_dir, "saved.xml");
        _dialogs.Confirms = confirms;
        _picker.WillSave(output);
        using var old = new OldFile(output);
        var vm = NewWindow(_ann);

        await vm.LoadDocumentAsync(Write("invoice.p7m", SignedEnvelopeBuilder.Sign(invoice, _ann)));

        vm.IsDocumentLoaded.Should().BeFalse();
        var (_, message) = _dialogs.Shown.Should().ContainSingle().Subject;
        message.Should().Contain("holds an XML file").And.Contain("Signed by Ann Lee");
        if (confirms)
        {
            _picker.SaveRequests.Should().ContainSingle().Which.SuggestedFileName.Should().Be("invoice.xml");
            File.ReadAllBytes(output).Should().Equal(invoice);
        }
        else
        {
            _picker.SaveRequests.Should().BeEmpty();
        }
        old.ShouldBeReplacedNotWrittenOver();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AnEncryptedMessage_IsExplained()
    {
        var before = Directory.GetDirectories(Path.GetTempPath(), "excise-image-*");
        await NewWindow().LoadDocumentAsync(Write("smime.p7m", SignedEnvelopeBuilder.Encrypt(File.ReadAllBytes(Pdf()), _ann)));
        var (title, message) = _dialogs.Shown.Should().ContainSingle().Subject;
        title.Should().Be("Cannot Open Signed File");
        message.Should().Contain("smime.p7m").And.Contain("encrypted message");
        Directory.GetDirectories(Path.GetTempPath(), "excise-image-*").Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData("a.docx.p7m", "PK\u0003\u0004", "a Word document", "a.docx")]
    [InlineData("a.p7m", "PK\u0003\u0004", "a ZIP archive", "a.zip")]
    [InlineData("plan.dwg.p7m", "AC1027", "a .dwg file", "plan.dwg")]
    [InlineData("a.p7m", "???", "a file of a kind Excise does not know", "a")]
    public void WhatIsInside_IsNamed(string signed, string content, string kind, string name) =>
        SignedFileContent.Describe(signed, content.Select(c => (byte)c).ToArray()).Should().Be((kind, name));

    [Fact]
    public async Task EveryWayToOpenAFile_TakesASignedOne_ButItIsNoPageToInsert()
    {
        var signed = Write("contract.pdf.p7m", [0x30]);
        StartupDocumentResolver.Resolve([signed], null).Should().Be(signed);
        var item = new Mock<IStorageItem>();
        item.Setup(i => i.Path).Returns(new Uri(signed));
        App.ResolveActivatedPdfPaths([item.Object]).Should().Equal(signed);
        DroppedPdfResolver.ResolvePageFiles([item.Object]).Should().BeEmpty();

        var files = new DocumentFilePicker(_picker);
        await files.PickDocumentsToOpenAsync(allowMultiple: false);
        await files.PickPageFilesAsync("Insert", allowMultiple: false);
        _picker.OpenRequests[0].Filters[0].Patterns.Should().Contain("*.p7m");
        _picker.OpenRequests[1].Filters[0].Patterns.Should().NotContain("*.p7m");
    }
}
