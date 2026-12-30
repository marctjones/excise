using System.ComponentModel;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Navigation and zoom on the main view-model: the state and commands live in
/// <see cref="PageNavigationViewModel"/> (#2381); the main view-model is its
/// <see cref="IPageNavigationHost"/> and passes on the page and zoom, in the order a page change needs.
/// </summary>
internal partial class MainWindowViewModel : IPageNavigationHost
{
    public PageNavigationViewModel Navigation { get; private set; }

    /// <summary>Go to Page (Ctrl+G; Cmd+Option+G on macOS): puts the caret in the status bar's page box (#2315).</summary>
    public ReactiveCommand<Unit, Unit> FocusPageBoxCommand { get; private set; }

    /// <summary>Raised by Go to Page; the view focuses the page box, which the view-model has no reference to.</summary>
    public event System.EventHandler? FocusPageBoxRequested;

    internal void FocusPageBox()
    {
        if (IsDocumentLoaded)
            FocusPageBoxRequested?.Invoke(this, System.EventArgs.Empty);
    }

    /// <summary>The page box shows labels of the open document and its page count (#2315).</summary>
    private void RefreshPageBoxWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TotalPages) or nameof(PdfCoreDocument) or nameof(IsDocumentLoaded))
            Navigation.RefreshPageBox();
        // #2314: page indices of another document, or of reordered pages, mean nothing here,
        // unless a page move renumbered them first (#2388).
        if (e.PropertyName is nameof(TotalPages) or nameof(PdfCoreDocument) && _keepNavigationHistoryDepth == 0)
            Navigation.ClearHistory();
    }

    private int _keepNavigationHistoryDepth;

    /// <inheritdoc cref="IPageOrganizationHost.KeepNavigationHistory"/>
    internal System.IDisposable KeepNavigationHistory(System.Func<int, int> map)
    {
        Navigation.RemapHistory(map);
        _keepNavigationHistoryDepth++;
        return System.Reactive.Disposables.Disposable.Create(() => _keepNavigationHistoryDepth--);
    }
}
