using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using Excise.Core.Document;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>The Add Watermark dialog (#2462): over or behind the page, how faint, how large, and which pages.</summary>
internal sealed class PictureWatermarkDialogViewModel : ReactiveObject
{
    private readonly int _pageNumber;
    private readonly IReadOnlyList<int> _selected;
    private readonly int _totalPages;

    public PictureWatermarkDialogViewModel(int pageNumber, IReadOnlyList<int> selectedPageIndices, int totalPages)
    {
        _pageNumber = pageNumber;
        _selected = selectedPageIndices;
        _totalPages = totalPages;
        ConfirmCommand = ReactiveCommand.Create(() =>
        {
            Confirmed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        });
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    // Each group is radio buttons, which write their own value back; none needs to hear of a change.

    public bool IsOnTop { get; set; } = true;

    public bool IsBehind { get; set; }

    /// <summary>A one-page document has no pages to choose.</summary>
    public bool HasChoice => _totalPages > 1;

    public bool HasSelectedPages => _selected.Count > 1;

    public string AllPagesLabel => UiText.Format(Strings.AllPages2, _totalPages);

    public string SelectedPagesLabel => UiText.Format(Strings.TheSelectedPages, _selected.Count);

    public string ThisPageLabel => UiText.Format(Strings.Page2, _pageNumber);

    public bool OnAllPages { get; set; } = true;

    public bool OnSelectedPages { get; set; }

    public bool OnThisPage { get; set; }

    /// <summary>In percent; 100 hides what is under it.</summary>
    public decimal? Opacity { get; set; } = 25;

    /// <summary>In percent of the page.</summary>
    public decimal? Size { get; set; } = 60;

    /// <summary>The 0-based pages to mark.</summary>
    public IReadOnlyList<int> PageIndices =>
        OnThisPage ? [_pageNumber - 1]
        : OnSelectedPages ? _selected
        : [.. Enumerable.Range(0, _totalPages)];

    public PictureWatermark ToOptions() => new((double)(Opacity ?? 25) / 100, (double)(Size ?? 60) / 100, IsBehind);

    /// <summary>True when the user chose Add rather than Cancel.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Raised when the dialog should close; the window's code-behind closes it (#1992).</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }
}
