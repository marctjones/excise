using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// Code-behind for the text box typed on the page (#2455). View mechanics only: put the caret
/// in the box the moment it opens, and route Escape to <see cref="FreeTextEditorViewModel.CommitCommand"/>,
/// as <see cref="StickyNotePopupView"/> does for a note.
/// </summary>
internal partial class FreeTextEditorView : UserControl
{
    public FreeTextEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext == null)
                return;

            var textBox = this.FindControl<TextBox>("FreeTextBox");
            // Deferred: the control must finish laying out under its new DataContext first.
            if (textBox != null)
                Dispatcher.UIThread.Post(() => textBox.Focus());
        };
    }

    /// <summary>Escape finishes the box and keeps what was typed (an empty box is discarded).</summary>
    private void OnFreeTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        if (DataContext is not FreeTextEditorViewModel viewModel)
            return;

        viewModel.CommitCommand.Execute().Subscribe();
        e.Handled = true;
    }
}
