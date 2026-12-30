using System;

namespace Excise.App.ViewModels;

/// <summary>
/// App-wide, in-session undo/redo (#782). It lives on <see cref="HistoryActions"/>, which the views bind
/// to directly. Collaborators still take <see cref="_history"/>.
/// </summary>
internal partial class MainWindowViewModel
{
    public HistoryActions History { get; private set; } = null!;

    internal Services.EditHistoryService _history => History.Store;

    /// <summary>#2617: undoing a saved edit changes what is unsaved.</summary>
    private void OnHistoryChanged(object? sender, EventArgs e) => Document.RaiseEditsChanged();
}
