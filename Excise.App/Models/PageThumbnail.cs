using Avalonia.Media;
using ReactiveUI;

namespace Excise.App.Models;

internal class PageThumbnail : ReactiveObject
{
    private IImage? _thumbnailImage;
    private bool _isSelected;
    private bool _isMarkedForPageOperation;
    private bool _isInSelection;

    public int PageNumber { get; set; }
    public int PageIndex { get; set; }

    /// <summary>
    /// The rendered page, or <see langword="null"/> while it is outside the sidebar's keep
    /// window. Made and released by the host's image factory (#2436).
    /// </summary>
    public IImage? ThumbnailImage
    {
        get => _thumbnailImage;
        set => this.RaiseAndSetIfChanged(ref _thumbnailImage, value);
    }

    /// <summary>The thumbnail is of the page on screen.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;
            this.RaiseAndSetIfChanged(ref _isSelected, value);
            this.RaisePropertyChanged(nameof(AccessibleName));
        }
    }

    public bool IsMarkedForPageOperation
    {
        get => _isMarkedForPageOperation;
        set => this.RaiseAndSetIfChanged(ref _isMarkedForPageOperation, value);
    }

    /// <summary>
    /// The thumbnail shows as selected (#2443, #2444): it is marked, or nothing is marked and it
    /// is the page on screen, which the page commands then act on. Set by
    /// <see cref="ViewModels.PageSelection"/>; the one highlight replaces the old checkbox.
    /// </summary>
    public bool IsInSelection
    {
        get => _isInSelection;
        set
        {
            if (_isInSelection == value)
                return;
            this.RaiseAndSetIfChanged(ref _isInSelection, value);
        }
    }

    /// <summary>
    /// What a screen reader announces for the thumbnail (#2478): "Page 2", with
    /// ", current page" for the page on screen. Whether the page commands act on it is the
    /// list item's selected state (#2472), which the screen reader says itself.
    /// </summary>
    public string AccessibleName =>
        IsSelected ? UiText.Format(Strings.PageCurrentPage, PageNumber) : UiText.Format(Strings.Page2, PageNumber);
}
