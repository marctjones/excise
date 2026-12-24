using System.Reactive;
using Excise.Avalonia.Controls;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The two-page view (#2313): View > Page Layout > Two Pages, and Show Cover Page Alone. The continuous view
/// lays the pages out; the single-page view, which every editing tool uses, always shows one.
/// </summary>
internal partial class MainWindowViewModel
{
    private bool _isTwoPageView;
    private bool _showCoverPageAlone;

    public ReactiveCommand<Unit, Unit> ToggleTwoPageViewCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleCoverPageCommand { get; private set; } = null!;

    /// <summary>Two pages side by side in the continuous view.</summary>
    public bool IsTwoPageView => _isTwoPageView;

    /// <summary>In the two-page view, page 1 sits alone on the right, as a book's cover.</summary>
    public bool ShowCoverPageAlone => _showCoverPageAlone;

    /// <summary>What the viewer lays out, bound to <see cref="PdfViewerControl.PageSpread"/>.</summary>
    public PdfPageSpread PageSpread =>
        !_isTwoPageView ? PdfPageSpread.Single
        : _showCoverPageAlone ? PdfPageSpread.TwoPagesWithCover
        : PdfPageSpread.TwoPages;

    int IPageNavigationHost.PagesAcross => IsContinuousView && _isTwoPageView ? 2 : 1;

    /// <summary>Set both choices, as restored from window.json or picked in the View menu.</summary>
    internal void ApplyPageSpreadPreference(bool twoPages, bool coverAlone)
    {
        if (_isTwoPageView == twoPages && _showCoverPageAlone == coverAlone)
            return;

        var spreadWas = PageSpread;
        _isTwoPageView = twoPages;
        _showCoverPageAlone = coverAlone;
        this.RaisePropertyChanged(nameof(IsTwoPageView));
        this.RaisePropertyChanged(nameof(ShowCoverPageAlone));
        if (PageSpread != spreadWas)
        {
            this.RaisePropertyChanged(nameof(PageSpread));
            Navigation?.ReapplyFitModeIfNeeded();
        }
    }

    private void ToggleTwoPageView()
    {
        ApplyPageSpreadPreference(!_isTwoPageView, _showCoverPageAlone);
        ShowContinuousForTwoPages();
    }

    /// <summary>Turning the cover on also turns the two-page view on: the choice means nothing without it.</summary>
    private void ToggleCoverPage()
    {
        var coverAlone = !_showCoverPageAlone;
        ApplyPageSpreadPreference(_isTwoPageView || coverAlone, coverAlone);
        ShowContinuousForTwoPages();
    }

    // The two-page layout is a continuous-view layout; asking for it from the single-page
    // view switches, as Preview's View > Two Pages does from Single Page.
    private void ShowContinuousForTwoPages()
    {
        if (_isTwoPageView && !IsContinuousView)
            ApplyContinuousScrollPreference(true);
    }
}
