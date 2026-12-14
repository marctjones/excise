using Microsoft.Extensions.Logging;
using Excise.Core.Security;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// "Document &gt; Security..." (#641) on the main view-model: the flow lives in
/// <see cref="DocumentSecurityActions"/> (#2150). These members forward to it under their
/// original names, so the command wiring and tests are unchanged; the window-owning part
/// (finding the main window and showing the dialog over it) stays here.
/// </summary>
internal partial class MainWindowViewModel : IDocumentSecurityHost
{
    /// <summary>Set, change or remove password protection, writing a new file.</summary>
    internal DocumentSecurityActions Security { get; }

    private Task ShowSecurityDialogAsync() => Security.ShowSecurityDialogAsync();

    /// <inheritdoc cref="DocumentSecurityActions.ApplySecurity"/>
    internal void ApplySecurity(string outputPath, string? userPassword, string? ownerPassword, PdfEncryptionAlgorithm algorithm) =>
        Security.ApplySecurity(outputPath, userPassword, ownerPassword, algorithm);

    /// <inheritdoc cref="DocumentSecurityActions.RemoveProtection"/>
    internal void RemoveProtection(string outputPath) => Security.RemoveProtection(outputPath);

    async Task IDocumentSecurityHost.ShowSecurityDialogAsync(SecurityDialogViewModel dialog)
    {
        var owner = GetMainWindow();
        if (owner == null)
        {
            _logger.LogWarning("Could not get main window for Document Security dialog");
            return;
        }

        var window = new Views.SecurityDialog
        {
            DataContext = dialog,
        };

        await window.ShowDialog(owner);
    }
}
