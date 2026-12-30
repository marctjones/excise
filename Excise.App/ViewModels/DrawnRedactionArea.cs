using System;
using Excise.App.Models;
using Excise.Core.Document;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The area drawn for redaction and not marked yet. The viewer gives it with its page
/// (<see cref="PageArea"/>); <see cref="Area"/> is the same in the viewer's own units.
/// </summary>
internal sealed class DrawnRedactionArea : ViewModelBase
{
    private readonly OpenDocument _document;
    private readonly PageNavigationViewModel _navigation;
    private PdfPageRect? _pageArea;

    internal DrawnRedactionArea(OpenDocument document, PageNavigationViewModel navigation)
    {
        _document = document;
        _navigation = navigation;
    }

    public ViewerRect Area
    {
        get => PageArea is { } area
            ? ToViewerRect(ToViewerRedactionArea(area))
            : default;
        set => PageArea = value.Width > 0 && value.Height > 0
            ? PdfPageRect.ViewerDips(
                Math.Max(_navigation.CurrentPageIndex + 1, 1),
                value.X,
                value.Y,
                value.Width,
                value.Height,
                RenderDpi)
            : null;
    }

    public int RenderDpi
    {
        get => PageArea is { Space: PdfCoordinateSpace.ViewerDips } area
            ? (int)Math.Round(area.Dpi)
            : MainWindowViewModel.DefaultViewerRenderDpi;
        set
        {
            if (value <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), "Render DPI must be positive.");

            if (_pageArea is { Space: PdfCoordinateSpace.ViewerDips } area)
            {
                SetPageArea(
                    PdfPageRect.ViewerDips(
                        area.PageNumber,
                        area.X,
                        area.Y,
                        area.Width,
                        area.Height,
                        value));
            }
        }
    }

    public PdfPageRect? PageArea
    {
        get => _pageArea;
        set => SetPageArea(value);
    }

    private void SetPageArea(PdfPageRect? area)
    {
        this.RaiseAndSetIfChanged(ref _pageArea, area);
        this.RaisePropertyChanged(nameof(Area));
        this.RaisePropertyChanged(nameof(RenderDpi));
    }

    private PdfPageRect ToViewerRedactionArea(PdfPageRect area)
    {
        if (area.Space == PdfCoordinateSpace.ViewerDips &&
            Math.Abs(area.Dpi - MainWindowViewModel.DefaultViewerRenderDpi) < 0.000001)
        {
            return area;
        }

        if (_document.Pdf is not { } pdf ||
            area.PageNumber < 1 ||
            area.PageNumber > pdf.PageCount)
        {
            return area;
        }

        return PdfCoordinateMapper.ToViewerDips(
            pdf.GetPage(area.PageNumber),
            area,
            MainWindowViewModel.DefaultViewerRenderDpi);
    }

    private static ViewerRect ToViewerRect(PdfPageRect area) =>
        new(area.X, area.Y, area.Width, area.Height);

    /// <summary>The area to mark; false when none is drawn or it is empty.</summary>
    internal bool TryGetPageArea(out PdfPageRect pageArea)
    {
        pageArea = PageArea ?? default;
        return pageArea is { Width: > 0, Height: > 0 };
    }
}
