using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using Excise.App.Services;
using Excise.Core.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// Document-permission (/P) enforcement for GUI actions — issue #642.
///
/// excise enforces ISO 32000-2 Table 22 permissions at the ACTION layer:
/// user-initiated copy, export, edit, form and annotation commands check
/// the document's <see cref="Excise.Core.Document.PdfDocument.EffectivePermissions"/>
/// and refuse with a visible toast when denied. The engine and the GUI's
/// internal extraction stay permission-blind on purpose: search, rendering,
/// thumbnails, the accessibility/automation tree, and redaction all keep
/// working on a copy-restricted document (the /P bit 10 accessibility
/// carve-out, and basic layering sense). Redaction is deliberately NOT
/// gated — it is excise's core security purpose, and a document author's
/// no-modify bit must not prevent a user from redacting their own copy
/// (the redact-encrypted-docs flow itself is #643).
///
/// Permissions bind user-password opens only; the owner password confers
/// full permissions. excise cannot yet verify owner passwords (#324), so
/// every open today is user-level and restricted documents stay restricted
/// in the GUI unless a script sets <see cref="IgnoreDocumentPermissions"/>
/// (the scripting counterpart of the CLI's <c>--ignore-permissions</c>).
///
/// Split out of <c>MainWindowViewModel</c> (#2150): the main view-model keeps forwarding
/// members with the same names, and this class reaches it only through
/// <see cref="IDocumentPermissionHost"/>.
/// </summary>
internal sealed class DocumentPermissionGate : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly ToastService _toastService;
    private readonly IDocumentPermissionHost _host;

    public DocumentPermissionGate(
        ILogger logger, PdfDocumentService documentService, ToastService toastService, IDocumentPermissionHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _toastService = toastService;
        _host = host;
    }

    /// <summary>
    /// Scripting/automation override for document /P permission enforcement
    /// — the counterpart of the CLI's <c>--ignore-permissions</c> flag
    /// (#642). Default <c>false</c>. When set (from a Roslyn script), gated
    /// actions proceed despite the document's restrictions; each override
    /// is logged. Intended for legitimate use by the document owner, who
    /// may only hold the user password because owner-password verification
    /// is not yet supported (#324).
    /// </summary>
    public bool IgnoreDocumentPermissions
    {
        get => _ignoreDocumentPermissions;
        set
        {
            if (_ignoreDocumentPermissions == value)
                return;
            _ignoreDocumentPermissions = value;
            this.RaisePropertyChanged(nameof(IgnoreDocumentPermissions));
            // Print… is the one command whose enablement follows /P (#1545).
            _host.RaisePrintPermissionChanged();
            RaiseContentPermissionsChanged();
        }
    }

    /// <summary>
    /// Whether the document's /P flags allow copying or extracting content (bit 5), or the scripting
    /// override is set. The right-click menu's Copy and Export This Page follow it (#1816), with
    /// <see cref="CopyDisabledReason"/> as the tooltip; the menu-bar twins still explain by toast.
    /// </summary>
    public bool CanCopyContent => CurrentDocumentPermissions.Allows(DocumentAction.Extract) || IgnoreDocumentPermissions;

    /// <summary>Why copying is unavailable, or null when it is available.</summary>
    public string? CopyDisabledReason => CanCopyContent ? null
        : $"This document's security settings do not grant {DocumentAction.Extract.Requirement()}.";

    /// <summary>Whether /P allows adding or modifying annotations (bit 6), or the override is set (#1816).</summary>
    public bool CanAnnotateContent => CurrentDocumentPermissions.Allows(DocumentAction.Annotate) || IgnoreDocumentPermissions;

    /// <summary>Why annotating is unavailable, or null when it is available.</summary>
    public string? AnnotateDisabledReason => CanAnnotateContent ? null
        : $"This document's security settings do not grant {DocumentAction.Annotate.Requirement()}.";

    /// <summary>
    /// What the open document restricts (#2086), as the status bar's lock lists it: empty when it
    /// restricts nothing or no document is open.
    /// </summary>
    public IReadOnlyList<string> DocumentRestrictionList => DocumentRestrictions.Denied(CurrentDocumentPermissions);

    /// <summary>Whether the status bar shows the lock: the open document restricts something.</summary>
    public bool HasDocumentRestrictions => DocumentRestrictionList.Count > 0;

    /// <summary>The lock's label: "Restricted", or "Restrictions ignored" while the override is on.</summary>
    public string DocumentRestrictionsLabel => IgnoreDocumentPermissions ? "Restrictions ignored" : "Restricted";

    /// <summary>The lock's tooltip and accessible help: each restriction, then how to lift it.</summary>
    public string? DocumentRestrictionsToolTip
    {
        get
        {
            var denied = DocumentRestrictionList;
            if (denied.Count == 0)
                return null;
            var lines = new List<string>(denied.Count + 2) { "This document's author restricted:" };
            foreach (var item in denied)
                lines.Add("• " + char.ToUpperInvariant(item[0]) + item[1..]);
            lines.Add(IgnoreDocumentPermissions
                ? "Ignore Document Restrictions is on, so excise does not enforce them."
                : "Document > Remove Restrictions... saves a copy without them.");
            return string.Join(Environment.NewLine, lines);
        }
    }

    /// <summary>
    /// Whether Document &gt; Remove Restrictions… is enabled (#2086): the open document is encrypted
    /// and its own <c>/P</c> restricts something.
    /// </summary>
    public bool CanRemoveRestrictions =>
        (_documentService.GetCurrentDocument() ?? _host.PdfCoreDocument) is { IsEncrypted: true } document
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

    private bool _ignoreDocumentPermissions;

    /// <summary>
    /// The permissions in force for the currently loaded document
    /// (all-allowed when no document is loaded or it is unencrypted).
    /// </summary>
    internal PdfPermissions CurrentDocumentPermissions =>
        (_documentService.GetCurrentDocument() ?? _host.PdfCoreDocument)?.EffectivePermissions
        ?? PdfPermissions.AllAllowed;

    /// <summary>
    /// Gate a user-initiated action on the document's /P permissions.
    /// Returns true when the action may proceed (allowed, no document, or
    /// <see cref="IgnoreDocumentPermissions"/> set). Returns false after
    /// showing a warning toast — blocked actions must be visible, never a
    /// silent no-op.
    /// </summary>
    /// <param name="action">Which permission the action needs.</param>
    /// <param name="actionDescription">Toast phrasing, e.g. "Copying text".</param>
    internal bool EnsureDocumentPermission(DocumentAction action, string actionDescription)
    {
        var permissions = CurrentDocumentPermissions;
        if (permissions.Allows(action))
            return true;

        if (IgnoreDocumentPermissions)
        {
            _logger.LogWarning(
                "Overriding document permissions ({Permissions}): {Action} proceeds because " +
                "IgnoreDocumentPermissions is set", permissions, actionDescription);
            return true;
        }

        _logger.LogWarning(
            "Blocked by document permissions ({Permissions}): {Action}", permissions, actionDescription);
        _toastService.ShowWarning(
            "Blocked by document permissions",
            $"{actionDescription} is not allowed: this document's security settings do not grant " +
            $"{action.Requirement()}. Permissions bind user-password opens; owner-password " +
            "opening is not yet supported (#324).");
        return false;
    }
}
