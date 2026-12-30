using System.Reactive;
using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using Excise.App.Services;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// Document-permission (/P) handling for GUI actions — issues #642 and #2409.
///
/// By default excise does NOT enforce a document's /P restrictions (#2409): print, copy, export,
/// annotation, form and page commands just work, and the status bar says plainly which
/// restrictions are not being enforced. Preferences ▸ Documents ▸ Enforce document restrictions
/// (and the Document menu's per-session toggle) turns enforcement back on: user-initiated actions
/// then check the document's <see cref="Excise.Core.Document.PdfDocument.EffectivePermissions"/>
/// and refuse with a visible toast when denied. Saving never strips the file's own /P or
/// encryption either way.
///
/// The engine and the GUI's internal extraction stay permission-blind on purpose: search,
/// rendering, thumbnails, the accessibility/automation tree, and redaction keep working on a
/// copy-restricted document. Redaction is never gated — a document author's no-modify bit must
/// not prevent a user from redacting their own copy (#643).
///
/// Split out of <c>MainWindowViewModel</c> (#2150): the main view-model keeps forwarding
/// members with the same names.
/// </summary>
internal sealed class DocumentPermissionGate : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly ToastService _toastService;
    private readonly OpenDocument _document;

    public DocumentPermissionGate(
        ILogger logger, PdfDocumentService documentService, ToastService toastService, OpenDocument document)
    {
        _logger = logger;
        _documentService = documentService;
        _toastService = toastService;
        _document = document;
        ToggleEnforceDocumentRestrictionsCommand = ReactiveCommand.Create(ToggleEnforceDocumentRestrictions);
    }

    public ReactiveCommand<Unit, Unit> ToggleEnforceDocumentRestrictionsCommand { get; }

    /// <summary>
    /// Whether the open document's /P restrictions are NOT enforced (#2409). <c>true</c> by
    /// default; the inverse of <see cref="EnforceDocumentRestrictions"/>. Kept under this name for
    /// scripts (the counterpart of the CLI's <c>--ignore-permissions</c>) and page organisation.
    /// </summary>
    public bool IgnoreDocumentPermissions
    {
        get => !_enforceDocumentRestrictions;
        set => EnforceDocumentRestrictions = !value;
    }

    /// <summary>
    /// Whether gated actions refuse what the document's /P denies (#2409). Off by default: the
    /// Preferences setting and the Document menu's per-session toggle turn it on.
    /// </summary>
    public bool EnforceDocumentRestrictions
    {
        get => _enforceDocumentRestrictions;
        set
        {
            if (_enforceDocumentRestrictions == value)
                return;
            _enforceDocumentRestrictions = value;
            this.RaisePropertyChanged(nameof(IgnoreDocumentPermissions));
            this.RaisePropertyChanged(nameof(EnforceDocumentRestrictions));
            RaiseContentPermissionsChanged();
        }
    }

    /// <summary>
    /// Preferences ▸ General ▸ Enforce document restrictions (#2409), off by default. Persisted;
    /// changing it also sets this session's <see cref="EnforceDocumentRestrictions"/>. The Document
    /// menu's toggle changes only the session, never this preference.
    /// </summary>
    internal bool EnforceDocumentRestrictionsPreference
    {
        get => _enforceDocumentRestrictionsPreference;
        set
        {
            if (_enforceDocumentRestrictionsPreference == value)
                return;
            _enforceDocumentRestrictionsPreference = value;
            EnforceDocumentRestrictions = value;
        }
    }

    /// <summary>Document ▸ Enforce Document Restrictions: flip enforcement for this session, without asking (#2409).</summary>
    private void ToggleEnforceDocumentRestrictions()
    {
        EnforceDocumentRestrictions = !EnforceDocumentRestrictions;
        _logger.LogInformation("Document restrictions {State} for this session",
            EnforceDocumentRestrictions ? "enforced" : "not enforced");
    }

    /// <summary>
    /// Whether the document's /P flags allow copying or extracting content (bit 5), or the scripting
    /// override is set. The right-click menu's Copy and Export This Page follow it (#1816), with
    /// <see cref="CopyDisabledReason"/> as the tooltip; the menu-bar twins still explain by toast.
    /// </summary>
    public bool CanCopyContent => CurrentDocumentPermissions.Allows(DocumentAction.Extract) || IgnoreDocumentPermissions;

    /// <summary>Why copying is unavailable, or null when it is available.</summary>
    public string? CopyDisabledReason => CanCopyContent ? null
        : UiText.Format(Strings.ThisDocumentsSecuritySettingsDoNot, DocumentAction.Extract.Requirement());

    /// <summary>Whether /P allows adding or modifying annotations (bit 6), or the override is set (#1816).</summary>
    public bool CanAnnotateContent => CurrentDocumentPermissions.Allows(DocumentAction.Annotate) || IgnoreDocumentPermissions;

    /// <summary>Why annotating is unavailable, or null when it is available.</summary>
    public string? AnnotateDisabledReason => CanAnnotateContent ? null
        : UiText.Format(Strings.ThisDocumentsSecuritySettingsDoNot, DocumentAction.Annotate.Requirement());

    /// <summary>
    /// What the open document restricts (#2086), as the status bar's lock lists it: empty when it
    /// restricts nothing or no document is open.
    /// </summary>
    public IReadOnlyList<string> DocumentRestrictionList => DocumentRestrictions.Denied(CurrentDocumentPermissions);

    /// <summary>Whether the status bar shows the lock: the open document restricts something.</summary>
    public bool HasDocumentRestrictions => DocumentRestrictionList.Count > 0;

    /// <summary>
    /// The status-bar notice (#2409): "Not enforced: printing, copying" while restrictions are not
    /// enforced, "Restricted: printing, copying" while they are. At most two restrictions are named;
    /// the rest are counted, and the tooltip lists every one.
    /// </summary>
    public string DocumentRestrictionsLabel
    {
        get
        {
            var prefix = EnforceDocumentRestrictions ? Strings.Restricted : Strings.NotEnforced;
            var names = DocumentRestrictions.DeniedShort(CurrentDocumentPermissions);
            if (names.Count == 0)
                return prefix;
            var shown = string.Join(", ", System.Linq.Enumerable.Take(names, 2));
            return names.Count > 2 ? $"{prefix}: {shown} +{names.Count - 2}" : $"{prefix}: {shown}";
        }
    }

    /// <summary>The notice's tooltip and accessible help: each restriction, then what excise does about it.</summary>
    public string? DocumentRestrictionsToolTip
    {
        get
        {
            var denied = DocumentRestrictionList;
            if (denied.Count == 0)
                return null;
            var lines = new List<string>(denied.Count + 3)
            {
                EnforceDocumentRestrictions
                    ? Strings.ThisDocumentsAuthorRestricted
                    : Strings.ThisDocumentsAuthorRestrictedTheseAnd,
            };
            foreach (var item in denied)
                lines.Add("• " + char.ToUpperInvariant(item[0]) + item[1..]);
            lines.Add(EnforceDocumentRestrictions
                ? Strings.TurnOffDocumentEnforceDocumentRestrictions
                : Strings.SavingKeepsTheRestrictionsInThe);
            return string.Join(Environment.NewLine, lines);
        }
    }

    /// <summary>
    /// Whether Document &gt; Remove Restrictions… is enabled (#2086): the open document is encrypted
    /// and its own <c>/P</c> restricts something.
    /// </summary>
    public bool CanRemoveRestrictions =>
        (_documentService.GetCurrentDocument() ?? _document.Pdf) is { IsEncrypted: true } document
        && DocumentRestrictions.Restricts(document.Permissions);

    internal void RaiseContentPermissionsChanged()
    {
        this.RaisePropertyChanged(nameof(CanCopyContent));
        this.RaisePropertyChanged(nameof(CopyDisabledReason));
        this.RaisePropertyChanged(nameof(CanAnnotateContent));
        this.RaisePropertyChanged(nameof(AnnotateDisabledReason));
        this.RaisePropertyChanged(nameof(DocumentRestrictionList));
        this.RaisePropertyChanged(nameof(HasDocumentRestrictions));
        this.RaisePropertyChanged(nameof(DocumentRestrictionsLabel));
        this.RaisePropertyChanged(nameof(DocumentRestrictionsToolTip));
        this.RaisePropertyChanged(nameof(CanRemoveRestrictions));
    }

    /// <summary>Whether an entry in an XFA form is still being worked out (#2754).</summary>
    internal Func<bool>? IsFormBusy { get; set; }

    private bool _enforceDocumentRestrictions;
    private bool _enforceDocumentRestrictionsPreference;

    /// <summary>
    /// The permissions in force for the currently loaded document
    /// (all-allowed when no document is loaded or it is unencrypted).
    /// </summary>
    internal PdfPermissions CurrentDocumentPermissions =>
        (_documentService.GetCurrentDocument() ?? _document.Pdf)?.EffectivePermissions
        ?? PdfPermissions.AllAllowed;

    /// <summary>
    /// Gate a user-initiated action on the document's /P permissions.
    /// Returns true when the action may proceed (allowed, no document, or
    /// restrictions not enforced, the default). Returns false after
    /// showing a warning toast — blocked actions must be visible, never a
    /// silent no-op.
    /// </summary>
    /// <param name="action">Which permission the action needs.</param>
    /// <param name="actionDescription">Toast phrasing, e.g. "Copying text".</param>
    internal bool EnsureDocumentPermission(DocumentAction action, string actionDescription)
    {
        // An entry in an XFA form that is still being worked out needs the pages as they were (#2754).
        if (action == DocumentAction.AssembleDocument && IsFormBusy?.Invoke() == true)
        {
            _toastService.ShowInfo(Strings.TheFormIsStillBeingUpdated, UiText.Format(Strings.HasToWaitForThatTry, actionDescription));
            return false;
        }

        var permissions = CurrentDocumentPermissions;
        if (permissions.Allows(action))
            return true;

        if (!EnforceDocumentRestrictions)
        {
            _logger.LogInformation(
                "Document restrictions not enforced ({Permissions}): {Action} proceeds",
                permissions, actionDescription);
            return true;
        }

        _logger.LogWarning(
            "Blocked by document permissions ({Permissions}): {Action}", permissions, actionDescription);
        _toastService.ShowWarning(
            Strings.BlockedByDocumentPermissions,
            UiText.Format(Strings.IsNotAllowedThisDocumentsSecurity, actionDescription, action.Requirement()));
        return false;
    }
}
