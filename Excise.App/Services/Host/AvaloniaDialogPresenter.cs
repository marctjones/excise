using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Excise.App.ViewModels;
using Excise.App.Views;
using FluentAvalonia.UI.Controls;

namespace Excise.App.Services.Host;

/// <summary>The production <see cref="IDialogPresenter"/>: Avalonia windows over the host's main window.</summary>
internal sealed class AvaloniaDialogPresenter : IDialogPresenter
{
    private readonly IWindowHost _windowHost;

    internal AvaloniaDialogPresenter(IWindowHost windowHost)
    {
        _windowHost = windowHost ?? throw new ArgumentNullException(nameof(windowHost));
    }

    /// <summary>
    /// Seam for #816: the real path calls <c>FAContentDialog.ShowAsync()</c>, which is not a
    /// <see cref="Window"/> (it renders into an overlay layer rather than
    /// <c>Window.OwnedWindows</c>) and awaits until the user dismisses it. A headless test cannot
    /// observe or close it without driving overlay internals, so a test sets this to inspect
    /// the constructed dialog instead of presenting it. Defaults to the real show.
    /// </summary>
    internal Action<FAContentDialog> KeyboardShortcutsDialogRequested { get; set; } =
        dialog => _ = dialog.ShowAsync();

    /// <inheritdoc />
    public bool HasOwner => _windowHost.MainWindow != null;

    /// <inheritdoc />
    public Task ShowDialogAsync(object dialogViewModel)
    {
        ArgumentNullException.ThrowIfNull(dialogViewModel);
        var owner = _windowHost.MainWindow;
        if (owner == null)
            return Task.CompletedTask;

        Window view = dialogViewModel switch
        {
            SecurityDialogViewModel => new SecurityDialog(),
            ReduceFileSizeDialogViewModel => new ReduceFileSizeDialog(),
            ApplyRedactionsDialogViewModel => new ApplyRedactionsDialog(),
            BatesNumberingDialogViewModel => new BatesNumberingDialog(),
            InsertPagesDialogViewModel => new InsertPagesDialog(),
            CropPagesDialogViewModel => new CropPagesDialog(),
            SplitDocumentDialogViewModel => new SplitDocumentDialog(),
            CombineDocumentsDialogViewModel => new CombineDocumentsDialog(),
            DocumentPropertiesDialogViewModel => new DocumentPropertiesDialog(),
            PreferencesViewModel => new PreferencesWindow(),
            _ => throw new ArgumentException(
                $"No dialog view for {dialogViewModel.GetType().Name}", nameof(dialogViewModel)),
        };
        view.DataContext = dialogViewModel;
        return view.ShowOwnedDialog(owner);
    }

    /// <inheritdoc />
    public void ShowAbout()
    {
        var owner = _windowHost.MainWindow;
        if (owner == null)
            return;

        // Modal so it acts like a standard "About…" dialog; the command does not wait for it.
        _ = new AboutWindow().ShowOwnedDialog(owner);
    }

    /// <inheritdoc />
    public void ShowKeyboardShortcuts(Models.KeyboardShortcutSheet sheet)
    {
        if (_windowHost.MainWindow == null)
            return;

        KeyboardShortcutsDialogRequested(new FAContentDialog
        {
            Title = "Keyboard Shortcuts",
            Content = new Views.KeyboardShortcutsView { DataContext = sheet },
            CloseButtonText = "Close",
            DefaultButton = FAContentDialogButton.Close,
        });
    }
}
