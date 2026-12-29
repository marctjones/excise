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
    /// <param name="opened">The file, when it is open already (<see cref="OpenedImage.TakeDocument"/>).</param>
    internal async Task<PdfCoreDocument> AcquireAsync(string filePath, Action<string> reportStatus, PdfCoreDocument? opened = null)
    {
        if (opened != null)
        {
            await Task.Run(() => _documentService.LoadDocument(filePath, opened));
            return opened;
        }
        try
        {
            var document = await LoadAsync(filePath, userPassword: null);
            return await HasLockedAttachmentsAsync(document) ? await UnlockAttachmentsAsync(document, filePath, reportStatus) : document;
        }
        catch (PdfEncryptionNotSupportedException ex)
            when (PdfPasswordPrompt.IsPasswordVerificationFailure(ex))
        {
            return await AcquirePasswordProtectedAsync(filePath, reportStatus);
        }
    }

    /// <summary>
    /// Ask for the password of a document whose attachments alone are encrypted (#2742). Cancel opens it for
    /// reading, without them.
    /// </summary>
    private async Task<PdfCoreDocument> UnlockAttachmentsAsync(
        PdfCoreDocument document, string filePath, Action<string> reportStatus)
    {
        var prompt = "The attachments in this PDF are protected. Enter the password to open and save them, or cancel to only read the PDF.";
        while (await HasLockedAttachmentsAsync(document))
        {
            reportStatus("Password required…");
            var password = await _dialogService.PromptPasswordAsync("Password Required", prompt);
            if (password == null)
                break;

            reportStatus("Opening PDF…");
            document = await LoadAsync(filePath, password);
            prompt = "That password is incorrect. Try again, or cancel to only read the PDF.";
        }
        return document;
    }

    private static Task<bool> HasLockedAttachmentsAsync(PdfCoreDocument document) =>
        Task.Run(() => document.HasLockedAttachments);

    /// <summary>Open a recovered document (#2664). Its password was asked for before the work could be read.</summary>
    internal Task<PdfCoreDocument> AcquireRecoveredAsync(Recovery.RecoveredWork work) =>
        LoadAsync(work.PathToOpen, work.Password, work.Changes);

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

        // #2479: ask until the password opens the file or the user cancels, saying
        // so when the last one was wrong, as Preview and Acrobat do. Cancel is not
        // a failure: the open simply stops.
        var prompt = "Enter the password to open this PDF.";
        while (true)
        {
            reportStatus("Password required…");
            var password = await _dialogService.PromptPasswordAsync("Password Required", prompt);
            if (password == null)
                throw new DocumentOpenCancelledException();

            reportStatus("Opening PDF…");
            try
            {
                return await LoadAsync(filePath, password);
            }
            catch (PdfEncryptionNotSupportedException ex)
                when (PdfPasswordPrompt.IsPasswordVerificationFailure(ex))
            {
                prompt = "That password is incorrect. Try again.";
            }
        }
    }

    /// <summary>
    /// Open the file once and share the service-owned, byte-backed instance
    /// between saving and viewing. See #917.
    /// </summary>
    private async Task<PdfCoreDocument> LoadAsync(
        string filePath, string? userPassword, Excise.Core.Document.DocumentChanges? changes = null)
    {
        await Task.Run(() => _documentService.LoadDocument(filePath, userPassword, changes));
        return _documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException(
                $"Document service reported no document after loading {filePath}.");
    }

    /// <summary>What the user is told when an open fails.</summary>
    /// <param name="exception">What stopped the open.</param>
    /// <param name="kind">What the file was opened as; null for a PDF (#2380).</param>
    internal static string DescribeFailure(Exception exception, PageFileKind? kind = null)
    {
        // The converter's own refusals are written for the user.
        if ((kind != null && exception is InvalidDataException) || exception is Excise.Core.Signatures.SignedEnvelopeException)
            return exception.Message;

        // Plain words, no PDF internals (#2480); the exception itself is logged.
        if (PdfPasswordPrompt.IsPasswordVerificationFailure(exception)
            || exception.Message.Contains("owner password", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("password is required", StringComparison.OrdinalIgnoreCase))
        {
            return "This PDF needs a password to open, and the password was not accepted.";
        }

        if (exception.Message.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
        {
            return "This PDF is protected with a kind of encryption Excise can't open.";
        }

        if (exception is UnauthorizedAccessException)
        {
            return "You don't have permission to read this file.";
        }

        if (exception is IOException)
        {
            return "The file couldn't be read. It may be in use by another app or on a disconnected drive.";
        }

        return kind != null ? $"The file is damaged or isn't {kind.Noun} Excise can read." : "The file is damaged or isn't a PDF.";
    }
}

/// <summary>The user cancelled the password prompt (#2479): the open stops quietly.</summary>
internal sealed class DocumentOpenCancelledException : OperationCanceledException
{
    public DocumentOpenCancelledException()
        : base("The user cancelled the password prompt.")
    {
    }
}
