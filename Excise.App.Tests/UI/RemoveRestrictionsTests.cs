using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Objects.Encryption;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2086: Document &gt; Remove Restrictions…, the Security dialog's permission boxes, its
/// owner-only route and the status-bar lock. Every written file is read back with qpdf, never
/// with excise: a copy excise reads as unrestricted proves nothing about what another reader sees.
/// Corpus fixtures take their passwords from <see cref="CorpusPasswords"/>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class RemoveRestrictionsTests : IDisposable
{
    /// <summary>R4 AES-128, user password on file, P = -3392 (qpdf-confirmed).</summary>
    private const string UserPasswordFixture = "test-pdfs/pdfium/encrypted.pdf";

    /// <summary>R3 RC4, empty user password, an owner password nobody has, P = -3392.</summary>
    private const string OwnerOnlyFixture = "test-pdfs/poppler/unittestcases/Gday garçon - owner.pdf";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-2086-{Guid.NewGuid():N}");

    public RemoveRestrictionsTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
    }

    // ---- fakes --------------------------------------------------------------------------------

    private sealed class Host : IDocumentSecurityHost
    {
        public string DocumentName { get; set; } = "fixture.pdf";
        public Func<SecurityDialogViewModel, Task>? OnDialog { get; set; }

        public Task ShowSecurityDialogAsync(SecurityDialogViewModel dialog) =>
            OnDialog?.Invoke(dialog) ?? Task.CompletedTask;

        public List<string> Opened { get; } = new();

        public Task OpenSavedFileAsync(string path)
        {
            Opened.Add(path);
            return Task.CompletedTask;
        }
    }

    private sealed class Picker(string? answer) : IFilePicker
    {
        public List<SaveFileRequest> SaveRequests { get; } = new();

        public Task<IReadOnlyList<string>> OpenFilesAsync(OpenFilesRequest request) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<string?> SaveFileAsync(SaveFileRequest request)
        {
            SaveRequests.Add(request);
            return Task.FromResult(answer);
        }

        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    }

    private sealed class Confirm(bool answer) : IUserDialogService
    {
        public List<(string Title, string Message)> Asked { get; } = new();

        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Asked.Add((title, message));
            return Task.FromResult(answer);
        }
    }

    private sealed record Rig(
        DocumentSecurityActions Actions, PdfDocumentService Documents, Host Host, Picker Picker, Confirm Confirm,
        List<ToastService.ToastEventArgs> Toasts);

    private static Rig Load(string path, string? password, string? saveAnswer = null, bool confirm = true)
    {
        var documents = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documents.LoadDocument(path, password);
        var toastService = new ToastService();
        var toasts = new List<ToastService.ToastEventArgs>();
        toastService.ToastRequested += (_, e) => toasts.Add(e);
        var host = new Host();
        var picker = new Picker(saveAnswer);
        var dialog = new Confirm(confirm);
        var actions = new DocumentSecurityActions(NullLogger.Instance, documents, picker, dialog, toastService,
            OutgoingCopyTestFactory.Create(documents, dialog), host);
        return new Rig(actions, documents, host, picker, dialog, toasts);
    }

    private static string CorpusFixture(string relativePath)
    {
        var root = TestRepoLayout.MainCheckoutRoot;
        var path = root == null ? null : Path.Combine(root, relativePath);
        Assert.SkipWhen(path == null || !File.Exists(path), TestRepoLayout.AbsenceReason("encrypted corpus fixture", relativePath));
        return path!;
    }

    /// <summary>A one-page PDF excise encrypts with an empty user password and <paramref name="permissions"/>.</summary>
    private string GeneratedOwnerOnly(long permissions)
    {
        var path = Path.Combine(_tempDir, $"owner-only-{permissions}.pdf");
        using var doc = Excise.Core.Document.PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank();
        using (var g = page.GetGraphics())
        {
            g.DrawString("Restricted generated text", Excise.Fonts.PdfFont.Helvetica(14),
                Excise.Drawing.PdfBrush.Black, 72, page.Height - 100);
            g.Flush();
        }
        doc.Save(path, new PdfEncryptionOptions { UserPassword = "", OwnerPassword = "owner-2086", Permissions = permissions });
        Qpdf(path, null).Should().Contain($"P = {permissions}", "the fixture must carry its mask, read by qpdf");
        return path;
    }

    private static string Qpdf(string path, string? password)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        return QpdfReferenceTool.ShowEncryption(path, password) ?? throw new InvalidOperationException("qpdf could not read " + path);
    }

    private static void QpdfChecks(string path, string? password)
    {
        var check = QpdfReferenceTool.Check(path, password);
        check.Should().NotBeNull();
        check!.Value.Success.Should().BeTrue($"qpdf --check must accept the copy:\n{check.Value.Output}");
    }

    // ---- Remove Restrictions on a file with an open password ----------------------------------

    [FixedAvaloniaFact]
    public async Task RemoveRestrictions_OnAUserPasswordFile_WritesAnUnencryptedCopy_ThatOpensWithoutAPassword_QpdfVerified()
    {
        var input = CorpusFixture(UserPasswordFixture);
        var password = CorpusPasswords.For(input);
        password.Should().NotBeNullOrEmpty("the manifest records this fixture's user password");
        Qpdf(input, password).Should().Contain("P = -3392", "the source is restricted, read by qpdf");

        var output = Path.Combine(_tempDir, "unrestricted-user.pdf");
        var rig = Load(input, password, saveAnswer: output);
        rig.Actions.CanRemoveRestrictions.Should().BeTrue();
        (await rig.Actions.RemoveRestrictionsWithPickerAsync()).Should().Be(output);

        // Marc, 2026-12-18: the copy drops the open password too, so anyone with the file opens it.
        rig.Actions.RemoveRestrictionsMessage(rig.Documents.GetCurrentDocument()!.Permissions)
            .Should().Contain("no password and no encryption").And.Contain("anyone with the file can open it");
        QpdfReferenceTool.IsEncrypted(output).Should().BeFalse("Remove Restrictions drops the open password");
        QpdfReferenceTool.RequiresPassword(output).Should().Be(QpdfPasswordStatus.NotEncrypted);
        Qpdf(output, null).Should().Contain("File is not encrypted", "qpdf --show-encryption reports no encryption");
        QpdfChecks(output, null);
        using var reopened = Excise.Core.Document.PdfDocument.Open(output);
        reopened.IsEncrypted.Should().BeFalse("the copy opens with no password");
        reopened.Pages.Count.Should().BeGreaterThan(0);
    }

    // ---- Remove Restrictions on owner-only files ----------------------------------------------

    [FixedAvaloniaFact]
    public async Task RemoveRestrictions_OnTheOwnerOnlyCorpusFile_WritesAnUnencryptedCopy_WithoutAPassword_QpdfVerified()
    {
        var input = CorpusFixture(OwnerOnlyFixture);
        var password = CorpusPasswords.For(input); // null: it opens with the empty user password
        password.Should().BeNullOrEmpty("the fixture is owner-password-only");
        Qpdf(input, password).Should().Contain("P = -3392");

        var output = Path.Combine(_tempDir, "unrestricted-owner-only.pdf");
        var rig = Load(input, password, saveAnswer: output);
        rig.Actions.HasOpenPassword.Should().BeFalse();
        (await rig.Actions.RemoveRestrictionsWithPickerAsync()).Should().Be(output);

        QpdfReferenceTool.IsEncrypted(output).Should().BeFalse(
            "the copy is always saved unencrypted, with no password");
        QpdfReferenceTool.RequiresPassword(output).Should().Be(QpdfPasswordStatus.NotEncrypted);
        QpdfChecks(output, null);
    }

    [FixedAvaloniaFact]
    public async Task RemoveRestrictionsCommand_OnAGeneratedOwnerOnlyFile_ConfirmsNamingTheRestrictions_ThenWritesTheCopy()
    {
        var input = GeneratedOwnerOnly(-4 & ~(4L | 16L)); // print and copy denied
        var output = Path.Combine(_tempDir, "menu-copy.pdf");
        var rig = Load(input, null, saveAnswer: output);

        await rig.Actions.RemoveRestrictionsFromMenuAsync();

        rig.Confirm.Asked.Should().ContainSingle();
        rig.Confirm.Asked[0].Title.Should().Be("Remove Restrictions");
        rig.Confirm.Asked[0].Message.Should().Contain("Printing").And.Contain("copying text and images")
            .And.Contain("no password and no encryption");
        rig.Picker.SaveRequests.Should().ContainSingle().Which.Title.Should().Be("Save Unrestricted PDF As");
        QpdfReferenceTool.IsEncrypted(output).Should().BeFalse();
        var toast = rig.Toasts.Should().ContainSingle(t => t.Message == "Restrictions removed").Subject;
        toast.Action!.Label.Should().Be("Open");
        await toast.Action.RunAsync();
        rig.Host.Opened.Should().Equal(output);
    }

    [FixedAvaloniaFact]
    public async Task RemoveRestrictionsCommand_Declined_AsksForNoFileAndWritesNothing()
    {
        var input = GeneratedOwnerOnly(-4 & ~16L);
        var rig = Load(input, null, saveAnswer: Path.Combine(_tempDir, "never.pdf"), confirm: false);

        await rig.Actions.RemoveRestrictionsFromMenuAsync();

        rig.Confirm.Asked.Should().ContainSingle();
        rig.Picker.SaveRequests.Should().BeEmpty("declining the confirmation ends the command");
        File.Exists(Path.Combine(_tempDir, "never.pdf")).Should().BeFalse();
    }

    // #2409: not enforcing restrictions in the viewer must not strip them from the saved file.
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SaveAs_WithRestrictionsNotEnforced_KeepsTheFilesOwnPermissions_QpdfVerified()
    {
        const long permissions = -4 & ~(4L | 16L); // print and copy denied
        var input = GeneratedOwnerOnly(permissions);
        var output = Path.Combine(_tempDir, "saved-unchanged.pdf");
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(input);
        vm.Permissions.EnforceDocumentRestrictions.Should().BeFalse("fixture precondition: the default");
        vm.Printing.CanPrint.Should().BeTrue();

        vm.PickSavePdfPathOverride = () => Task.FromResult<string?>(output);
        await vm.SaveAsCommand.Execute();

        File.Exists(output).Should().BeTrue();
        QpdfReferenceTool.IsEncrypted(output).Should().BeTrue("encryption round-trips");
        Qpdf(output, null).Should().Contain($"P = {permissions}", "the saved file keeps its own /P, read by qpdf");
    }

    [FixedAvaloniaFact]
    public void RemoveRestrictions_IsUnavailable_OnAnEncryptedFileThatRestrictsNothing()
    {
        var input = GeneratedOwnerOnly(-4);
        Load(input, null).Actions.CanRemoveRestrictions.Should().BeFalse(
            "the menu item is enabled only when /P denies something");
    }

    // ---- Security dialog: owner-only route (#1548 accidental path 1) ---------------------------

    [FixedAvaloniaFact]
    public async Task SecurityDialog_OnAnOwnerOnlyFile_RoutesRemoveToRemoveRestrictions_AndAsksNoPassword()
    {
        var input = GeneratedOwnerOnly(-4 & ~16L);
        var output = Path.Combine(_tempDir, "dialog-owner-only.pdf");
        var rig = Load(input, null, saveAnswer: output);
        SecurityDialogViewModel? seen = null;
        rig.Host.OnDialog = async dialog =>
        {
            seen = dialog;
            dialog.ShowCurrentPassword.Should().BeFalse("there is no open password to type");
            dialog.RemoveRoutesToRestrictions.Should().BeTrue();
            dialog.RemoveButtonText.Should().Be("Remove Restrictions...");
            dialog.AllowCopy.Should().BeFalse("the boxes start at the document's own /P");
            dialog.AllowPrint.Should().BeTrue();
            await dialog.RemoveProtectionCommand.Execute();
            rig.Toasts.Should().BeEmpty("the dialog is still over the window");
        };

        await rig.Actions.ShowSecurityDialogAsync();

        seen.Should().NotBeNull();
        await rig.Toasts.Should().ContainSingle().Subject.Action!.RunAsync();
        rig.Host.Opened.Should().Equal([output], "#2603: Open opens the copy");
        rig.Confirm.Asked.Should().ContainSingle().Which.Title.Should().Be("Remove Restrictions",
            "a blank Current password must not reach Remove Password Protection");
        seen!.ResultMessage.Should().StartWith("Restrictions removed");
        QpdfReferenceTool.IsEncrypted(output).Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task SecurityDialog_OnAUserPasswordFile_KeepsRemoveProtection_AndItStillNeedsThePassword()
    {
        var input = CorpusFixture(UserPasswordFixture);
        var rig = Load(input, CorpusPasswords.For(input), saveAnswer: Path.Combine(_tempDir, "never.pdf"));
        rig.Host.OnDialog = async dialog =>
        {
            dialog.ShowCurrentPassword.Should().BeTrue();
            dialog.RemoveRoutesToRestrictions.Should().BeFalse();
            dialog.RemoveButtonText.Should().Be("Remove Protection");
            await dialog.RemoveProtectionCommand.Execute(); // Current password left blank
            dialog.ErrorMessage.Should().Be("Current password is incorrect.");
        };

        await rig.Actions.ShowSecurityDialogAsync();

        rig.Confirm.Asked.Should().BeEmpty("a wrong password stops before the confirmation");
        rig.Picker.SaveRequests.Should().BeEmpty();
    }

    // ---- Security dialog: permission boxes ----------------------------------------------------

    [FixedAvaloniaFact]
    public async Task SecurityDialog_UncheckingCopy_WritesThatMask_QpdfVerified()
    {
        var input = Path.Combine(_tempDir, "plain.pdf");
        using (var plain = Excise.Core.Document.PdfDocument.CreateNew())
        {
            plain.Pages.AddBlank();
            plain.Save(input);
        }
        var output = Path.Combine(_tempDir, "copy-denied.pdf");
        var rig = Load(input, null, saveAnswer: output);
        rig.Host.OnDialog = async dialog =>
        {
            dialog.CanApply.Should().BeFalse("nothing to protect yet");
            dialog.AllowCopy = false;
            dialog.CanApply.Should().BeFalse("a restriction needs a password of its own");
            dialog.NewOwnerPassword = "owner-2086";
            dialog.CanApply.Should().BeTrue("the password that lifts the restriction is there");
            await dialog.ApplyCommand.Execute();
        };

        await rig.Actions.ShowSecurityDialogAsync();

        var encryption = Qpdf(output, null);
        encryption.Should().Contain($"P = {-4 & ~16}");
        encryption.Should().Contain("extract for any purpose: not allowed");
        encryption.Should().Contain("print high resolution: allowed");
        encryption.Should().Contain("modify anything: allowed");
        QpdfChecks(output, null);
    }

    // ---- the status-bar lock ------------------------------------------------------------------

    [FixedAvaloniaFact]
    public async Task Lock_ListsWhatTheOpenDocumentRestricts_AndHidesForAnUnrestrictedOne()
    {
        var restricted = GeneratedOwnerOnly(-4 & ~(4L | 16L | 32L));
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(restricted);
            await KeyboardTestHelpers.FlushDispatcherAsync();

            var indicator = window.GetLogicalDescendants().OfType<Button>()
                .Single(b => b.Name == "DocumentRestrictionsIndicator");
            indicator.IsVisible.Should().BeTrue();
            vm.Permissions.CanRemoveRestrictions.Should().BeTrue();
            var tip = ToolTip.GetTip(indicator) as string;
            tip.Should().Contain("Printing").And.Contain("Copying text and images").And.Contain("Adding comments")
                .And.Contain("Remove Restrictions");
            AutomationProperties.GetHelpText(indicator).Should().Be(tip, "a screen reader hears the same list");
            // #2409: not enforced by default; the notice names the first two and counts the rest.
            vm.Permissions.DocumentRestrictionsLabel.Should().Be("Not enforced: printing, copying +1");

            vm.Permissions.EnforceDocumentRestrictions = true;
            vm.Permissions.DocumentRestrictionsLabel.Should().Be("Restricted: printing, copying +1");
            vm.Permissions.EnforceDocumentRestrictions = false;

            await vm.LoadDocumentAsync(GeneratedOwnerOnly(-4));
            await KeyboardTestHelpers.FlushDispatcherAsync();
            indicator.IsVisible.Should().BeFalse("an encrypted file that restricts nothing shows no lock");
            vm.Permissions.CanRemoveRestrictions.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }
}
