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

        IShownDialog? dialog = null;
        void Close(object? sender, EventArgs e) => dialog?.Close();
        switch (dialogViewModel)
        {
            case DocumentPropertiesDialogViewModel properties:
                dialog = surface.CreateDialog("Document Properties", new DocumentPropertiesPanel { DataContext = properties });
                properties.CloseRequested += Close;
                break;
            case SignaturesDialogViewModel signatures:
                dialog = surface.CreateDialog("Signatures", new SignaturesPanel { DataContext = signatures });
                signatures.CloseRequested += Close;
                break;
            case NewSignatureDialogViewModel made:
                dialog = surface.CreateDialog(made.Title, new NewSignaturePanel { DataContext = made });
                made.CloseRequested += Close;
                break;
            default:
                NotAvailable();
                return;
        }
        await dialog.ShowAsync<object?>();
    }

    /// <inheritdoc />
    public void ShowAbout() => NotAvailable();

    /// <inheritdoc />
    public void ShowKeyboardShortcuts(KeyboardShortcutSheet sheet) => NotAvailable();

    /// <inheritdoc />
    public void ShowUserGuide(UserGuide guide) => NotAvailable();

    /// <inheritdoc />
    public bool TryCloseInvoiceData() => false;

    /// <inheritdoc />
    public void ShowInvoiceData(Excise.Core.Document.FacturXReport report) => NotAvailable();

    private void NotAvailable() => toasts.ShowInfo("Not available on this device yet");
}
