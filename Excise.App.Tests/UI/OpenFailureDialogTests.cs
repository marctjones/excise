using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Attachments;
using Excise.Core.Document;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2159: a failed open reports through the injected <see cref="IUserDialogService"/>,
/// not through a second dialog the view model built from
/// <c>Application.Current.ApplicationLifetime</c>. The old path could not be
/// observed in a headless test at all.
/// </summary>
[Collection("AvaloniaTests")]
public class OpenFailureDialogTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "excise-openfail-" + Guid.NewGuid().ToString("N"));

    public OpenFailureDialogTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* temp cleanup; the OS reclaims it */ }
    }

    private sealed class RecordingDialogService : IUserDialogService
    {
        public List<(string Title, string Message)> Messages { get; } = new();

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add((title, message));
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(false);

        /// <summary>Answers to the password prompt, in order; null is Cancel.</summary>
        public Queue<string?> Passwords { get; } = new();

        public List<string> PasswordPrompts { get; } = new();

        public Task<string?> PromptPasswordAsync(string title, string message)
        {
            PasswordPrompts.Add(message);
            return Task.FromResult(Passwords.Count > 0 ? Passwords.Dequeue() : null);
        }
    }

    private string Encrypted(string password)
    {
        var plain = Path.Combine(_tempDir, "plain.pdf");
        TestPdfGenerator.CreateTextOnlyPdf(plain, "ENCRYPTED_FIXTURE");
        var path = Path.Combine(_tempDir, "locked.pdf");
        using var document = Excise.Core.Document.PdfDocument.Open(plain);
        document.Save(path, new Excise.Objects.Encryption.PdfEncryptionOptions
        {
            UserPassword = password,
            OwnerPassword = "owner-2479",
            Algorithm = Excise.Objects.Encryption.PdfEncryptionAlgorithm.Aes128,
        });
        return path;
    }

    [Fact]
    public async Task CancelAtThePasswordPrompt_StopsQuietly()
    {
        var dialog = new RecordingDialogService();
        dialog.Passwords.Enqueue(null);
        var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog);

        await vm.LoadDocumentAsync(Encrypted("right-2479"));

        dialog.PasswordPrompts.Should().ContainSingle();
        dialog.Messages.Should().BeEmpty("#2479: Cancel is the user's choice, not an error");
        vm.IsDocumentLoaded.Should().BeFalse();
    }

    [Fact]
    public async Task AWrongPassword_AsksAgain_AndTheRightOneOpens()
    {
        var dialog = new RecordingDialogService();
        dialog.Passwords.Enqueue("wrong-2479");
        dialog.Passwords.Enqueue("right-2479");
        var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog);

        await vm.LoadDocumentAsync(Encrypted("right-2479"));

        dialog.PasswordPrompts.Should().HaveCount(2);
        dialog.PasswordPrompts[1].Should().Contain("incorrect");
        dialog.Messages.Should().BeEmpty();
        vm.IsDocumentLoaded.Should().BeTrue();
    }

    /// <summary>#2742: only the attachments are encrypted, so the PDF opens for reading without the password.</summary>
    [Fact]
    public async Task ProtectedAttachments_AskForThePassword_AndCancelStillOpensThePdf()
    {
        var path = Path.Combine(_tempDir, "attachments.pdf");
        await File.WriteAllBytesAsync(path, AlteredEncryptedFixtures.MixedMethods("attachments-only"));

        var dialog = new RecordingDialogService();
        dialog.Passwords.Enqueue("wrong-2706");
        dialog.Passwords.Enqueue(AlteredEncryptedFixtures.Password);
        var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog);
        await vm.LoadDocumentAsync(path);

        dialog.PasswordPrompts.Should().HaveCount(2);
        dialog.PasswordPrompts[0].Should().Contain("attachments");
        vm.PdfCoreDocument!.GetEmbeddedFiles().Should().ContainSingle().Which.Bytes.Should().NotBeNull();

        var cancelled = new RecordingDialogService();
        var reader = MainWindowViewModelTestFactory.Create(dialogService: cancelled);
        await reader.LoadDocumentAsync(path);

        cancelled.PasswordPrompts.Should().ContainSingle();
        cancelled.Messages.Should().BeEmpty();
        reader.IsDocumentLoaded.Should().BeTrue();
        reader.PdfCoreDocument!.GetPage(1).Text.Should().Contain(AlteredEncryptedFixtures.PageText);
    }

    [Fact]
    public async Task LoadDocument_OfAFileThatIsNotAPdf_ReportsThroughTheDialogService()
    {
        var path = Path.Combine(_tempDir, "not-a-pdf.pdf");
        await File.WriteAllTextAsync(path, "this is not a PDF at all");
        var dialog = new RecordingDialogService();
        var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog);

        await vm.LoadDocumentAsync(path);

        var (title, message) = dialog.Messages.Should().ContainSingle().Subject;
        title.Should().Be("Cannot Open PDF");
        message.Should().Contain("not-a-pdf.pdf").And.Contain("damaged or isn't a PDF",
            "#2485: plain words, not the parser's exception text");
        vm.IsDocumentLoaded.Should().BeFalse();
    }
}
