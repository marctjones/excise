using Excise.Core.Document;
using Excise.Core.Signatures;
using Excise.Core.Writing;
using System;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.ViewModels;

/// <summary>
/// #1308 — the production entry point for applying a digital signature.
///
/// <para><see cref="SignatureApplicationService"/> and
/// <see cref="SigningCertificateFactory"/> existed and were tested, but nothing
/// outside the test project called them: deterministic reachability found them
/// reachable from Excise.App.Tests and from no production code. A capability
/// that only its own tests can reach is not shipped, it is shelved.</para>
///
/// <para><b>It signs the file on disk</b>, not the document in memory: a file that is already signed
/// is only added to, so its signatures stay valid (#2560). Edits that are not saved are not in that
/// file, so signing over them is refused, or asked about when saving them would break a signature.</para>
/// </summary>
internal partial class MainWindowViewModel
{
    /// <summary>
    /// Pick a PKCS#12 certificate, pick an output path, sign. The certificate
    /// password is requested through the same prompt an encrypted document
    /// uses, and is never logged or retained.
    /// </summary>
    /// <param name="fieldName">The empty signature field to sign; null for the document's usual one.</param>
    public async Task SignDocumentAsync(string? fieldName = null)
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null)
        {
            _toastService.ShowWarning("Open a document before signing");
            return;
        }

        if (string.IsNullOrWhiteSpace(_currentFilePath) || !File.Exists(_currentFilePath))
        {
            _toastService.ShowWarning("Save the document before signing",
                "A signature covers the bytes on disk, so the file must exist first.");
            return;
        }

        FinishTypingOnPage();
        if (await ReadyToSignAsync(fieldName) is not var (field, answers))
            return;

        var certFiles = await _filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = "Choose a signing certificate (PKCS#12)",
            AllowMultiple = false,
            Filters = new[] { FilePickerFilters.Pkcs12Certificate },
        });

        if (certFiles is not { Count: > 0 } || certFiles[0] is not { Length: > 0 } certPath)
            return;

        // Cancel returns null; an empty string is a legitimate empty password.
        var password = await _dialogService.PromptPasswordAsync(
            "Certificate Password",
            $"Password for {Path.GetFileName(certPath)}");
        if (password == null)
            return;

        var outFile = await _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = "Save Signed Copy",
            DefaultExtension = "pdf",
            SuggestedFileName = SuggestSignedFilename(SuggestionPath),
            Filters = new[] { FilePickerFilters.Pdf },
        });

        if (outFile is not { Length: > 0 } outputPath)
            return;

        await SignDocumentAsAsync(certPath, password, outputPath, field, answers);
    }

    /// <summary>
    /// Everything that can stop a signature, asked before the certificate is (#2560). Returns the field
    /// to sign and the unsaved answers to add with the signature, or null when the user was told why not.
    /// </summary>
    private async Task<(string Field, FormAnswers? Answers)?> ReadyToSignAsync(string? fieldName)
    {
        if (FileState.PendingRedactionsCount > 0 || FileState.AppliedRedactionsCount > 0)
        {
            _toastService.ShowWarning("Finish redacting before signing",
                "Save the redacted copy, then sign that one. A signature on this file would cover the text you marked.");
            return null;
        }

        if (_documentService.GetCurrentDocument() is { IsEncrypted: true })
        {
            _toastService.ShowWarning("Excise can't sign a password-protected file",
                "Save an unprotected copy first, then sign that one.");
            return null;
        }

        SigningRules rules;
        bool isBroken;
        try
        {
            var path = _currentFilePath;
            (rules, isBroken) = await Task.Run(() => _signatureWorkflowService.CheckBeforeSigning(path));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the signatures of {Input}", _currentFilePath);
            _toastService.ShowError("Excise can't sign this file", ex.Message);
            return null;
        }
#pragma warning restore CA1031

        if (rules.Refusal is { } refusal)
        {
            _toastService.ShowWarning("This file can't be signed again", refusal);
            return null;
        }
        // A form's only empty box is the one to sign; with several, the user says which by clicking it.
        var field = fieldName ?? (rules.EmptyFields is [var only] ? only : rules.NewFieldName);
        if (field == null)
        {
            _toastService.ShowInfo("Click the signature box to sign in", "This file has several, and allows no new ones.");
            return null;
        }
        if (rules.RefusalToSign(field) is { } fieldRefusal)
        {
            _toastService.ShowWarning("This box can't be signed", fieldRefusal);
            return null;
        }

        FormAnswers? answers = null;
        if (FileState.HasUnsavedChanges)
        {
            if (rules.Signers.Count == 0)
            {
                _toastService.ShowWarning("Save your changes before signing",
                    "A signature would cover the last saved file, not the edits on screen.");
                return null;
            }
            (answers, _) = AnswersForSignedFile();
            if (answers == null && !await _dialogService.ShowConfirmAsync("Unsaved Changes",
                    $"Saving these edits would break {SignatureText.SignatureOf(rules.Signers)}. Sign without them?"))
                return null;
        }

        if (isBroken && !await _dialogService.ShowConfirmAsync("A Signature Does Not Match",
                "The file changed after it was signed, or a signature in it is damaged. "
                + "Your signature would not repair that. Add it anyway?"))
            return null;

        return (field, answers);
    }

    /// <summary>
    /// The headless half, so the workflow is reachable and testable without a
    /// file picker. Reports through the toast surface and never throws.
    /// </summary>
    public async Task SignDocumentAsAsync(
        string certificatePath, string? password, string outputPath, string? fieldName = null, FormAnswers? answers = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(certificatePath);
        ArgumentException.ThrowIfNullOrEmpty(outputPath);

        var inputPath = _currentFilePath;
        try
        {
            var signedBy = await Task.Run(() =>
            {
                using var certificate = SigningCertificateFactory.LoadFromPkcs12(certificatePath, password);
                var service = new SignatureApplicationService(
                    msg => (_signingLogger ??= NullLogger<SignatureApplicationService>.Instance)
                        .LogInformation("{Message}", msg));
                service.SignFile(inputPath, outputPath, certificate, new SignatureApplicationOptions
                {
                    FieldName = fieldName ?? SignatureApplicationOptions.DefaultFieldName,
                    Reason = "Approved in excise",
                    SigningTime = DateTimeOffset.Now,
                }, answers);
                using var signed = PdfDocument.Open(outputPath);
                return SigningRules.For(signed).Signers;
            });

            _logger.LogInformation("Signed {Input} to {Output}", inputPath, outputPath);
            _toastService.ShowSuccess(
                signedBy.Count > 1 ? $"{SignatureText.SignedBy(signedBy)}. The last signature covers the whole file" : "Document signed",
                $"Signed copy written to {Path.GetFileName(outputPath)}",
                ToastService.ToastAction.Open(outputPath, OpenSavedFileAsync));
        }
        catch (CannotAppendException ex)
        {
            // Rewriting the file would break the signatures in it, so there is nothing else to offer.
            _logger.LogWarning(ex, "Could not add a signature to {Input}", inputPath);
            _toastService.ShowError("Excise can't add a signature to this file without rewriting it", ex.Message);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            // The common failure is a wrong certificate password, which is the user's to act on.
            _logger.LogWarning(ex, "Signing failed for {Input}", inputPath);
            _toastService.ShowError("Signing failed", ex.Message);
        }
#pragma warning restore CA1031
    }

    private ILogger<SignatureApplicationService>? _signingLogger;

    /// <summary>
    /// Why a signature keeps this field as it is, or null when it may be filled in (#2593). A signature
    /// under a lock is broken by the new answer even when it is added to the file.
    /// </summary>
    internal string? RefusalToFill(PdfField field) =>
        _documentService.HasSignatures && _documentService.GetCurrentDocument() is { } document
            ? SigningRules.For(document).RefusalToFill(field.FullName)
            : null;

    internal static string SuggestSignedFilename(string currentFilePath)
    {
        if (string.IsNullOrWhiteSpace(currentFilePath))
            return "document_signed.pdf";

        var name = Path.GetFileNameWithoutExtension(currentFilePath);
        var extension = Path.GetExtension(currentFilePath);
        return $"{name}_signed{(string.IsNullOrEmpty(extension) ? ".pdf" : extension)}";
    }
}
