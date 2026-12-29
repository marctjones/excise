using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using Excise.App.Services.Printing;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Where Insert Pages puts the pages, relative to the page the command acts on.</summary>
internal enum InsertPagesPosition
{
    BeforeCurrent,
    AfterCurrent,
    AtEnd,
}

/// <summary>
/// The Insert Pages dialog (#2410, #2488): where the pages go, and which pages of the source file
/// come in, all of them or a typed list such as "1-3, 7". The pages arrive in the order typed.
/// </summary>
internal sealed class InsertPagesDialogViewModel : ReactiveObject
{
    private readonly IReadOnlyList<string> _sourceNames;
    private InsertPagesPosition _position = InsertPagesPosition.AfterCurrent;
    private bool _allPages = true;
    private string _pageRangeText = string.Empty;
    private IReadOnlyList<int>? _selectedPageIndices;
    private string? _pageRangeError;

    /// <param name="sourceNames">The files picked. The pages can be chosen only when there is one.</param>
    /// <param name="sourcePageCount">The pages of all of them together.</param>
    /// <param name="currentPageNumber">The 1-based page the command acts on.</param>
    public InsertPagesDialogViewModel(IReadOnlyList<string> sourceNames, int sourcePageCount, int currentPageNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sourcePageCount);
        _sourceNames = sourceNames;
        SourcePageCount = sourcePageCount;
        CurrentPageNumber = currentPageNumber;

        // this.Changed, not WhenAnyValue: the expression overload is not trim-safe (IL2026).
        var canInsert = Changed.Select(_ => CanInsert).StartWith(CanInsert).DistinctUntilChanged();
        ConfirmCommand = ReactiveCommand.Create(() =>
        {
            Confirmed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }, canInsert);
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>One file with several pages: some of them can be chosen.</summary>
    public bool CanChoosePages => _sourceNames.Count == 1 && SourcePageCount > 1;

    public int SourcePageCount { get; }

    public int CurrentPageNumber { get; }

    /// <summary>The line under the title: which file, and how many pages it has.</summary>
    public string SourceSummary => (_sourceNames.Count, SourcePageCount) switch
    {
        (1, _) => UiText.Plural(nameof(Strings.HasPages_Other), SourcePageCount, _sourceNames[0]),
        _ => UiText.Format(Strings.FilesWithPages, _sourceNames.Count, SourcePageCount),
    };

    public string BeforeCurrentLabel => UiText.Format(Strings.BeforePage2, CurrentPageNumber);

    public string AfterCurrentLabel => UiText.Format(Strings.AfterPage2, CurrentPageNumber);

    public string AllPagesLabel => UiText.Format(Strings.AllPages2, SourcePageCount);

    public InsertPagesPosition Position
    {
        get => _position;
        set
        {
            this.RaiseAndSetIfChanged(ref _position, value);
            this.RaisePropertyChanged(nameof(InsertBeforeCurrent));
            this.RaisePropertyChanged(nameof(InsertAfterCurrent));
            this.RaisePropertyChanged(nameof(InsertAtEnd));
        }
    }

    // One bool per radio button: RadioButton.IsChecked binds to a bool, and unchecking the
    // others in the group writes false, which these ignore.
    public bool InsertBeforeCurrent
    {
        get => Position == InsertPagesPosition.BeforeCurrent;
        set { if (value) Position = InsertPagesPosition.BeforeCurrent; }
    }

    public bool InsertAfterCurrent
    {
        get => Position == InsertPagesPosition.AfterCurrent;
        set { if (value) Position = InsertPagesPosition.AfterCurrent; }
    }

    public bool InsertAtEnd
    {
        get => Position == InsertPagesPosition.AtEnd;
        set { if (value) Position = InsertPagesPosition.AtEnd; }
    }

    /// <summary>True: every page of the source. False: the pages typed in <see cref="PageRangeText"/>.</summary>
    public bool AllPages
    {
        get => _allPages;
        set
        {
            this.RaiseAndSetIfChanged(ref _allPages, value);
            this.RaisePropertyChanged(nameof(SomePages));
            Validate();
        }
    }

    public bool SomePages
    {
        get => !AllPages;
        set => AllPages = !value;
    }

    /// <summary>The pages to insert, such as "1-3, 7". Typing here chooses <see cref="SomePages"/>.</summary>
    public string PageRangeText
    {
        get => _pageRangeText;
        set
        {
            this.RaiseAndSetIfChanged(ref _pageRangeText, value ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(_pageRangeText))
                AllPages = false;
            Validate();
        }
    }

    /// <summary>Why the typed pages cannot be inserted; null when they can, or when all pages are chosen.</summary>
    public string? PageRangeError
    {
        get => _pageRangeError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _pageRangeError, value);
            this.RaisePropertyChanged(nameof(HasPageRangeError));
        }
    }

    public bool HasPageRangeError => PageRangeError != null;

    public bool CanInsert => SourcePageCount > 0 && (AllPages || _selectedPageIndices is { Count: > 0 });

    /// <summary>
    /// The 0-based source pages to insert, in the order typed and each once; null for all pages.
    /// </summary>
    public IReadOnlyList<int>? SelectedPageIndices => AllPages ? null : _selectedPageIndices;

    /// <summary>True when the user chose Insert rather than Cancel.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Raised when the dialog should close; the window's code-behind closes it (#1992).</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    /// <summary>
    /// The 0-based index in the open document where the pages go, for a command that acts on the
    /// 0-based page <paramref name="targetPageIndex"/> of a <paramref name="totalPages"/>-page document.
    /// </summary>
    public int InsertIndex(int targetPageIndex, int totalPages) => Position switch
    {
        InsertPagesPosition.BeforeCurrent => targetPageIndex,
        InsertPagesPosition.AfterCurrent => targetPageIndex + 1,
        _ => totalPages,
    };

    private void Validate()
    {
        if (AllPages)
        {
            _selectedPageIndices = null;
            PageRangeError = null;
        }
        else if (string.IsNullOrWhiteSpace(PageRangeText))
        {
            _selectedPageIndices = null;
            PageRangeError = null;
        }
        else if (PrintPageRangeText.TryParse(PageRangeText, SourcePageCount, out var ranges, out var error))
        {
            _selectedPageIndices = ranges
                .SelectMany(r => Enumerable.Range(r.From - 1, r.To - r.From + 1))
                .Distinct()
                .ToArray();
            PageRangeError = null;
        }
        else
        {
            _selectedPageIndices = null;
            PageRangeError = error;
        }
        this.RaisePropertyChanged(nameof(CanInsert));
    }
}
