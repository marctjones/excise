using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Signatures;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>The notice over a signed file and the Certificate Signatures window (#2558).</summary>
[Collection("AvaloniaTests")]
public sealed class SignatureNoticeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("excise-signature-notice-").FullName;
    private readonly ShownWindowTracker _windows = new();
    private readonly Presenter _dialogs = new();

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string Unsigned()
    {
        var path = Path.Combine(_dir, "contract.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "A contract");
        return path;
    }

    private string SignedBy(params string[] names)
    {
        var path = Unsigned();
        for (var i = 0; i < names.Length; i++)
        {
            using var certificate = TestSigningCertificates.CreateSelfSigned(names[i]);
            var next = Path.Combine(_dir, $"signed-{i}.pdf");
            new SignatureApplicationService(null).SignFile(path, next, certificate,
                new SignatureApplicationOptions { FieldName = $"Signature{i + 1}", Reason = "I agree" });
            path = next;
        }
        return path;
    }

    private async Task<MainWindowViewModel> OpenAsync(string path)
    {
        var vm = MainWindowViewModelTestFactory.Create(dialogPresenter: _dialogs, thumbnailPrewarmEnabled: false);
        await vm.LoadDocumentAsync(path);
        return vm;
    }

    [FixedAvaloniaFact]
    public async Task ASignedFile_ShowsWhatTheCheckFound_AndClosingClearsIt()
    {
        var vm = await OpenAsync(SignedBy("Ann Lee"));

        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeTrue("the notice is there while the check runs");
        await vm.SignatureNotice.Check;

        vm.SignatureNotice.SignatureNoticeSeverity.Should().Be(NoticeSeverity.Warning, "nobody vouches for a self-signed certificate");
        vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signed, signer not confirmed");
        vm.SignatureNotice.SignatureNoticeMessage.Should().Contain("Ann Lee");
        vm.SignatureNotice.SignatureNoticeActionLabel.Should().Be("Details\u2026");

        await vm.LoadDocumentAsync(Unsigned());
        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task AChangedFile_SaysTheSignatureDoesNotMatch()
    {
        var path = SignedBy("Ann Lee");
        var bytes = File.ReadAllBytes(path);
        bytes[10] ^= 1; // in the comment after the header, so the file still opens
        File.WriteAllBytes(path, bytes);

        var vm = await OpenAsync(path);
        await vm.SignatureNotice.Check;

        vm.SignatureNotice.SignatureNoticeSeverity.Should().Be(NoticeSeverity.Error);
        vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signature does not match");
    }

    [FixedAvaloniaFact]
    public async Task ClosingTheFileDuringTheCheck_LeavesNoNotice()
    {
        var vm = await OpenAsync(SignedBy("Ann Lee"));
        var check = vm.SignatureNotice.Check;

        await vm.CloseDocumentCommand.Execute();
        await check;

        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeFalse();
        vm.SignatureNotice.SignatureNoticeActionLabel.Should().BeNull("the closed file's result must not come back");
    }

    [FixedAvaloniaFact]
    public async Task TheWindow_ListsEachSigner_AndOpensTheVersionTheFirstOneSigned()
    {
        var twice = SignedBy("Ann Lee", "Bo Chen");
        var vm = await OpenAsync(twice);
        await vm.SignatureNotice.Check;
        _dialogs.Answer = dialog =>
        {
            var details = (CertificateSignaturesDialogViewModel)dialog;
            _windows.Show(new CertificateSignaturesDialog { DataContext = details });
            details.Items.Select(i => i.Signer).Should().Equal("Ann Lee", "Bo Chen");
            details.Items.Select(i => i.CanOpenVersion).Should().Equal(true, false);
            details.Items[0].Reason.Should().Be("Reason: I agree");
            details.Items[0].Date.Should().NotBeNull();
            details.Items[0].TechnicalDetails.Should().Contain("CMS signature check: passed");
            details.Items[0].OpenVersionCommand.Execute().Subscribe();
        };

        await vm.SignatureNotice.ShowDetailsAsync();

        var first = Path.Combine(_dir, "signed-0.pdf");
        File.ReadAllBytes(vm.DocumentPath).Should().Equal(File.ReadAllBytes(first), "the second signature was only added");
        vm.FileState.SaveRoute.Should().Be(SaveRoute.SaveAsCopy, "the copy goes when the app does");
        vm.RecentFiles.Files.Should().NotContain(vm.DocumentPath);
        await vm.SignatureNotice.Check;
        vm.SignatureNotice.SignatureNoticeMessage.Should().Contain("Ann Lee");
    }

    [FixedAvaloniaFact]
    public async Task SavingACopy_ChecksTheNewFile()
    {
        var vm = await OpenAsync(SignedBy("Ann Lee"));
        await vm.SignatureNotice.Check;

        await vm.SaveFileAsAsync(Path.Combine(_dir, "copy.pdf"));

        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeTrue();
        await vm.SignatureNotice.Check;
        vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signed, signer not confirmed", "an unedited signed file is copied as it is");
    }

    [FixedAvaloniaFact]
    public async Task AnUnsignedFile_ShowsNoNotice_AndTheCommandSaysSo()
    {
        var vm = await OpenAsync(Unsigned());
        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeFalse();

        await vm.SignatureNotice.VerifySignaturesCommand.Execute();

        _dialogs.Shown.OfType<CertificateSignaturesDialogViewModel>().Should().ContainSingle()
            .Which.Title.Should().Be("No certificate signatures");
        vm.SignatureNotice.IsSignatureNoticeOpen.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task TheCommand_WithNoDocument_ShowsNothing()
    {
        var vm = MainWindowViewModelTestFactory.Create(dialogPresenter: _dialogs);

        await vm.SignatureNotice.VerifySignaturesCommand.Execute();

        _dialogs.Shown.Should().BeEmpty("the menu item is disabled and says why (#2459)");
    }

    private sealed class Presenter : IDialogPresenter
    {
        public List<object> Shown { get; } = [];

        public Action<object>? Answer { get; set; }

        public bool HasOwner => true;

        public Task ShowDialogAsync(object dialogViewModel)
        {
            Shown.Add(dialogViewModel);
            Answer?.Invoke(dialogViewModel);
            return Task.CompletedTask;
        }

        public void ShowAbout() { }

        public void ShowKeyboardShortcuts(KeyboardShortcutSheet sheet) { }

        public void ShowUserGuide(Excise.App.Models.UserGuide guide) { }
        public bool TryCloseInvoiceData() => false;
        public void ShowInvoiceData(Excise.App.Models.InvoiceReport report) { }
    }
}
