using Avalonia.Media.Imaging;
using ReactiveUI;

namespace Excise.App.Models;

internal class PageThumbnail : ReactiveObject
{
    private Bitmap? _thumbnailImage;
    private bool _isSelected;
    private bool _isMarkedForPageOperation;
    private bool _isInSelection;

    public int PageNumber { get; set; }
    public int PageIndex { get; set; }

    public Bitmap? ThumbnailImage
    {
        get => _thumbnailImage;
        set => this.RaiseAndSetIfChanged(ref _thumbnailImage, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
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
            this.RaisePropertyChanged(nameof(AccessibleName));
        }
    }

    /// <summary>What a screen reader announces for the thumbnail.</summary>
    public string AccessibleName => IsInSelection ? $"Page {PageNumber}, selected" : $"Page {PageNumber}";
}
