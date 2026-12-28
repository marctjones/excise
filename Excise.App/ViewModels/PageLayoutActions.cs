using Excise.Avalonia.Controls;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// How the pages are laid out: one at a time or scrolling, and in the scrolling view one or two across
/// (#2313, View > Page Layout). The single-page view, which every editing tool uses, always shows one.
/// </summary>
internal sealed class PageLayoutActions : ViewModelBase
{
    private readonly DocumentViewportSession _viewport;
    private readonly PageTool _tool;
    private readonly AnnotationToolModes _annotationTools;
    private readonly PageNavigationViewModel _navigation;
    private bool _isTwoPageView;
    private bool _showCoverPageAlone;

    internal PageLayoutActions(
        DocumentViewportSession viewport,
        PageTool tool,
        AnnotationToolModes annotationTools,
        PageNavigationViewModel navigation)
    {
        _viewport = viewport;
        _tool = tool;
        _annotationTools = annotationTools;
        _navigation = navigation;
    }

    public PdfViewMode ViewMode
    {
        get => _viewport.ViewMode;
        set
        {
            if (!_viewport.SetViewMode(value))
                return;

            this.RaisePropertyChanged(nameof(ViewMode));
            if (value == PdfViewMode.Continuous)
            {
                // Text selection survives the switch to continuous (#815): it now
                // works in the reading view. The draw/edit tools, and an armed
                // markup, still do not.
                if (_tool.IsEditing()) _tool.Activate(ActiveTool.None);
                if (_annotationTools.IsMarkupAnnotationMode) _annotationTools.IsMarkupAnnotationMode = false;
            }

            this.RaisePropertyChanged(nameof(IsContinuousView));
            // #2313: leaving or entering the continuous view changes how many pages a fit must hold.
            if (_isTwoPageView)
                _navigation.ReapplyFitModeIfNeeded();
        }
    }

    public bool IsContinuousView => ViewMode == PdfViewMode.Continuous;

    /// <summary>The view the user chose, which an editing tool leaves for the single-page view.</summary>
    public bool ContinuousScrollPreference => _viewport.ContinuousScrollPreference;

    internal void ApplyContinuousScrollPreference(bool enabled)
    {
        if (_viewport.SetContinuousScrollPreference(enabled))
            this.RaisePropertyChanged(nameof(ContinuousScrollPreference));

        ViewMode = enabled ? PdfViewMode.Continuous : PdfViewMode.SinglePage;
    }

    internal void ToggleContinuousView() => ApplyContinuousScrollPreference(!IsContinuousView);

    /// <summary>
    /// Re-applies the saved continuous-scroll preference once the last editing mode
    /// turns off. Without this the preference is a one-way valve: entering redaction
    /// (or select-text / forms / typewriter) forces single-page, and leaving it would
    /// strand the session in single-page for the rest of its life even though the
    /// user's saved preference — and the state we persist on close — still says
    /// continuous. Every editing-mode setter calls this on exit.
    /// </summary>
    internal void RestoreViewModeFromPreference()
    {
        // Text selection is not an editing mode here (#815): it works in the continuous
        // reading view, so it neither forces single-page nor blocks restoring continuous.
        if (ContinuousScrollPreference && !_tool.IsEditing())
            ViewMode = PdfViewMode.Continuous;
    }

    /// <summary>Two pages side by side in the continuous view.</summary>
    public bool IsTwoPageView => _isTwoPageView;

    /// <summary>In the two-page view, page 1 sits alone on the right, as a book's cover.</summary>
    public bool ShowCoverPageAlone => _showCoverPageAlone;

    /// <summary>What the viewer lays out, bound to <see cref="PdfViewerControl.PageSpread"/>.</summary>
    public PdfPageSpread PageSpread =>
        !_isTwoPageView ? PdfPageSpread.Single
        : _showCoverPageAlone ? PdfPageSpread.TwoPagesWithCover
        : PdfPageSpread.TwoPages;

    internal int PagesAcross => IsContinuousView && _isTwoPageView ? 2 : 1;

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
            _navigation.ReapplyFitModeIfNeeded();
        }
    }

    internal void ToggleTwoPageView()
    {
        ApplyPageSpreadPreference(!_isTwoPageView, _showCoverPageAlone);
        ShowContinuousForTwoPages();
    }

    /// <summary>Turning the cover on also turns the two-page view on: the choice means nothing without it.</summary>
    internal void ToggleCoverPage()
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
