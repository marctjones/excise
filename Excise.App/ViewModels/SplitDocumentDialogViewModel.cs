using System;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using Excise.Core.Operations;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The Split Document dialog (#2449, #2487): how to split, with the number or pages it needs
/// beside its choice, and a line saying how many files that makes before anything is written.
/// </summary>
internal sealed class SplitDocumentDialogViewModel : ReactiveObject
{
    private SplitDocumentMode _mode = SplitDocumentMode.Single;
    private decimal? _pagesPerFile = 2;
    private string _boundaryText = string.Empty;

    public SplitDocumentDialogViewModel(string documentName, int pageCount, bool hasOutline)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageCount);
        DocumentName = documentName ?? string.Empty;
        PageCount = pageCount;
        HasOutline = hasOutline;

        // this.Changed, not WhenAnyValue: the expression overload is not trim-safe (IL2026).
        var canSplit = Changed.Select(_ => CanSplit).StartWith(CanSplit).DistinctUntilChanged();
        ConfirmCommand = ReactiveCommand.Create(() =>
        {
            Confirmed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }, canSplit);
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    public string DocumentName { get; }

    public int PageCount { get; }

    public bool HasOutline { get; }

    public string Summary => PageCount == 1
        ? $"{DocumentName} has 1 page."
        : $"{DocumentName} has {PageCount} pages.";

    public SplitDocumentMode Mode
    {
        get => _mode;
        set
        {
            this.RaiseAndSetIfChanged(ref _mode, value);
            this.RaisePropertyChanged(nameof(OnePagePerFile));
            this.RaisePropertyChanged(nameof(EveryFewPages));
            this.RaisePropertyChanged(nameof(AtOutlineEntries));
            this.RaisePropertyChanged(nameof(AtChosenPages));
            RaiseOutcome();
        }
    }

    // One bool per radio button: RadioButton.IsChecked binds to a bool, and unchecking the
    // others in the group writes false, which these ignore.
    public bool OnePagePerFile
    {
        get => Mode == SplitDocumentMode.Single;
        set { if (value) Mode = SplitDocumentMode.Single; }
    }

    public bool EveryFewPages
    {
        get => Mode == SplitDocumentMode.Every;
        set { if (value) Mode = SplitDocumentMode.Every; }
    }

    public bool AtOutlineEntries
    {
        get => Mode == SplitDocumentMode.Bookmarks;
        set { if (value) Mode = SplitDocumentMode.Bookmarks; }
    }

    public bool AtChosenPages
    {
        get => Mode == SplitDocumentMode.Boundaries;
        set { if (value) Mode = SplitDocumentMode.Boundaries; }
    }

    /// <summary>Pages in each file for "Every few pages"; changing it chooses that option.</summary>
    public decimal? PagesPerFile
    {
        get => _pagesPerFile;
        set
        {
            this.RaiseAndSetIfChanged(ref _pagesPerFile, value);
            Mode = SplitDocumentMode.Every;
        }
    }

    /// <summary>The 1-based pages that start a new file, such as "5, 10"; typing here chooses that option.</summary>
    public string BoundaryText
    {
        get => _boundaryText;
        set
        {
            this.RaiseAndSetIfChanged(ref _boundaryText, value ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(_boundaryText))
                Mode = SplitDocumentMode.Boundaries;
            RaiseOutcome();
        }
    }

    /// <summary>What the split will write, or why it can't run yet.</summary>
    public string Outcome => Mode switch
    {
        SplitDocumentMode.Single => Files(PageCount),
        SplitDocumentMode.Every when PagesPerFile is { } n && n >= 1 =>
            Files((int)Math.Ceiling(PageCount / (double)n)),
        SplitDocumentMode.Every => "Enter how many pages go in each file.",
        SplitDocumentMode.Bookmarks => "Makes one file for each top-level entry in the Outline.",
        _ => BoundaryError ?? (Boundaries() is { Length: > 0 } b ? Files(1 + b.Count(i => i > 0)) : "Enter the pages that start a new file."),
    };

    public bool HasError => Mode == SplitDocumentMode.Boundaries && BoundaryError != null;

    public bool CanSplit => PageCount > 0 && Mode switch
    {
        SplitDocumentMode.Every => PagesPerFile is >= 1,
        SplitDocumentMode.Bookmarks => HasOutline,
        SplitDocumentMode.Boundaries => BoundaryError == null && Boundaries() is { Length: > 0 },
        _ => true,
    };

    /// <summary>The split to run; null until <see cref="CanSplit"/>.</summary>
    public SplitDocumentSpecification? Specification => !CanSplit ? null : Mode switch
    {
        SplitDocumentMode.Every => new(SplitDocumentMode.Every, (int)PagesPerFile!.Value),
        SplitDocumentMode.Boundaries => new(SplitDocumentMode.Boundaries, Boundaries: Boundaries()),
        _ => new(Mode),
    };

    /// <summary>True when the user chose Split rather than Cancel.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Raised when the dialog should close; the window's code-behind closes it (#1992).</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    private string? BoundaryError
    {
        get
        {
            foreach (var part in BoundaryText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(part, out var page))
                    return $"“{part}” isn't a page number.";
                if (page < 1 || page > PageCount)
                    return $"There is no page {page}; the document has {PageCount}.";
            }
            return null;
        }
    }

    /// <summary>The 0-based pages that start a file, sorted and each once.</summary>
    private int[] Boundaries() => BoundaryError != null ? [] :
        BoundaryText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture) - 1)
            .Distinct().Order().ToArray();

    private static string Files(int count) => count == 1 ? "Makes 1 file." : $"Makes {count} files.";

    private void RaiseOutcome()
    {
        this.RaisePropertyChanged(nameof(Outcome));
        this.RaisePropertyChanged(nameof(HasError));
        this.RaisePropertyChanged(nameof(CanSplit));
    }
}
