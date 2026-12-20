using System;
using System.IO;
using System.Threading.Tasks;
using Excise.Core.Parsing;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.Services;

/// <summary>
/// Loads the file a user opens: checks the path, opens it once through <see cref="PdfDocumentService"/>
/// (#917), retries an encrypted file with the previous document's password and then asks for one
/// (#643), and turns a failure into the words the user sees. Split out of
/// <c>MainWindowViewModel</c> (#2381); the window still owns what an open resets and shows.
/// </summary>
internal sealed class DocumentAcquirer
{
    private readonly PdfDocumentService _documentService;
    private readonly IUserDialogService _dialogService;

    public DocumentAcquirer(PdfDocumentService documentService, IUserDialogService dialogService)
    {
        _documentService = documentService;
        _dialogService = dialogService;
    }

    /// <summary>Throws when <paramref name="filePath"/> is empty or names no file.</summary>
    internal static void ValidatePath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path cannot be null or empty", nameof(filePath));

        if (!File.Exists(filePath))
            throw new FileNotFoundException($"PDF file not found: {filePath}", filePath);
    }

    /// <summary>
    /// Open <paramref name="filePath"/>, asking for a password when it needs one.
    /// <paramref name="reportStatus"/> receives the status-bar text while the password prompt shows.
    /// </summary>
    internal async Task<PdfCoreDocument> AcquireAsync(string filePath, Action<string> reportStatus)
    {
        try
        {
            return await LoadAsync(filePath, userPassword: null);
        }
        catch (PdfEncryptionNotSupportedException ex)
            when (PdfPasswordPrompt.IsPasswordVerificationFailure(ex))
        {
            return await AcquirePasswordProtectedAsync(filePath, reportStatus);
        }
    }

    private async Task<PdfCoreDocument> AcquirePasswordProtectedAsync(string filePath, Action<string> reportStatus)
    {
        // #643: first retry with the password used by the previous document.
        var rememberedPassword = _documentService.CurrentUserPassword;
        if (!string.IsNullOrEmpty(rememberedPassword))
        {
            try
            {
                return await LoadAsync(filePath, rememberedPassword);
            }
            catch (PdfEncryptionNotSupportedException ex)
                when (PdfPasswordPrompt.IsPasswordVerificationFailure(ex))
            {
                // Different document, different password: ask the user.
            }
        }

        reportStatus("Password required…");
        var password = await _dialogService.PromptPasswordAsync(
            "Password Required",
            "Enter the user password for this PDF.");
        if (password == null)
        {
            throw new PdfEncryptionNotSupportedException(
                "Password is required to open this PDF.");
        }

        reportStatus("Opening PDF…");
        return await LoadAsync(filePath, password);
    }

    /// <summary>
    /// Open the file once and share the service-owned, byte-backed instance
    /// between saving and viewing. See #917.
    /// </summary>
    private async Task<PdfCoreDocument> LoadAsync(string filePath, string? userPassword)
    {
        await Task.Run(() => _documentService.LoadDocument(filePath, userPassword));
        return _documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException(
                $"Document service reported no document after loading {filePath}.");
    }

    /// <summary>What the user is told when an open fails: a toast line and the dialog text.</summary>
    internal readonly record struct OpenFailure(string ToastDetail, string DialogMessage);

    internal static OpenFailure DescribeFailure(Exception exception)
    {
        if (PdfPasswordPrompt.IsPasswordVerificationFailure(exception)
            || exception.Message.Contains("owner password", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("password is required", StringComparison.OrdinalIgnoreCase))
        {
            return new("Password required or rejected.",
                "This PDF requires a user password. The password was not provided, was rejected, or the file uses an unsupported owner-password-only mode.");
        }

        if (exception.Message.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
        {
            return new("File is encrypted. Please provide an unencrypted version.",
                "This PDF is encrypted and cannot be opened.");
        }

        return new(exception.Message, $"Failed to open PDF:\n\n{exception.Message}");
    }
}
