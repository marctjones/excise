using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Security;
using Excise.Core.Writing;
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
/// see <see cref="ApplySecurity"/>/<see cref="RemoveProtection"/>, which
/// write straight from the already-open (already-decrypted)
/// <see cref="Excise.Core.Document.PdfDocument"/> obtained via
/// <see cref="PdfDocumentService.GetCurrentDocument"/>.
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
    private readonly IDocumentSecurityHost _host;

    public DocumentSecurityActions(
        ILogger logger,
        PdfDocumentService documentService,
        IFilePicker filePicker,
        IUserDialogService dialogService,
        ToastService toastService,
        IDocumentSecurityHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _filePicker = filePicker;
        _dialogService = dialogService;
        _toastService = toastService;
        _host = host;
    }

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
            applyAsync: (user, owner, algorithm, permissions) =>
                ApplySecurityWithPickerAsync(user, owner, algorithm, permissions),
            removeProtectionAsync: RemoveProtectionWithPickerAsync,
            removeRestrictionsAsync: RemoveRestrictionsWithPickerAsync);
        dialogViewModel.Completed += (_, path) =>
            _toastService.ShowSuccess("Document Security", $"Saved to {Path.GetFileName(path)}");

        await _host.ShowSecurityDialogAsync(dialogViewModel);
    }

    /// <summary>
    /// Prompts for a save target, then applies password protection there.
    /// Returns the output path, or null if the user cancelled the picker.
    /// </summary>
    internal Task<string?> ApplySecurityWithPickerAsync(
        string? userPassword, string? ownerPassword, PdfEncryptionAlgorithm algorithm) =>
        ApplySecurityWithPickerAsync(userPassword, ownerPassword, algorithm, permissions: null);

    /// <summary>
    /// As above, writing <paramref name="permissions"/> as the copy's <c>/P</c> (the dialog's
    /// checkboxes, #2086); null keeps the document's own.
    /// </summary>
    internal async Task<string?> ApplySecurityWithPickerAsync(
        string? userPassword, string? ownerPassword, PdfEncryptionAlgorithm algorithm, int? permissions)
    {
        var outputPath = await PickSecuredSavePathAsync("Save Protected PDF As");
        if (outputPath == null)
            return null;

        ApplySecurity(outputPath, userPassword, ownerPassword, algorithm, permissions);
        return outputPath;
    }

    /// <summary>
    /// The save picker shared by Apply Protection and Remove Protection. These
    /// were two byte-identical blocks differing only in title before #1500
    /// step 1; the suggested name comes from
    /// <see cref="SuggestSecuredFileName"/> either way.
    /// </summary>
    private Task<string?> PickSecuredSavePathAsync(string title) =>
        _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = title,
            DefaultExtension = "pdf",
            SuggestedFileName = SuggestSecuredFileName(),
            Filters = new[] { FilePickerFilters.Pdf },
        });

    /// <summary>
    /// Confirms the (consequential, irreversible-in-the-output-file) intent
    /// to drop protection, prompts for a save target, then writes an
    /// unprotected copy. Returns the output path, or null if the user
    /// declined the confirmation or cancelled the picker.
    /// </summary>
    internal async Task<string?> RemoveProtectionWithPickerAsync()
    {
        var confirmed = await _dialogService.ShowConfirmAsync(
            "Remove Password Protection",
            "This saves an unprotected copy of the document. Anyone with the file will be able to open it " +
            "without a password. Continue?");
        if (!confirmed)
            return null;

        var outputPath = await PickSecuredSavePathAsync("Save Unprotected PDF As");
        if (outputPath == null)
            return null;

        RemoveProtection(outputPath);
        return outputPath;
    }

    /// <summary>
    /// Whether the open document needs a password to open. excise opens with the user password only
    /// (#324), so an encrypted document it opened without one has an empty user password: it is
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
            _toastService.ShowSuccess("Restrictions removed", $"Saved to {Path.GetFileName(outputPath)}");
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

        var confirmed = await _dialogService.ShowConfirmAsync("Remove Restrictions", RemoveRestrictionsMessage(document.Permissions));
        if (!confirmed)
            return null;

        var outputPath = await PickSecuredSavePathAsync("Save Unrestricted PDF As");
        if (outputPath == null)
            return null;

        RemoveRestrictions(outputPath);
        return outputPath;
    }

    /// <summary>The confirmation: what stops being enforced, and what happens to the open password.</summary>
    internal string RemoveRestrictionsMessage(PdfPermissions permissions)
    {
        var denied = DocumentRestrictions.Denied(permissions);
        var what = denied.Count == 0
            ? "This document's author set no restrictions a reader enforces."
            : $"This document's author restricted: {DocumentRestrictions.Describe(denied)}. The copy allows all of these.";
        var password = HasOpenPassword
            ? "The copy keeps this document's open password."
            : "This document opens without a password, so the copy is saved without encryption.";
        return $"{what} {password} The open document is not changed.\n\n" +
               "Only do this with documents you are entitled to print, copy and edit, such as your own. Continue?";
    }

    internal string SuggestSecuredFileName()
    {
        var documentName = _host.DocumentName;
        var baseName = string.IsNullOrWhiteSpace(documentName) ? "document" : Path.GetFileNameWithoutExtension(documentName);
        return $"{baseName}.pdf";
    }

    /// <summary>
    /// Writes the currently-open document to <paramref name="outputPath"/>
    /// encrypted with the given passwords/algorithm — including when both
    /// passwords are empty, which is a valid "encrypted, no open prompt"
    /// configuration and must NOT be treated as "remove protection".
    /// The document's own <c>/P</c> mask is carried into the new file: the
    /// dialog changes passwords, not restrictions, and the options' -4 default
    /// would otherwise silently grant everything (#1548). An unencrypted
    /// source's mask is all-allowed, so it gains no restrictions. The same
    /// holds for <c>/EncryptMetadata</c>: a source that left its metadata in
    /// the clear keeps it so, and an unencrypted source gets the default (#2085).
    /// Internal (not private) so tests can drive this directly, mirroring
    /// <c>RunMakeSearchableAsync</c>'s visibility.
    /// </summary>
    /// <param name="permissions">
    /// The copy's <c>/P</c> when the user changed the dialog's permission boxes (#2086); null keeps
    /// the document's own.
    /// </param>
    internal void ApplySecurity(
        string outputPath, string? userPassword, string? ownerPassword, PdfEncryptionAlgorithm algorithm,
        int? permissions = null)
    {
        var document = _documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException("No document loaded.");

        var options = new PdfEncryptionOptions
        {
            UserPassword = userPassword,
            OwnerPassword = ownerPassword,
            Permissions = permissions ?? document.Permissions.RawValue,
            EncryptMetadata = document.EncryptMetadata,
            Algorithm = algorithm,
        };

        document.Save(outputPath, options);
        _logger.LogInformation("Document Security: wrote protected copy to {OutputPath}", outputPath);
    }

    /// <summary>
    /// Writes the currently-open document to <paramref name="outputPath"/>
    /// with no encryption at all. With <see cref="RemoveRestrictions"/> on a document that has no
    /// open password, the only paths that drop encryption. Internal so tests can drive this directly.
    /// </summary>
    internal void RemoveProtection(string outputPath)
    {
        var document = _documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException("No document loaded.");

        document.Save(outputPath, encryptionOptions: null);
        _logger.LogInformation("Document Security: wrote unprotected copy to {OutputPath}", outputPath);
    }

    /// <summary>
    /// Writes the currently-open document to <paramref name="outputPath"/> with every permission
    /// allowed (#2086). With an open password the copy stays encrypted with that password and the
    /// source's algorithm and <c>/EncryptMetadata</c> (<see cref="PdfDocumentService.GetReEncryptionOptions"/>),
    /// and only <c>/P</c> changes. Without one it is written unencrypted, as #1548's owner decision
    /// says: an empty-password cipher whose only job was to carry <c>/P</c> protects nothing.
    /// Internal so tests can drive it directly.
    /// </summary>
    internal void RemoveRestrictions(string outputPath)
    {
        var document = _documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException("No document loaded.");

        PdfEncryptionOptions? options = null;
        if (HasOpenPassword && _documentService.GetReEncryptionOptions() is { } keep)
        {
            options = new PdfEncryptionOptions
            {
                UserPassword = keep.UserPassword,
                OwnerPassword = keep.OwnerPassword,
                Permissions = PdfPermissions.AllAllowed.RawValue,
                EncryptMetadata = keep.EncryptMetadata,
                Algorithm = keep.Algorithm,
            };
        }

        document.Save(outputPath, options);
        _logger.LogWarning(
            "Document Security: wrote a copy without the document's restrictions ({Permissions}) to {OutputPath}, {Encryption}",
            document.Permissions, outputPath, options == null ? "unencrypted" : "keeping its open password");
    }
}
