using System;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>
/// The app's own dialogs as panels over the page (#2678). A dialog without a panel yet says so
/// and ends as if cancelled: a keyboard shortcut can still ask for one the screen does not offer.
/// </summary>
internal sealed class PanelDialogPresenter(IWindowHost host, ToastService toasts) : IDialogPresenter
{
    /// <inheritdoc />
    public bool HasOwner => host.DialogSurface != null;

    /// <inheritdoc />
    public async Task ShowDialogAsync(object dialogViewModel)
    {
        ArgumentNullException.ThrowIfNull(dialogViewModel);
        if (host.DialogSurface is not { } surface)
            return;

        if (dialogViewModel is not DocumentPropertiesDialogViewModel properties)
        {
            NotAvailable();
            return;
        }

        var dialog = surface.CreateDialog(
            "Document Properties", new DocumentPropertiesPanel { DataContext = properties });
        properties.CloseRequested += (_, _) => dialog.Close();
        await dialog.ShowAsync<object?>();
    }

    /// <inheritdoc />
    public void ShowAbout() => NotAvailable();

    /// <inheritdoc />
    public void ShowKeyboardShortcuts(KeyboardShortcutSheet sheet) => NotAvailable();

    /// <inheritdoc />
    public void ShowUserGuide(UserGuide guide) => NotAvailable();

    private void NotAvailable() => toasts.ShowInfo("Not available on this device yet");
}
