using ReactiveUI;
using System;
using System.Reactive;
namespace Excise.App.ViewModels;

/// <summary>Find from the current text selection (#2456).</summary>
internal sealed class SelectionFindActions
{
    private readonly PageTextSelection _selection;
    private readonly DocumentSearchViewModel _search;

    internal SelectionFindActions(PageTextSelection selection, DocumentSearchViewModel search)
    {
        _selection = selection;
        _search = search;
        UseSelectionForFindCommand = ReactiveCommand.Create(UseSelectionForFind);
    }

    /// <summary>Find the selected text: macOS's Use Selection for Find, ⌘E / Ctrl+E (#2456).</summary>
    public ReactiveCommand<Unit, Unit> UseSelectionForFindCommand { get; }

    /// <summary>
    /// Opens the find bar on the selected text and searches for it. With nothing
    /// selected it does nothing; the menu item is disabled then.
    /// </summary>
    internal void UseSelectionForFind()
    {
        if (!_selection.HasText)
            return;
        _search.SearchText = _selection.Text.Trim();
        _search.IsSearchVisible = true;
        _search.FindNow();
    }
}
