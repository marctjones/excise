using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Signatures;
using Excise.TestSupport;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Excise.App.Services;
using Excise.App.ViewModels;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #643 (superseding the #638 warning these tests originally pinned): saving
/// a copy derived from an encrypted source document PRESERVES the
/// encryption — same algorithm/permissions, same password — silently,
/// because nothing is lost. The old "Encryption Will Be Removed"
/// confirmation must NOT appear on the normal save path anymore; dropping
/// protection is only reachable through the Security dialog's explicit
/// Remove Protection action (#641). Unencrypted sources must, as before,
/// never see any encryption dialog.
/// </summary>
public class EncryptedDocumentSaveWarningTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-encrypted-save-warning-{Guid.NewGuid():N}");

    public EncryptedDocumentSaveWarningTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    /// <summary>Records whether/how <see cref="ShowConfirmAsync"/> was called; returns a settable result.</summary>
    private sealed class FakeUserDialogService : IUserDialogService
    {
        public int ConfirmCallCount { get; private set; }
        public bool ConfirmResult { get; set; }

        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            ConfirmCallCount++;
            return Task.FromResult(ConfirmResult);
        }
    }

    // #1706 — TestRepoLayout, not a hand-rolled walk to .git/excise.sln. The
    // old walk stopped at a worktree's .git FILE, short of the MAIN checkout
    // where the gitignored corpora below actually live.
    private static string FindRepoRoot() =>
        TestRepoLayout.MainCheckoutRoot
        ?? throw new DirectoryNotFoundException("Could not find repository root from test base directory.");

    private const string EncryptedFixtureRelativePath = "test-pdfs/pdfjs/issue15893_reduced.pdf";
    private const string EncryptedFixturePassword = "test";

    private static string? ExistingEncryptedFixturePathOrNull()
    {
        var path = Path.Combine(FindRepoRoot(), EncryptedFixtureRelativePath);
        return File.Exists(path) ? path : null;
    }

    private static (MainWindowViewModel vm, FakeUserDialogService dialog) CreateViewModel(
        PdfDocumentService documentService)
    {
        var loggerFactory = NullLoggerFactory.Instance;
        var dialog = new FakeUserDialogService();
        var vm = MainWindowViewModelTestFactory.Create(
            NullLogger<MainWindowViewModel>.Instance,
            loggerFactory,
            documentService,
            new RedactionService(NullLogger<RedactionService>.Instance, loggerFactory),
            new PdfTextExtractionService(NullLogger<PdfTextExtractionService>.Instance),
            new PdfSearchService(NullLogger<PdfSearchService>.Instance),
            new SignatureVerificationService(null),
            new FilenameSuggestionService(),
            new ToastService(),
            dialogService: dialog);
        return (vm, dialog);
    }

    /// <summary>
    /// #1768: a generated fixture BESIDE the pdfjs-corpus test below, not
    /// instead of it -- a document excise both encrypts and re-reads is a
    /// self-oracle for excise's own encryption round-trip (CLAUDE.md #1617),
    /// which the pdfjs-produced fixture (issue15893_reduced.pdf, encrypted
    /// by a different producer) corroborates independently. This gives the
    /// preserve-on-save contract a row when that corpus is absent.
    /// </summary>
    private string SaveEncryptedFixture(string password)
    {
        var plainPath = Path.Combine(_tempDir, "plain-for-encrypt.pdf");
        using (var plain = PdfDocument.CreateNew())
        {
            plain.Pages.AddBlank();
            plain.Save(plainPath);
        }

        var encryptedPath = Path.Combine(_tempDir, "generated-encrypted-source.pdf");
        using var doc = PdfDocument.Open(File.ReadAllBytes(plainPath));
        doc.Save(encryptedPath, new Excise.Objects.Encryption.PdfEncryptionOptions
        {
            UserPassword = password,
            OwnerPassword = "owner-1768",
            Permissions = -4,
        });
        return encryptedPath;
    }

    [Fact]
    public async Task SaveFileAsAsync_EncryptedGeneratedSource_SavesEncrypted_WithoutAskingAnything()
    {
        const string password = "generated-pw";
        var fixturePath = SaveEncryptedFixture(password);

        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documentService.LoadDocument(fixturePath, password);
        documentService.IsEncrypted.Should().BeTrue("fixture is a password-protected PDF");

        var (vm, dialog) = CreateViewModel(documentService);
        dialog.ConfirmResult = false;

        var outputPath = Path.Combine(_tempDir, "generated-preserved.pdf");
        await vm.SaveFileAsAsync(outputPath);

        dialog.ConfirmCallCount.Should().Be(0,
            "preserving the source's protection is the good path (#643) — there is no loss to confirm");
        File.Exists(outputPath).Should().BeTrue();

        using var reopened = PdfDocument.Open(File.ReadAllBytes(outputPath), new PdfOpenOptions { UserPassword = password });
        reopened.IsEncrypted.Should().BeTrue("saving an encrypted document must keep it encrypted (#643)");
    }

    [Fact]
    public async Task SaveFileAsAsync_EncryptedSource_SavesEncrypted_WithoutAskingAnything()
    {
        var fixturePath = ExistingEncryptedFixturePathOrNull();
        Assert.SkipWhen(fixturePath == null,
            TestRepoLayout.AbsenceReason("encrypted pdfjs corpus fixture", EncryptedFixtureRelativePath));

        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documentService.LoadDocument(fixturePath!, EncryptedFixturePassword);
        documentService.IsEncrypted.Should().BeTrue("fixture is a password-protected PDF");

        var (vm, dialog) = CreateViewModel(documentService);
        dialog.ConfirmResult = false; // if any dialog were shown and declined, the save must still happen

        var outputPath = Path.Combine(_tempDir, "preserved.pdf");
        await vm.SaveFileAsAsync(outputPath);

        dialog.ConfirmCallCount.Should().Be(0,
            "preserving the source's protection is the good path (#643) — there is no loss to confirm");
        File.Exists(outputPath).Should().BeTrue();

        // The output must still be protected by the SAME password.
        var withoutPassword = () => PdfDocument.Open(File.ReadAllBytes(outputPath));
        withoutPassword.Should().Throw<Excise.Objects.Parsing.PdfEncryptionNotSupportedException>(
            "the saved copy must still require the source's password");

        using var reopened = PdfDocument.Open(File.ReadAllBytes(outputPath), new PdfOpenOptions { UserPassword = EncryptedFixturePassword });
        reopened.IsEncrypted.Should().BeTrue("saving an encrypted document must keep it encrypted (#643)");

        // The post-save reload must have reopened excise's own (now encrypted)
        // output with the remembered password — before that fix, the reload
        // threw and was silently swallowed by SaveFileAsAsync's catch.
        vm.PdfCoreDocument.Should().NotBeNull(
            "the app must be able to reload its own re-encrypted output with the remembered password");
        vm.PdfCoreDocument!.PageCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public void SaveDocument_EncryptedSource_PreservesPermissionsMask()
    {
        var fixturePath = ExistingEncryptedFixturePathOrNull();
        Assert.SkipWhen(fixturePath == null,
            TestRepoLayout.AbsenceReason("encrypted pdfjs corpus fixture", EncryptedFixtureRelativePath));

        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documentService.LoadDocument(fixturePath!, EncryptedFixturePassword);
        var sourcePermissions = documentService.GetCurrentDocument()!.Permissions.RawValue;

        var outputPath = Path.Combine(_tempDir, "service-save.pdf");
        documentService.SaveDocument(outputPath);

        using var reopened = PdfDocument.Open(File.ReadAllBytes(outputPath), new PdfOpenOptions { UserPassword = EncryptedFixturePassword });
        reopened.IsEncrypted.Should().BeTrue();
        reopened.Permissions.RawValue.Should().Be(sourcePermissions,
            "the source /P permission mask must survive the service-level save round-trip (#643)");

        // The service reloads from the saved file; the loaded document must
        // still be usable (i.e. it reopened its own encrypted output with
        // the remembered password).
        documentService.IsDocumentLoaded.Should().BeTrue();
        documentService.IsEncrypted.Should().BeTrue();
    }

    [Fact]
    public async Task SaveFileAsAsync_UnencryptedSource_NeverAsksForConfirmation()
    {
        var blankPath = Path.Combine(_tempDir, "blank.pdf");
        using (var doc = PdfDocument.CreateNew())
        {
            doc.Pages.AddBlank();
            doc.Save(blankPath);
        }

        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documentService.LoadDocument(blankPath);
        documentService.IsEncrypted.Should().BeFalse();

        var (vm, dialog) = CreateViewModel(documentService);
        dialog.ConfirmResult = false; // even if it were asked and declined, saving should never be blocked here

        var outputPath = Path.Combine(_tempDir, "blank-saved.pdf");
        await vm.SaveFileAsAsync(outputPath);

        dialog.ConfirmCallCount.Should().Be(0, "an unencrypted source must never trigger the encryption-loss warning");
        File.Exists(outputPath).Should().BeTrue();
    }
}
