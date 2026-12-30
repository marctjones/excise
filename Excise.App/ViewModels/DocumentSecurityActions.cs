using ReactiveUI;
using System.Reactive;
using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Core.Writing;
using Excise.Objects.Encryption;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// "Document &gt; Security..." GUI wiring (#641): set, change, or remove
/// password protection on the currently-open document, on top of the
/// already-landed encryption writer (<see cref="PdfEncryptionOptions"/> +
/// <see cref="PdfDocumentWriter"/> — #639/#640). Mirrors
/// <c>MainWindowViewModel.Searchable.cs</c>'s shape: this partial is only
/// the View → ViewModel → engine orchestration.
///
/// Deliberately writes to a NEW file the user picks (Save-As semantics),
/// rather than mutating the live in-memory document and deferring to the
/// app's normal Save command. Since #643 the normal save path *preserves*
/// the source's existing protection (<see cref="PdfDocumentService.SaveDocument"/>
/// re-encrypts via <see cref="PdfDocumentService.GetReEncryptionOptions"/>);
/// this dialog remains the one place that *changes* it — sets, replaces, or
/// removes protection — and Save-As keeps that intent separate from the
/// shared save path. It mirrors the established pattern for operations that
/// produce a new PDF from the current in-memory state (see
/// <c>CombineDocumentsAsync</c>/<c>SplitDocumentAsync</c>), needs no
/// live-document swap, and needs no "reload with the new password" step —
/// the new file is written from a private, decrypted copy of the open document
/// (<see cref="PickAndWriteAsync"/>).
///
/// Split out of <c>MainWindowViewModel</c> (#2150): the window's view-model keeps
/// forwarding members, and this class reaches it only through
/// <see cref="IDocumentSecurityHost"/> (the document name, and showing the dialog window).
/// </summary>
internal sealed class DocumentSecurityActions
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly IFilePicker _filePicker;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly OutgoingCopyActions _outgoing;
    private readonly IDocumentSecurityHost _host;

    public DocumentSecurityActions(
        ILogger logger,
        PdfDocumentService documentService,
        IFilePicker filePicker,
        IUserDialogService dialogService,
        ToastService toastService,
        OutgoingCopyActions outgoing,
        IDocumentSecurityHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _filePicker = filePicker;
        _dialogService = dialogService;
        _toastService = toastService;
        _outgoing = outgoing;
        _host = host;
        SecurityCommand = ReactiveCommand.CreateFromTask(ShowSecurityDialogAsync);
        SecurityCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "SecurityCommand threw exception"));
        RemoveRestrictionsCommand = ReactiveCommand.CreateFromTask(RemoveRestrictionsFromMenuAsync);
        RemoveRestrictionsCommand.ThrownExceptions.Subscribe(ex =>
        {
            _logger.LogError(ex, "RemoveRestrictionsCommand threw exception");
            _toastService.ShowError(Strings.CouldNotRemoveRestrictions, ex.Message);
        });
    }

    public ReactiveCommand<Unit, Unit> SecurityCommand { get; }

    /// <summary>#2086: Document &gt; Remove Restrictions… — save a copy with every permission allowed.</summary>
    public ReactiveCommand<Unit, Unit> RemoveRestrictionsCommand { get; }

    internal async Task ShowSecurityDialogAsync()
    {
        if (!_documentService.IsDocumentLoaded)
        {
            // #1623: no dialog. Document ▸ Security… is IsEnabled-bound to
            // IsDocumentLoaded, the SAME condition as this guard, so the
            // message could never reach a user — the disabled menu item and its
            // tooltip are the whole UX. The guard stays: this method is also
            // reachable from scripting, where an early return is the right
            // answer and a modal dialog would not be.
            _logger.LogWarning("Document Security requested with no document loaded");
            return;
        }

        var isEncrypted = _documentService.IsEncrypted;
        var document = _documentService.GetCurrentDocument();
        using var dialogViewModel = new SecurityDialogViewModel(
            isEncrypted,
            hasOpenPassword: HasOpenPassword,
            documentPermissions: document?.Permissions ?? PdfPermissions.AllAllowed,
            verifyCurrentPassword: _documentService.VerifyPassword,
            applyAsync: ApplySecurityWithPickerAsync,
            removeProtectionAsync: RemoveProtectionWithPickerAsync,
            removeRestrictionsAsync: RemoveRestrictionsWithPickerAsync);
        string? savedPath = null;
        dialogViewModel.Completed += (_, path) => savedPath = path;

        // The dialog stays open with its result, over the window: the message waits until its
        // Open button can be pressed.
        await _host.ShowSecurityDialogAsync(dialogViewModel);
        if (savedPath != null)
            ShowSaved(Strings.DocumentSecurity, savedPath);
    }

    private void ShowSaved(string title, string path) =>
        _toastService.ShowSuccess(title, UiText.Format(Strings.SavedTo, Path.GetFileName(path)),
            ToastService.ToastAction.Open(path, _host.OpenSavedFileAsync));

    /// <summary>
    /// Prompts for a save target, then writes a protected copy there with
    /// <paramref name="permissions"/> as its <c>/P</c> (the dialog's checkboxes, #2086). Always
    /// AES-256 (#2461); <c>excise encrypt --algorithm</c> writes AES-128 for older readers.
    /// Returns the output path, or null if the user cancelled the picker.
    /// </summary>
    internal async Task<string?> ApplySecurityWithPickerAsync(
        string? userPassword, string? ownerPassword, int permissions)
    {
        return await PickAndWriteAsync(Strings.SaveProtectedPDFAs, "_protected", document =>
            Protection(document, userPassword, ownerPassword, PdfEncryptionAlgorithm.Aes256, permissions));
    }

    /// <summary>
    /// Ask about marked areas, then for a save target, then write the new file beside the window from a
    /// private copy that includes typed text (#2565, #2895). Returns the path, or null when nothing was written.
    /// </summary>
    /// <param name="protection">The new file's protection, from the open document; null for none at all.</param>
    private async Task<string?> PickAndWriteAsync(
        string title, string suffix, Func<PdfDocument, PdfEncryptionOptions>? protection)
    {
        var marked = await _outgoing.AskAsync();
        if (marked == MarkedAreasDecision.Cancel)
            return null;

        var outputPath = await PickSecuredSavePathAsync(title, suffix);
        if (outputPath == null)
            return null;

        // Always a copy: the open document can be edited while the file is written.
        using var copy = await _outgoing.PrepareAsync(marked, alwaysCopy: true);
        if (copy == null)
            return null;
        var encryption = protection?.Invoke(copy.Original);
        await _outgoing.WriteAsync(() => copy.Document.Save(outputPath, encryption));
        _logger.LogInformation("Document Security: wrote {Kind} copy to {OutputPath}",
            encryption == null ? "an unencrypted" : "a protected", outputPath);
        await _outgoing.ReportAsync(copy, outputPath);
        return outputPath;
    }

    /// <summary>
    /// The save picker shared by Apply Protection, Remove Protection and Remove Restrictions. The
    /// suggested name is the document's with <paramref name="suffix"/>, not its own (#2565).
    /// </summary>
    private Task<string?> PickSecuredSavePathAsync(string title, string suffix) =>
        _outgoing.PickNewFileAsync(() => _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = title,
            DefaultExtension = "pdf",
            SuggestedFileName = SuggestSecuredFileName(suffix),
            Filters = new[] { FilePickerFilters.Pdf },
        }));

    /// <summary>
    /// Confirms the (consequential, irreversible-in-the-output-file) intent
    /// to drop protection, prompts for a save target, then writes an
    /// unprotected copy. Returns the output path, or null if the user
    /// declined the confirmation or cancelled the picker.
    /// </summary>
    internal async Task<string?> RemoveProtectionWithPickerAsync()
    {
        var confirmed = await _dialogService.ShowConfirmAsync(
            Strings.RemovePasswordProtection,
            Strings.ThisSavesAnUnprotectedCopyOf);
        if (!confirmed)
            return null;

        return await PickAndWriteAsync(Strings.SaveUnprotectedPDFAs, "_unprotected", protection: null);
    }

    /// <summary>
    /// Whether the open document needs a password to open. The empty password is
    /// tried first, so an encrypted document that opened without one has an empty user password: it is
    /// protected, if at all, only by an owner password.
    /// </summary>
    internal bool HasOpenPassword =>
        _documentService.IsEncrypted && !string.IsNullOrEmpty(_documentService.CurrentUserPassword);

    /// <summary>
    /// Whether Document &gt; Remove Restrictions… has anything to do: the open document is encrypted
    /// and its <c>/P</c> denies something a user would notice (#2086).
    /// </summary>
    internal bool CanRemoveRestrictions =>
        _documentService.GetCurrentDocument() is { IsEncrypted: true } document
        && DocumentRestrictions.Restricts(document.Permissions);

    /// <summary>
    /// Document &gt; Remove Restrictions… (#2086, the owner decision on #1548): confirm, pick a target,
    /// and write a copy with every permission allowed. No password is asked for: <c>/P</c> is honoured
    /// by readers, not enforced by the cipher, so a copy without it needs no owner password.
    /// </summary>
    internal async Task RemoveRestrictionsFromMenuAsync()
    {
        if (!CanRemoveRestrictions)
        {
            // The menu item is IsEnabled-bound to the same condition; scripting can still get here.
            _logger.LogWarning("Remove Restrictions requested on a document that restricts nothing");
            return;
        }

        var outputPath = await RemoveRestrictionsWithPickerAsync();
        if (outputPath != null)
            ShowSaved(Strings.RestrictionsRemoved, outputPath);
    }

    /// <summary>
    /// Confirms, naming what will no longer be enforced, then prompts for a save target and writes
    /// the unrestricted copy. Returns the output path, or null if the user declined or cancelled.
    /// The Security dialog runs this for an encrypted document without an open password.
    /// </summary>
    internal async Task<string?> RemoveRestrictionsWithPickerAsync()
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null || !document.IsEncrypted)
            return null;

        var confirmed = await _dialogService.ShowConfirmAsync(Strings.RemoveRestrictions2, RemoveRestrictionsMessage(document.Permissions));
        if (!confirmed)
            return null;

        // Marc decided on 2026-12-18 that the copy drops the open password too; the document is open, so
        // that password was already given.
        return await PickAndWriteAsync(Strings.SaveUnrestrictedPDFAs, "_unrestricted", protection: null);
    }

    /// <summary>The confirmation: what stops being enforced, and that the copy has no password.</summary>
    internal string RemoveRestrictionsMessage(PdfPermissions permissions)
    {
        var denied = DocumentRestrictions.Denied(permissions);
        var what = denied.Count == 0
            ? Strings.ThisDocumentsAuthorSetNoRestrictions
            : UiText.Format(Strings.ThisDocumentsAuthorRestrictedTheCopy, DocumentRestrictions.Describe(denied));
        var password = HasOpenPassword
            ? Strings.TheCopyHasNoPasswordAnd
            : Strings.TheCopyHasNoPasswordAndNoEncryption;
        return UiText.Format(Strings.TheOpenDocumentIsNotChangedOnlyDo, what, password);
    }

    internal string SuggestSecuredFileName(string suffix)
    {
        var documentName = _host.DocumentName;
        var baseName = string.IsNullOrWhiteSpace(documentName) ? "document" : Path.GetFileNameWithoutExtension(documentName);
        return $"{baseName}{suffix}.pdf";
    }

    /// <summary>
    /// The protection of a new file with the given passwords and algorithm — including when both
    /// passwords are empty, which is a valid "encrypted, no open prompt"
    /// configuration and must NOT be treated as "remove protection".
    /// The document's own <c>/P</c> mask is carried into the new file: the
    /// dialog changes passwords, not restrictions, and the options' -4 default
    /// would otherwise silently grant everything (#1548). An unencrypted
    /// source's mask is all-allowed, so it gains no restrictions. The same
    /// holds for <c>/EncryptMetadata</c>: a source that left its metadata in
    /// the clear keeps it so, and an unencrypted source gets the default (#2085).
    /// Internal (not private) so tests can check it for every algorithm.
    /// </summary>
    /// <param name="document">The open document: a private copy has no protection to carry over.</param>
    /// <param name="permissions">
    /// The copy's <c>/P</c> when the user changed the dialog's permission boxes (#2086); null keeps
    /// the document's own.
    /// </param>
    internal static PdfEncryptionOptions Protection(
        PdfDocument document, string? userPassword, string? ownerPassword, PdfEncryptionAlgorithm algorithm,
        int? permissions = null) => new()
        {
            UserPassword = userPassword,
            OwnerPassword = ownerPassword,
            Permissions = permissions ?? document.Permissions.RawValue,
            EncryptMetadata = document.EncryptMetadata,
            Algorithm = algorithm,
        };
}
