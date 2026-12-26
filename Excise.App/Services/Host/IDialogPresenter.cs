using System.Threading.Tasks;

namespace Excise.App.Services.Host;

/// <summary>
/// The application's own modal windows, as view-models open them (#2150): a view-model builds
/// the dialog's view-model and hands it here; the presenter picks the view and shows it over
/// the window <see cref="IWindowHost"/> resolves. Before this, view-models constructed the
/// windows and called <c>ShowDialog(owner)</c> themselves (<see cref="IWindowHost"/>'s
/// "step 12").
/// </summary>
internal interface IDialogPresenter
{
    /// <summary>Whether there is a main window to own a dialog.</summary>
    bool HasOwner { get; }

    /// <summary>
    /// Shows the view for <paramref name="dialogViewModel"/> modally over the main window and
    /// completes when it closes; completes at once when there is no main window.
    /// </summary>
    Task ShowDialogAsync(object dialogViewModel);

    /// <summary>Shows the About window without waiting for it; nothing when there is no owner.</summary>
    void ShowAbout();

    /// <summary>Shows the keyboard-shortcut sheet; nothing when there is no owner.</summary>
    void ShowKeyboardShortcuts(Models.KeyboardShortcutSheet sheet);

    /// <summary>Shows the user guide in a window that stays open beside the main one; nothing when there is no owner.</summary>
    void ShowUserGuide(Models.UserGuide guide);

    /// <summary>Closes the invoice window if it is open. True when a window was closed (#2762).</summary>
    bool TryCloseInvoiceData();

    /// <summary>Shows the invoice data beside the main window; nothing when there is no owner (#2762).</summary>
    void ShowInvoiceData(Excise.Core.Document.FacturXReport report);
}
