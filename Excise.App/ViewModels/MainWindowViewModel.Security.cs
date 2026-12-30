using Microsoft.Extensions.Logging;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// "Document &gt; Security..." (#641): the flow lives in <see cref="DocumentSecurityActions"/> (#2150).
/// The window-owning part (finding the main window and showing the dialog over it) stays here.
/// </summary>
internal partial class MainWindowViewModel : IDocumentSecurityHost
{
    /// <summary>Set, change or remove password protection, writing a new file.</summary>
    public DocumentSecurityActions Security { get; private set; }

    async Task IDocumentSecurityHost.ShowSecurityDialogAsync(SecurityDialogViewModel dialog)
    {
        if (!_dialogs.HasOwner)
        {
            _logger.LogWarning("Could not get main window for Document Security dialog");
            return;
        }

        await _dialogs.ShowDialogAsync(dialog);
    }
}
