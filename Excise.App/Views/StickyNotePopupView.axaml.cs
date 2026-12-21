using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// Code-behind for the interactive post-it card (#1788, reworked to a real
/// post-it look by #1794). Two things beyond <c>InitializeComponent</c>, both
/// view mechanics rather than business logic:
/// <list type="bullet">
/// <item>Give the text box focus the moment a note's card opens — a real
/// user always wants to start typing immediately on placement/reopen.</item>
/// <item>Route Escape to the already-existing <see cref="StickyNotePopupViewModel.CommitCommand"/>
/// — the same "handle the key in code-behind, route to a command" pattern
/// <c>MainWindow.OnSearchTextBoxKeyDown</c> already uses, rather than a
/// declarative <c>KeyBinding</c> (either is legitimate; this one matches the
/// existing precedent).</item>
/// </list>
/// </summary>
internal partial class StickyNotePopupView : UserControl
{
    public StickyNotePopupView()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnCardPointerPressed, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (DataContext == null)
                return;
            // #2455: a card opened by hover is for reading; it takes focus only when clicked.
            if (DataContext is StickyNotePopupViewModel { OpenedByHover: true })
                return;

            var textBox = this.FindControl<TextBox>("NoteTextBox");
            if (textBox == null)
                return;

            // Deferred: the control must finish laying out under its new
            // DataContext before Focus()/SelectAll() land on real elements.
            Dispatcher.UIThread.Post(() =>
            {
                textBox.Focus();
                textBox.SelectAll();
            });
        };
    }

    /// <summary>The pointer over the card keeps a card opened by hover open (#2455).</summary>
    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        (DataContext as StickyNotePopupViewModel)?.SetPointerOverCard(true);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        (DataContext as StickyNotePopupViewModel)?.SetPointerOverCard(false);
    }

    /// <summary>Clicking into a card opened by hover keeps it open, for editing (#2455). Tunnel: the text box handles the press itself.</summary>
    private void OnCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is StickyNotePopupViewModel viewModel)
            viewModel.OpenedByHover = false;
    }

    /// <summary>Escape commits and collapses the card (#1794) — the keyboard-only out that replaced the old "Done" button.</summary>
    private void OnNoteTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        if (DataContext is not StickyNotePopupViewModel viewModel)
            return;

        viewModel.CommitCommand.Execute().Subscribe();
        e.Handled = true;
    }
}
