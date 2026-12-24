using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reactive;
using Excise.App.Services.Printing;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// ViewModel for Excise's print window on Linux (#1710, #2374): the sheets as they will print, their paper
/// and scaling. The desktop's own dialog then asks for printer, copies and pages; without one, this window
/// asks for those too.
/// </summary>
/// <remarks>
/// It touches no document and starts no process: it validates what the user
/// typed and hands back a <see cref="LinuxPrintTicket"/>, the same decoupling
/// <see cref="ReduceFileSizeDialogViewModel"/> uses. Scaling starts as Preferences
/// says and changes for this job only.
/// </remarks>
internal sealed class LinuxPrintDialogViewModel : FieldValidatingViewModel
{
    private CupsPrintQueue? _selectedQueue;
    private string _copiesText = "1";
    private string _pageRangeText = string.Empty;
    private bool _collate = true;
    private string? _validationError;
    private PrintPaper _paper;
    private PrintScalingMode _scaling;

    /// <summary>Raised when the dialog should close; the window's code-behind closes it (#1992).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Print: validate and close only when the ticket is accepted.</summary>
    public ReactiveCommand<Unit, Unit> PrintCommand { get; }

    /// <summary>Cancel: close with no ticket.</summary>
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    /// <param name="systemDialog">The desktop's own dialog follows and asks for printer, copies and pages.</param>
    internal LinuxPrintDialogViewModel(
        IReadOnlyList<CupsPrintQueue> queues, int pageCount, bool systemDialog = false,
        PrintScalingMode scaling = PrintScalingMode.ShrinkOversized, PrintPaper? paper = null,
        PrintPreviewViewModel? preview = null)
    {
        ArgumentNullException.ThrowIfNull(queues);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageCount);

        Queues = queues.ToArray();
        PageCount = pageCount;
        SystemDialog = systemDialog;
        _scaling = scaling;
        _paper = paper ?? PrintPaper.Usual;
        Preview = preview;
        // The list is already ordered default-first, so the default is
        // preselected without a second search.
        _selectedQueue = Queues.FirstOrDefault(queue => queue.IsDefault) ?? (Queues.Count > 0 ? Queues[0] : null);

        // Print closes only when the ticket validates; a refused entry keeps the
        // window open with ValidationError shown (#1710).
        PrintCommand = ReactiveCommand.Create(() =>
        {
            if (TryConfirm())
                CloseRequested?.Invoke(this, EventArgs.Empty);
        });
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>Every queue CUPS reported, the default first.</summary>
    public IReadOnlyList<CupsPrintQueue> Queues { get; }

    /// <summary>The sheets as they will print, or null when there is nothing to show them from.</summary>
    public PrintPreviewViewModel? Preview { get; }

    public bool SystemDialog { get; }

    public bool ChoosesPrinter => !SystemDialog;

    public string PrintLabel => SystemDialog ? "Print…" : "Print";

    public IReadOnlyList<PrintPaper> Papers { get; } = PrintPaper.All;

    public PrintPaper Paper
    {
        get => _paper;
        set
        {
            // The list clears its selection while it closes.
            if (value == null)
                return;
            this.RaiseAndSetIfChanged(ref _paper, value);
            Preview?.SetPaper(value);
        }
    }

    public IReadOnlyList<PrintScalingMode> Scalings { get; } =
        [PrintScalingMode.ShrinkOversized, PrintScalingMode.FitToPage, PrintScalingMode.ActualSize];

    public PrintScalingMode Scaling
    {
        get => _scaling;
        set
        {
            this.RaiseAndSetIfChanged(ref _scaling, value);
            Preview?.SetScaling(value);
        }
    }

    /// <summary>How many pages the document being printed has.</summary>
    public int PageCount { get; }

    /// <summary>What the page-range box's placeholder says.</summary>
    public string PageRangePlaceholder =>
        PageCount == 1 ? "All pages" : $"All pages (1-{PageCount.ToString(CultureInfo.InvariantCulture)})";

    /// <summary>The queue the job goes to. Never null while <see cref="Queues"/> is not empty.</summary>
    public CupsPrintQueue? SelectedQueue
    {
        get => _selectedQueue;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedQueue, value);
            SetFieldError(nameof(SelectedQueue), null);
        }
    }

    /// <summary>Copies, as typed. Validated on confirm, not on every keystroke.</summary>
    public string CopiesText
    {
        get => _copiesText;
        set
        {
            this.RaiseAndSetIfChanged(ref _copiesText, value);
            SetFieldError(nameof(CopiesText), null);
        }
    }

    /// <summary>The page range, as typed. Empty means every page.</summary>
    public string PageRangeText
    {
        get => _pageRangeText;
        set
        {
            this.RaiseAndSetIfChanged(ref _pageRangeText, value);
            SetFieldError(nameof(PageRangeText), null);
            if (PrintPageRangeText.TryParse(value, PageCount, out var ranges, out _))
                Preview?.SetPages(PrintPageSequence.Build(PageCount, ranges, 1, collate: true));
        }
    }

    /// <summary>Whether multiple copies come out 1,2,3,1,2,3 rather than 1,1,2,2,3,3.</summary>
    public bool Collate
    {
        get => _collate;
        set => this.RaiseAndSetIfChanged(ref _collate, value);
    }

    /// <summary>
    /// Why the last <see cref="TryConfirm"/> was refused (the first wrong field's error), or null.
    /// The dialog shows each error on its own field (#2475); this is the summary for callers.
    /// </summary>
    public string? ValidationError
    {
        get => _validationError;
        private set => this.RaiseAndSetIfChanged(ref _validationError, value);
    }

    /// <summary>The ticket the printer uses, set once <see cref="TryConfirm"/> succeeds.</summary>
    internal LinuxPrintTicket? Ticket { get; private set; }

    /// <summary>
    /// Validate what the user typed and build the ticket. Returns false, with each wrong field
    /// marked and <see cref="ValidationError"/> set, and the window stays open, when anything is
    /// wrong, so a typo never turns into a silently different print job.
    /// </summary>
    internal bool TryConfirm()
    {
        ClearFieldErrors();
        if (SystemDialog)
        {
            Ticket = LinuxPrintTicket.Print(string.Empty) with { Paper = Paper, Scaling = Scaling };
            return true;
        }

        var queue = SelectedQueue;
        if (queue == null || string.IsNullOrWhiteSpace(queue.Name))
            SetFieldError(nameof(SelectedQueue), "Choose a printer.");

        if (!int.TryParse(CopiesText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int copies) ||
            copies < 1 || copies > PrintPageSequence.MaxCopies)
            SetFieldError(nameof(CopiesText), $"Copies must be a whole number from 1 to {PrintPageSequence.MaxCopies}.");

        if (!PrintPageRangeText.TryParse(PageRangeText, PageCount, out var ranges, out var rangeError))
            SetFieldError(nameof(PageRangeText), rangeError);

        ValidationError = FieldError(nameof(SelectedQueue))
            ?? FieldError(nameof(CopiesText))
            ?? FieldError(nameof(PageRangeText));
        if (ValidationError != null)
            return false;

        Ticket = LinuxPrintTicket.Print(queue!.Name, ranges, copies, Collate) with { Paper = Paper, Scaling = Scaling };
        return true;
    }
}
