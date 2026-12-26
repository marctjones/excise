namespace Excise.App.ViewModels;

/// <summary>Find from the current text selection (#2456).</summary>
internal sealed class SelectionFindActions
{
    private readonly MainWindowViewModel _vm;

    internal SelectionFindActions(MainWindowViewModel vm) => _vm = vm;

    /// <summary>
    /// Opens the find bar on the selected text and searches for it. With nothing
    /// selected it does nothing; the menu item is disabled then.
    /// </summary>
    internal void UseSelectionForFind()
    {
        if (!_vm.HasTextSelection)
            return;
        _vm.Search.SearchText = _vm.SelectedText.Trim();
        _vm.IsSearchVisible = true;
        _vm.Search.FindNow();
    }
}
