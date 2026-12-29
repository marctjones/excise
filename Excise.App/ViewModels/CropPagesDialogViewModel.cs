using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Which pages a crop applies to.</summary>
internal enum CropPagesTarget
{
    ThisPage,
    SelectedPages,
    AllPages,
}

/// <summary>
/// The Crop Pages dialog (#2375), shown once the area to keep has been dragged: which pages it
/// applies to, and that cropping hides the rest of a page without removing it.
/// </summary>
internal sealed class CropPagesDialogViewModel : ReactiveObject
{
    private readonly int _pageNumber;
    private readonly IReadOnlyList<int> _selected;
    private readonly int _totalPages;
    private CropPagesTarget _target;

    public CropPagesDialogViewModel(int pageNumber, IReadOnlyList<int> selectedPageIndices, int totalPages)
    {
        _pageNumber = pageNumber;
        _selected = selectedPageIndices;
        _totalPages = totalPages;
        _target = HasSelectedPages ? CropPagesTarget.SelectedPages : CropPagesTarget.ThisPage;
        ConfirmCommand = ReactiveCommand.Create(() =>
        {
            Confirmed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        });
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>A one-page document has nothing to choose.</summary>
    public bool HasChoice => _totalPages > 1;

    /// <summary>
    /// Several pages are selected and the page drawn on is one of them: with the drawn page outside
    /// the selection, the crop is not about the selection.
    /// </summary>
    public bool HasSelectedPages => _selected.Count > 1 && _selected.Contains(_pageNumber - 1);

    public string ThisPageLabel => UiText.Format(Strings.Page2, _pageNumber);

    public string SelectedPagesLabel => UiText.Format(Strings.TheSelectedPages, _selected.Count);

    public string AllPagesLabel => UiText.Format(Strings.AllPages2, _totalPages);

    public CropPagesTarget Target
    {
        get => _target;
        set
        {
            this.RaiseAndSetIfChanged(ref _target, value);
            this.RaisePropertyChanged(nameof(CropThisPage));
            this.RaisePropertyChanged(nameof(CropSelectedPages));
            this.RaisePropertyChanged(nameof(CropAllPages));
        }
    }

    // One bool per radio button; unchecking the others in the group writes false, which these ignore.
    public bool CropThisPage
    {
        get => Target == CropPagesTarget.ThisPage;
        set { if (value) Target = CropPagesTarget.ThisPage; }
    }

    public bool CropSelectedPages
    {
        get => Target == CropPagesTarget.SelectedPages;
        set { if (value) Target = CropPagesTarget.SelectedPages; }
    }

    public bool CropAllPages
    {
        get => Target == CropPagesTarget.AllPages;
        set { if (value) Target = CropPagesTarget.AllPages; }
    }

    /// <summary>The 0-based pages to crop.</summary>
    public IReadOnlyList<int> PageIndices => Target switch
    {
        CropPagesTarget.AllPages => Enumerable.Range(0, _totalPages).ToArray(),
        CropPagesTarget.SelectedPages => _selected,
        _ => [_pageNumber - 1],
    };

    /// <summary>True when the user chose Crop rather than Cancel.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Raised when the dialog should close; the window's code-behind closes it (#1992).</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }
}
