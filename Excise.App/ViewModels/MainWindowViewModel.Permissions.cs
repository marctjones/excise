using System.ComponentModel;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// Document-permission (/P) enforcement (#642) on the main view-model: the gate lives in
/// <see cref="DocumentPermissionGate"/> (#2150). These members forward to it under their
/// original names so bindings, the macOS menu, scripts and tests are unchanged.
/// </summary>
internal partial class MainWindowViewModel
{
    /// <summary>The /P gate. Raises the same property names as the forwarding members below.</summary>
    internal DocumentPermissionGate Permissions { get; private set; }

    /// <inheritdoc cref="DocumentPermissionGate.IgnoreDocumentPermissions"/>
    public bool IgnoreDocumentPermissions
    {
        get => Permissions.IgnoreDocumentPermissions;
        set => Permissions.IgnoreDocumentPermissions = value;
    }

    /// <inheritdoc cref="DocumentPermissionGate.EnforceDocumentRestrictions"/>
    public bool EnforceDocumentRestrictions
    {
        get => Permissions.EnforceDocumentRestrictions;
        set => Permissions.EnforceDocumentRestrictions = value;
    }

    private bool _enforceDocumentRestrictionsPreference;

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

    /// <inheritdoc cref="DocumentPermissionGate.CanCopyContent"/>
    public bool CanCopyContent => Permissions.CanCopyContent;

    /// <inheritdoc cref="DocumentPermissionGate.CopyDisabledReason"/>
    public string? CopyDisabledReason => Permissions.CopyDisabledReason;

    /// <inheritdoc cref="DocumentPermissionGate.CanAnnotateContent"/>
    public bool CanAnnotateContent => Permissions.CanAnnotateContent;

    /// <inheritdoc cref="DocumentPermissionGate.AnnotateDisabledReason"/>
    public string? AnnotateDisabledReason => Permissions.AnnotateDisabledReason;

    /// <inheritdoc cref="DocumentPermissionGate.HasDocumentRestrictions"/>
    public bool HasDocumentRestrictions => Permissions.HasDocumentRestrictions;

    /// <inheritdoc cref="DocumentPermissionGate.DocumentRestrictionsLabel"/>
    public string DocumentRestrictionsLabel => Permissions.DocumentRestrictionsLabel;

    /// <inheritdoc cref="DocumentPermissionGate.DocumentRestrictionsToolTip"/>
    public string? DocumentRestrictionsToolTip => Permissions.DocumentRestrictionsToolTip;

    /// <inheritdoc cref="DocumentPermissionGate.CanRemoveRestrictions"/>
    public bool CanRemoveRestrictions => Permissions.CanRemoveRestrictions;

    private void RaiseContentPermissionsChanged() => Permissions.RaiseContentPermissionsChanged();

    /// <inheritdoc cref="DocumentPermissionGate.CurrentDocumentPermissions"/>
    private PdfPermissions CurrentDocumentPermissions => Permissions.CurrentDocumentPermissions;

    /// <inheritdoc cref="DocumentPermissionGate.EnsureDocumentPermission"/>
    internal bool EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        Permissions.EnsureDocumentPermission(action, actionDescription);

    /// <summary>Re-raises the gate's property changes under the same names.</summary>
    private void OnPermissionsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        this.RaisePropertyChanged(e.PropertyName);
        if (e.PropertyName != nameof(DocumentPermissionGate.EnforceDocumentRestrictions))
            return;
        // Print… is the one command whose enablement follows /P (#1545).
        this.RaisePropertyChanged(nameof(CanPrint));
        this.RaisePropertyChanged(nameof(PrintDisabledReason));
        this.RaisePropertyChanged(nameof(PrintToolTip));
        this.RaisePropertyChanged(nameof(PrintToPdfToolTip));
    }
}
