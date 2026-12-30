namespace Excise.App.ViewModels;

/// <summary>
/// Document-permission (/P) enforcement (#642): the gate lives in <see cref="DocumentPermissionGate"/>
/// (#2150), which the views, the macOS menu and scripts use directly.
/// </summary>
internal partial class MainWindowViewModel
{
    /// <summary>The /P gate.</summary>
    public DocumentPermissionGate Permissions { get; private set; }

    bool IPageOrganizationHost.IgnoreDocumentPermissions => Permissions.IgnoreDocumentPermissions;
}
