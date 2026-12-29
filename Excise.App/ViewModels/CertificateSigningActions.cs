using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Signatures;
using Excise.Core.Writing;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Signing with a certificate (#1308, #2557).
///
/// <para><b>It signs the file on disk</b>, not the document in memory: a file that is already signed
/// is only added to, so its signatures stay valid (#2560). Edits that are not saved are not in that
/// file, so the user is asked about them first.</para>
///
/// <para>The certificate and its key are released when signing ends, is cancelled or fails. The notice
/// over a signed file is <see cref="SignatureNoticeViewModel"/>'s.</para>
/// </summary>
internal sealed class CertificateSigningActions
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly SignatureVerificationWorkflowService _signatureWorkflowService;
    private readonly SignatureStore _signatureStore;
    private readonly IInstalledCertificates _installedCertificates;
    private readonly IFilePicker _filePicker;
    private readonly IDialogPresenter _dialogs;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly ISettingsStore _settingsStore;
    private readonly DocumentStateManager _fileState;
    private readonly SignatureNoticeViewModel _notice;
    private readonly Func<Task<DecodedStampImage?>> _makePicture;
    private readonly CertificateActions _certificates;
    private readonly ICertificateSigningHost _host;

    // Whether the user has already confirmed editing a signed document this
    // document-session (#1415). Reset for each newly opened document; there's no
    // "remember across documents" -- each signed document gets its own one-time warning.
    private bool _hasWarnedAboutSignedDocumentThisSession;

    /// <param name="makePicture">Asks for a new signature picture; null when cancelled.</param>
    public CertificateSigningActions(
        ILogger logger, PdfDocumentService documentService, SignatureVerificationWorkflowService signatureWorkflowService,
        SignatureStore signatureStore, IInstalledCertificates installedCertificates, IFilePicker filePicker,
        IDialogPresenter dialogs, IUserDialogService dialogService, ToastService toastService, ISettingsStore settingsStore,
        DocumentStateManager fileState, SignatureNoticeViewModel notice, Func<Task<DecodedStampImage?>> makePicture,
        CertificateActions certificates, ICertificateSigningHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _signatureWorkflowService = signatureWorkflowService;
        _signatureStore = signatureStore;
        _installedCertificates = installedCertificates;
        _filePicker = filePicker;
        _dialogs = dialogs;
        _dialogService = dialogService;
        _toastService = toastService;
        _settingsStore = settingsStore;
        _fileState = fileState;
        _notice = notice;
        _makePicture = makePicture;
        _certificates = certificates;
        _host = host;
    }

    /// <summary>
    /// File > Sign with Certificate: the window, then a click where the signature goes, then where to
    /// save the signed copy (#2557). Escape or Cancel on the way ends it with nothing written.
    /// </summary>
    /// <param name="fieldName">The empty signature field to sign; null for the document's usual one.</param>
    public async Task SignAsync(string? fieldName = null)
    {
        if (_documentService.GetCurrentDocument() == null)
        {
            _toastService.ShowWarning("Open a document before signing");
            return;
        }

        if (string.IsNullOrWhiteSpace(_host.WorkingFilePath) || !File.Exists(_host.WorkingFilePath))
        {
            _toastService.ShowWarning("Save the document before signing",
                "A signature covers the bytes on disk, so the file must exist first.");
            return;
        }

        await _host.FinishTypingOnPage();
        await _documentService.WaitForAllPagesAsync();
        if (WarnedThatFileChangedOnDisk())
            return;
        if (await ReadyToSignAsync(fieldName) is not var (field, answers, signers, emptyBoxesLeft))
            return;

        var box = BoxOf(field);
        var isNew = _documentService.GetCurrentDocument()?.GetAcroForm()?.FindField(field) == null;
        var settings = _settingsStore.Load();
        var picture = _signatureStore.Usual(initials: false) is { } usual ? _signatureStore.LoadPicture(usual.Id) : null;
        SignWithCertificateDialogViewModel dialog;
        while (true)
        {
            dialog = new SignWithCertificateDialogViewModel(_filePicker, _installedCertificates, new SigningChoices(
                File.Exists(settings.SigningCertificatePath) ? settings.SigningCertificatePath : null,
                settings.SigningCertificateThumbprint,
                Enum.TryParse<SignatureShows>(settings.SignatureShows, out var shows) ? shows : SignatureShows.NameAndDate,
                picture, isNew, HasBox: isNew || box != null,
                signers.Count == 0 ? null : signers.Count == 1
                    ? $"{signers[0]}'s signature will stay valid."
                    : "The signatures in this file will stay valid.",
                emptyBoxesLeft));
            await _dialogs.ShowDialogAsync(dialog);
            if (!dialog.WantsNew)
                break;
            if (await _certificates.CreateAsync() is { } made)
            {
                if (made.IsInstallFailed)
                    _toastService.ShowWarning("New certificate", _certificates.Describe(made));
                settings = _settingsStore.Load();
            }
        }
        if (dialog.Result is not { } certificate)
            return;

        _settingsStore.Update(s =>
        {
            s.SigningCertificatePath = dialog.CertificatePath ?? s.SigningCertificatePath;
            s.SigningCertificateThumbprint = dialog.InstalledThumbprint;
            // A field without a box chose Nothing for the user.
            if (dialog.HasBox)
                s.SignatureShows = dialog.Shows.ToString();
        });

        if (dialog.NeedsPicture)
        {
            picture = await _makePicture();
            if (picture == null)
            {
                certificate.Dispose();
                return;
            }
        }

        var plan = new SigningPlan(
            _host.WorkingFilePath, field, answers, certificate, dialog.Shows, dialog.ShowsPicture ? picture : null,
            dialog.Reason.Trim(), dialog.Location.Trim(), dialog.LocksDocument, _host.EditRevision);
        if (isNew && plan.Shows != SignatureShows.Nothing)
            await PlaceCertificateSignatureAsync(plan, settings.SignatureTextSize, startAt: null);
        else
            await FinishSigningAsync(plan, place: null, box);
    }

    /// <summary>Everything decided before the signature is placed and saved.</summary>
    /// <param name="EditRevision">The edits there were when the user was asked about them.</param>
    private sealed record SigningPlan(
        string InputPath, string Field, FormAnswers? Answers, SigningCertificate Certificate, SignatureShows Shows,
        DecodedStampImage? Picture, string Reason, string Location, bool LocksDocument, (int, int) EditRevision)
    {
        internal SignatureBox Box(DateTimeOffset time) => new(Certificate.Name, time, Reason, Location, Picture);
    }

    /// <summary>The place and size, as seen, of a form's own box; null when the field is new or shows nothing.</summary>
    private (int PageNumber, PdfRectangle Rect)? BoxOf(string fieldName) =>
        _documentService.GetCurrentDocument()?.GetAcroForm()?.FindField(fieldName) is { Rect: { } rect } field
        && rect.Normalize() is { Width: > 0, Height: > 0 } box
            ? (field.WidgetPageNumbers is [{ } page, ..] ? page : field.PageNumber ?? 1, box)
            : null;

    /// <summary>The signing that a click on the page started. Completed when none is running.</summary>
    internal Task Signing { get; private set; } = Task.CompletedTask;

    private Task PlaceCertificateSignatureAsync(
        SigningPlan plan, double textSize, (int PageNumber, PdfRectangle Rect)? startAt)
    {
        var box = plan.Box(DateTimeOffset.Now);
        var (width, height) = box.SizeFor(Math.Clamp(textSize, SignatureBox.ReadableTextSize, 72));
        return _host.BeginPlacementAsync(
            new PlacementRequest("certificate signature", box.Preview(), width, height,
                (page, rect) => Signing = FinishSigningAsync(plan, (page, rect), (page, rect)))
            {
                StartAt = startAt,
                IsDroppedBySaving = true,
                Cancelled = plan.Certificate.Dispose,
                SizeUsed = (w, h) => _settingsStore.Update(s => s.SignatureTextSize = Math.Round(box.TextSizeIn(w, h), 2)),
            },
            startAt?.PageNumber);
    }

    /// <summary>Ask where to save, sign, and open the signed copy.</summary>
    /// <param name="place">Where a new field goes; null for a form's own, or one that shows nothing.</param>
    /// <param name="box">The box that will show, if any.</param>
    private async Task FinishSigningAsync(
        SigningPlan plan, (int PageNumber, PdfRectangle Rect)? place, (int PageNumber, PdfRectangle Rect)? box)
    {
        var isPlacedAgain = false;
        try
        {
            if (WarnedThatDocumentChanged(plan))
                return;

            if (plan.Shows != SignatureShows.Nothing && box is { } shown
                && _documentService.GetCurrentDocument()?.GetPage(shown.PageNumber) is { } page)
            {
                var (width, height) = page.Rotation is 90 or 270
                    ? (shown.Rect.Height, shown.Rect.Width) : (shown.Rect.Width, shown.Rect.Height);
                var size = plan.Box(DateTimeOffset.Now).TextSizeIn(width, height);
                if (size < SignatureBox.ReadableTextSize && !await _dialogService.ShowConfirmAsync("Too Small to Read",
                        "The text in this signature box will be too small to read. The signature is valid all the same. Sign anyway?"))
                {
                    if (place != null)
                    {
                        isPlacedAgain = true;
                        await PlaceCertificateSignatureAsync(plan, size, place);
                    }
                    return;
                }
            }

            if (await SignedCopyPathAsync(plan.InputPath) is { } outputPath && !WarnedThatDocumentChanged(plan))
                await SignToAsync(plan, place, outputPath);
        }
        catch (Exception ex) when (SigningCertificate.WasCancelled(ex))
        {
            // The user said no to the system's question about the key. Nothing was written.
            _logger.LogInformation("Signing cancelled for {Input}", plan.InputPath);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Signing failed for {Input}", plan.InputPath);
            _toastService.ShowError("Signing failed", ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            if (!isPlacedAgain)
                plan.Certificate.Dispose();
        }
    }

    /// <summary>True, and the user told, when the file no longer is what they chose to sign.</summary>
    private bool WarnedThatDocumentChanged(SigningPlan plan)
    {
        if (_host.WorkingFilePath == plan.InputPath && _host.EditRevision == plan.EditRevision && _fileState.PendingRedactionsCount == 0)
            return WarnedThatFileChangedOnDisk();
        _toastService.ShowWarning("The document changed while you were signing",
            "Choose Sign with Certificate again, so that your signature covers what you see.");
        return true;
    }

    /// <summary>
    /// True, and the user told, when another program has written the open file: the signature covers the
    /// file, and the window shows the version before.
    /// </summary>
    private bool WarnedThatFileChangedOnDisk()
    {
        if (_documentService.GetCurrentDocument()?.SourceFileState is not { } opened || !opened.HasChangedOnDisk())
            return false;
        _toastService.ShowWarning("Another program changed this file",
            "Your signature would cover a version you haven't seen. Open the file again, then sign it.");
        return true;
    }

    /// <summary>Where the signed copy goes: never over the file being signed. Null when cancelled.</summary>
    private async Task<string?> SignedCopyPathAsync(string inputPath)
    {
        while (true)
        {
            var path = await _filePicker.SaveFileAsync(new SaveFileRequest
            {
                Title = "Save Signed Copy",
                DefaultExtension = "pdf",
                SuggestedFileName = SuggestSignedFilename(_host.SuggestionPath),
                Filters = [FilePickerFilters.Pdf],
            });
            if (path is not { Length: > 0 })
                return null;
            if (!PdfDocumentLifetime.PathsReferToSameFile(path, inputPath))
                return path;
            await _dialogService.ShowMessageAsync("Choose Another Name",
                "The signed copy is a new file, so that you keep the unsigned one. Give it another name or folder.");
        }
    }

    private async Task SignToAsync(SigningPlan plan, (int PageNumber, PdfRectangle Rect)? place, string outputPath)
    {
        try
        {
            var signedBy = await Task.Run(() =>
            {
                var time = DateTimeOffset.Now;
                var box = plan.Shows == SignatureShows.Nothing ? null : plan.Box(time);
                new SignatureApplicationService(message => _logger.LogInformation("{Message}", message)).SignFile(
                    plan.InputPath, outputPath, plan.Certificate.Certificate, new SignatureApplicationOptions
                    {
                        FieldName = plan.Field,
                        SignerName = plan.Certificate.Name,
                        Reason = plan.Reason,
                        Location = plan.Location,
                        LockDocument = plan.LocksDocument,
                        SigningTime = time,
                        AdditionalCertificates = plan.Certificate.Issuers,
                        Place = place,
                        DrawBox = (document, width, height) => box?.Draw(document, width, height),
                    }, plan.Answers);
                using var signed = PdfDocument.Open(outputPath);
                return SigningRules.For(signed).Signers;
            });

            _logger.LogInformation("Signed {Input} to {Output}", plan.InputPath, outputPath);
            // Edits left on screen would raise the question about unsaved changes, so opening waits for a click.
            var opens = !_fileState.HasUnsavedChanges;
            _toastService.ShowSuccess(
                signedBy.Count > 1 ? $"{SignatureText.SignedBy(signedBy)}. The last signature covers the whole file" : "Document signed",
                $"Signed copy written to {Path.GetFileName(outputPath)}",
                opens ? null : ToastService.ToastAction.Open(outputPath, _host.OpenSavedFileAsync));
            if (opens)
                await _host.OpenSavedFileAsync(outputPath);
        }
        catch (CannotAppendException ex)
        {
            // Rewriting the file would break the signatures in it, so there is nothing else to offer.
            _logger.LogWarning(ex, "Could not add a signature to {Input}", plan.InputPath);
            _toastService.ShowError("Excise can't add a signature to this file without rewriting it", ex.Message);
        }
    }

    /// <summary>
    /// Everything that can stop a signature, asked before the certificate is (#2560). Returns the field
    /// to sign, the unsaved answers to add with the signature, who signed before, and how many other
    /// signature boxes are empty; null when the user was told why not.
    /// </summary>
    private async Task<(string Field, FormAnswers? Answers, IReadOnlyList<string> Signers, int EmptyBoxesLeft)?> ReadyToSignAsync(string? fieldName)
    {
        if (_fileState.PendingRedactionsCount > 0 || _fileState.AppliedRedactionsCount > 0)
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
            var path = _host.WorkingFilePath;
            (rules, isBroken) = await Task.Run(() => _signatureWorkflowService.CheckBeforeSigning(path));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the signatures of {Input}", _host.WorkingFilePath);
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
        if (_fileState.HasUnsavedChanges)
        {
            if (rules.Signers.Count == 0)
            {
                const string message = "A certificate signature covers the saved file. Without saving, your changes are not in the signed copy.";
                var decision = _fileState.SaveRoute == SaveRoute.AskToReplaceOriginal
                    ? await _dialogService.AskToSaveOriginalAsync("Unsaved Changes", message) // #2614
                    : await _dialogService.ShowUnsavedChangesAsync("Unsaved Changes", message, "Save and Continue");
                switch (decision)
                {
                    case UnsavedChangesDecision.Save:
                    case UnsavedChangesDecision.ReplaceOriginal:
                    case UnsavedChangesDecision.SaveCopy:
                        await _host.SaveFileAsync(decision switch
                        {
                            UnsavedChangesDecision.ReplaceOriginal => SaveOverOriginalDecision.Replace,
                            UnsavedChangesDecision.SaveCopy => SaveOverOriginalDecision.SaveCopy,
                            _ => null,
                        });
                        // A save that was cancelled or failed has said so. Saved under a new name, that file is signed.
                        return _fileState.HasUnsavedChanges ? null : await ReadyToSignAsync(fieldName);
                    case UnsavedChangesDecision.Discard:
                        break;
                    default:
                        return null;
                }
            }
            else
            {
                (answers, _) = _host.AnswersForSignedFile();
            }
            if (rules.Signers.Count > 0 && answers == null && !await _dialogService.ShowConfirmAsync("Unsaved Changes",
                    $"Saving these edits would break {SignatureText.SignatureOf(rules.Signers)}. Sign without them?"))
                return null;
        }

        if (isBroken)
        {
            var choice = await _dialogService.ChooseAsync("A Signature Does Not Match",
                "The file changed after it was signed, or a signature in it is damaged. Your signature would not repair that.",
                ["Show the details first", "Sign anyway"], defaultIndex: 0, "Continue");
            if (choice == 0)
                await _notice.ShowDetailsAsync();
            if (choice != 1)
                return null;
        }

        return (field, answers, rules.Signers, rules.EmptyFields.Count(name => name != field));
    }

    internal static string SuggestSignedFilename(string currentFilePath)
    {
        if (string.IsNullOrWhiteSpace(currentFilePath))
            return "document_signed.pdf";

        var name = Path.GetFileNameWithoutExtension(currentFilePath);
        var extension = Path.GetExtension(currentFilePath);
        return $"{name}_signed{(string.IsNullOrEmpty(extension) ? ".pdf" : extension)}";
    }

    /// <summary>A newly opened document gets its own one-time signed-edit warning.</summary>
    internal void ResetSignedDocumentWarning() => _hasWarnedAboutSignedDocumentThisSession = false;

    /// <summary>
    /// Why a signature keeps this field as it is, or null when it may be filled in (#2593). A signature
    /// under a lock is broken by the new answer even when it is added to the file.
    /// </summary>
    internal string? RefusalToFill(PdfField field) =>
        _documentService.HasSignatures && _documentService.GetCurrentDocument() is { } document
            ? SigningRules.For(document).RefusalToFill(field.FullName)
            : null;

    /// <summary>
    /// Ask the user to confirm before a save that would invalidate an
    /// existing digital signature (#1415). It is safe to proceed when the
    /// document isn't signed, when form answers are the only edits, because
    /// those are added to the file (#2593), when the user already confirmed
    /// once this document-session, or when they confirm now. Fail-closed like
    /// <see cref="IUserDialogService.ShowConfirmAsync"/> itself: declining
    /// blocks the save. Call it after typing on the page has been finished.
    /// </summary>
    internal async Task<(bool Proceed, FormAnswers? Answers)> ConfirmProceedIfDocumentSignedAsync()
    {
        if (!_documentService.HasSignatures)
            return (true, null);
        var (answers, reason) = _host.AnswersForSignedFile();
        if (answers != null || _hasWarnedAboutSignedDocumentThisSession)
            return (true, answers);

        var signers = SigningRules.For(_documentService.GetCurrentDocument()!).Signers;
        var confirmed = await _dialogService.ShowConfirmAsync(
            "This Document Is Signed",
            $"{reason} Saving will break {SignatureText.SignatureOf(signers)}. Save anyway?".TrimStart());
        if (confirmed)
            _hasWarnedAboutSignedDocumentThisSession = true;
        return (confirmed, null);
    }
}
