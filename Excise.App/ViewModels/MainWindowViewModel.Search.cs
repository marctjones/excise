using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Search on the main view-model: the search itself lives in <see cref="DocumentSearchViewModel"/>
/// (#2150), which the views bind to directly. The sidebar panel selectors, which also depend on
/// redaction mode, are here.
/// </summary>
internal partial class MainWindowViewModel
{
    /// <summary>
    /// Sidebar mode selectors. The right sidebar shows exactly one panel
    /// at a time; computing the booleans here keeps the XAML readable
    /// (no MultiBinding gymnastics) and keeps invariants in one place.
    /// </summary>
    public bool ShowSearchResultsPanel => Search.IsSearchVisible;

    /// <summary>The search results, unless a review of them is open (#2568).</summary>
    public bool ShowSearchResultsList => Search.IsSearchVisible && !RedactionReview.IsOpen;

    /// <summary>The matches to mark for redaction, in place of the search results (#2568).</summary>
    public bool ShowRedactionReview => Search.IsSearchVisible && RedactionReview.IsOpen;

    /// <summary>In redaction mode, and outside it while marks made from a search wait.</summary>
    public bool ShowPendingRedactionsPanel => !Search.IsSearchVisible && (IsRedactionMode || RedactionWorkflow.HasGroups);

    /// <summary>The right-sidebar selectors depend on whether the find bar is open.</summary>
    private void RaiseTaskPanel()
    {
        this.RaisePropertyChanged(nameof(ShowSearchResultsPanel));
        this.RaisePropertyChanged(nameof(ShowSearchResultsList));
        this.RaisePropertyChanged(nameof(ShowRedactionReview));
        this.RaisePropertyChanged(nameof(ShowPendingRedactionsPanel));
        // ...and the pane and host, which show when they have a job.
        this.RaisePropertyChanged(nameof(ShowRightModePanel));
        this.RaisePropertyChanged(nameof(IsRightSidebarVisible));
    }
}
