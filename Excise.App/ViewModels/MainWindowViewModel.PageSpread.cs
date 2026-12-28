using System.Reactive;
using Excise.Avalonia.Controls;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The two-page view (#2313). The job lives on <see cref="PageSpreadActions"/>.
/// </summary>
internal partial class MainWindowViewModel
{
    internal PageSpreadActions PageLayout { get; private set; } = null!;

    public ReactiveCommand<Unit, Unit> ToggleTwoPageViewCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleCoverPageCommand { get; private set; } = null!;

    /// <summary>Two pages side by side in the continuous view.</summary>
    public bool IsTwoPageView => PageLayout.IsTwoPageView;

    /// <summary>In the two-page view, page 1 sits alone on the right, as a book's cover.</summary>
    public bool ShowCoverPageAlone => PageLayout.ShowCoverPageAlone;

    /// <summary>What the viewer lays out, bound to <see cref="PdfViewerControl.PageSpread"/>.</summary>
    public PdfPageSpread PageSpread => PageLayout.PageSpread;

    int IPageNavigationHost.PagesAcross => PageLayout.PagesAcross;

    /// <summary>Set both choices, as restored from window.json or picked in the View menu.</summary>
    internal void ApplyPageSpreadPreference(bool twoPages, bool coverAlone) =>
        PageLayout.ApplyPageSpreadPreference(twoPages, coverAlone);

    private void ToggleTwoPageView() => PageLayout.ToggleTwoPageView();

    /// <summary>Turning the cover on also turns the two-page view on: the choice means nothing without it.</summary>
    private void ToggleCoverPage() => PageLayout.ToggleCoverPage();
}
