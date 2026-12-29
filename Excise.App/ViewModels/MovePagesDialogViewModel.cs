using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Where Move Pages To puts the pages.</summary>
internal enum MovePagesPosition
{
    AtStart,
    BeforePage,
    AfterPage,
    AtEnd,
}

/// <summary>
/// The Move Pages To dialog (#2597): the start, the end, or before or after a page whose number is
/// typed, for a move too far to drag.
/// </summary>
internal sealed class MovePagesDialogViewModel : ReactiveObject
{
    private readonly IReadOnlyList<int> _pageIndices;
    private readonly int _totalPages;
    private MovePagesPosition _position = MovePagesPosition.AfterPage;
    private string _pageNumberText = string.Empty;
    private string? _problem;

    /// <param name="pageIndices">The 0-based pages to move, ascending.</param>
    /// <param name="totalPages">The pages in the document.</param>
    public MovePagesDialogViewModel(IReadOnlyList<int> pageIndices, int totalPages)
    {
        _pageIndices = pageIndices;
        _totalPages = totalPages;

        // this.Changed, not WhenAnyValue: the expression overload is not trim-safe (IL2026).
        var canMove = Changed.Select(_ => CanMove).StartWith(CanMove).DistinctUntilChanged();
        ConfirmCommand = ReactiveCommand.Create(() =>
        {
            Confirmed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }, canMove);
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    public string Heading => _pageIndices.Count == 1
        ? UiText.Format(Strings.MovePageTo, _pageIndices[0] + 1)
        : UiText.Plural(nameof(Strings.MovePagesTo_Other), _pageIndices.Count);

    public string PageCountLabel => UiText.Format(Strings.Of2, _totalPages);

    public MovePagesPosition Position
    {
        get => _position;
        set
        {
            this.RaiseAndSetIfChanged(ref _position, value);
            this.RaisePropertyChanged(nameof(MoveToStart));
            this.RaisePropertyChanged(nameof(MoveBeforePage));
            this.RaisePropertyChanged(nameof(MoveAfterPage));
            this.RaisePropertyChanged(nameof(MoveToEnd));
            Validate();
        }
    }

    // One bool per radio button: RadioButton.IsChecked binds to a bool, and unchecking the
    // others in the group writes false, which these ignore.
    public bool MoveToStart
    {
        get => Position == MovePagesPosition.AtStart;
        set { if (value) Position = MovePagesPosition.AtStart; }
    }

    public bool MoveBeforePage
    {
        get => Position == MovePagesPosition.BeforePage;
        set { if (value) Position = MovePagesPosition.BeforePage; }
    }

    public bool MoveAfterPage
    {
        get => Position == MovePagesPosition.AfterPage;
        set { if (value) Position = MovePagesPosition.AfterPage; }
    }

    public bool MoveToEnd
    {
        get => Position == MovePagesPosition.AtEnd;
        set { if (value) Position = MovePagesPosition.AtEnd; }
    }

    /// <summary>
    /// The 1-based page to move before or after. Typing one while the start or the end is chosen
    /// chooses "After page".
    /// </summary>
    public string PageNumberText
    {
        get => _pageNumberText;
        set
        {
            this.RaiseAndSetIfChanged(ref _pageNumberText, value ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(_pageNumberText) && Position is MovePagesPosition.AtStart or MovePagesPosition.AtEnd)
                Position = MovePagesPosition.AfterPage;
            Validate();
        }
    }

    /// <summary>
    /// The gap the pages go to, as the 0-based index of the page after it, counted before anything
    /// moves; null until a page of the document is typed.
    /// </summary>
    public int? InsertAt => Position switch
    {
        MovePagesPosition.AtStart => 0,
        MovePagesPosition.AtEnd => _totalPages,
        MovePagesPosition.BeforePage => PageNumber - 1,
        _ => PageNumber,
    };

    public bool CanMove => InsertAt is { } gap && !IsAlreadyAt(gap);

    /// <summary>Why the pages cannot move there; null when they can, or when no page is typed yet.</summary>
    public string? Problem
    {
        get => _problem;
        private set
        {
            this.RaiseAndSetIfChanged(ref _problem, value);
            this.RaisePropertyChanged(nameof(HasProblem));
        }
    }

    public bool HasProblem => Problem != null;

    /// <summary>True when the user chose Move rather than Cancel.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Raised when the dialog should close; the window's code-behind closes it (#1992).</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    private int? PageNumber =>
        int.TryParse(PageNumberText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var page)
        && page >= 1 && page <= _totalPages
            ? page
            : null;

    private bool IsAlreadyAt(int gap) => PageOrganizationViewModel.MovesTo(_pageIndices, gap, _totalPages).Count == 0;

    private void Validate()
    {
        if (InsertAt is not { } gap)
            Problem = string.IsNullOrWhiteSpace(PageNumberText) ? null : UiText.Format(Strings.EnterAPageFrom1To, _totalPages);
        else if (IsAlreadyAt(gap))
            Problem = _pageIndices.Count == 1 ? Strings.ThePageIsAlreadyThere : Strings.ThePagesAreAlreadyThere;
        else
            Problem = null;
        this.RaisePropertyChanged(nameof(CanMove));
    }
}
