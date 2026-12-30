using System;
using System.ComponentModel;
using System.IO;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Services.Printing;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Redaction;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// File ▸ Print… / Cmd+P (#1545, superseding #621). The document as currently
/// edited is written to a temporary copy with pending redactions and type-over
/// edits applied, printed through the platform <see cref="IDocumentPrinter"/>,
/// and deleted afterwards (<see cref="DocumentPrintWorkflowService"/>). macOS
/// prints through PDFKit and the system print sheet; Windows through the
/// system print dialog and excise's own rendering (#1546); Linux through CUPS
/// and excise's own printer chooser (#1710); other platforms show an honest
/// explanation. Moved out of the main view-model (#2381).
/// </summary>
internal sealed class PrintActions : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly DocumentPrintWorkflowService _printWorkflow;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly IWindowHost _windowHost;
    private readonly DocumentPermissionGate _permissions;
    private readonly RedactionWorkflowManager _redactionWorkflow;
    private readonly IFilePicker _filePicker;
    private readonly OutgoingCopyActions _outgoing;
    private readonly IPrintHost _host;

    public PrintActions(
        ILogger logger,
        PdfDocumentService documentService,
        DocumentPrintWorkflowService printWorkflow,
        IUserDialogService dialogService,
        ToastService toastService,
        IWindowHost windowHost,
        IFilePicker filePicker,
        DocumentPermissionGate permissions,
        RedactionWorkflowManager redactionWorkflow,
        OutgoingCopyActions outgoing,
        IPrintHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _printWorkflow = printWorkflow;
        _dialogService = dialogService;
        _toastService = toastService;
        _windowHost = windowHost;
        _filePicker = filePicker;
        _outgoing = outgoing;
        _permissions = permissions;
        _redactionWorkflow = redactionWorkflow;
        _host = host;
        PrintCommand = ReactiveCommand.CreateFromTask(PrintAsync);
        PrintToPdfCommand = ReactiveCommand.CreateFromTask(PrintToPdfAsync);
        _host.PropertyChanged += RaiseCanPrintWithDocumentState;
        _permissions.PropertyChanged += RaiseCanPrintWithPermissions;
    }

    /// <summary>File ▸ Print… / Cmd+P.</summary>
    public ReactiveCommand<Unit, Unit> PrintCommand { get; }

    /// <summary>File ▸ Print to PDF…</summary>
    public ReactiveCommand<Unit, Unit> PrintToPdfCommand { get; }

    internal static string PrintDialogTitle => Strings.Print;
    internal static string PrintToPdfTitle => Strings.PrintToPDF;
    internal static string PrintNeedsDocumentMessage => Strings.OpenAPDFBeforePrinting;
    internal static string PrintDeniedAction => Strings.Printing;
    internal static string PrintHighQualityDeniedAction =>
        Strings.PrintingExcisePrintsAtFullQuality;

    private PrintScalingMode _printScaling = PrintScalingMode.ShrinkOversized;

    /// <summary>
    /// Cancels the print job being sent, if any. Windows rasterises and
    /// spools in the background after its dialog closes; closing the window
    /// aborts that job (best effort: the process may exit first, and the
    /// Windows spooler then discards the unfinished job itself).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Borrowed: the print command owns the source in a using and clears this field when it ends.")]
    private CancellationTokenSource? _printCancellation;

    /// <summary>
    /// How printed pages are scaled onto the paper (#1545). Defaults to
    /// shrinking only oversized pages. A Preferences setting.
    /// </summary>
    public PrintScalingMode PrintScaling
    {
        get => _printScaling;
        set => this.RaiseAndSetIfChanged(ref _printScaling, value);
    }

    /// <summary>Print whole pages as pictures (#2374), for a printer that prints letters or shapes wrong. A Preferences setting.</summary>
    public bool PrintAsImage
    {
        get => _printAsImage;
        set => this.RaiseAndSetIfChanged(ref _printAsImage, value);
    }

    private bool _printAsImage;

    /// <summary>
    /// Apply the persisted print-scaling preference on startup. An
    /// unparseable value keeps the default.
    /// </summary>
    public void ApplyPrintScalingPreference(string? printScaling)
    {
        if (Enum.TryParse<PrintScalingMode>(printScaling, out var scaling) && Enum.IsDefined(scaling))
            PrintScaling = scaling;
    }

    /// <summary>
    /// Whether Print… is enabled: a document is open and either restrictions are
    /// not enforced (the default, #2409; excise then prints at full quality) or its
    /// /P flags allow full-quality printing (bits 3 and 12). On a platform without a printer the item stays enabled so the
    /// command can explain why nothing prints.
    /// </summary>
    public bool CanPrint => _host.IsDocumentLoaded &&
        (IsPrintPermitted(_permissions.CurrentDocumentPermissions) || _permissions.IgnoreDocumentPermissions);

    /// <summary>Why Print… is disabled, or null when it is not.</summary>
    public string? PrintDisabledReason =>
        !_host.IsDocumentLoaded ? PrintNeedsDocumentMessage
        : CanPrint ? null
        : Strings.ThisDocumentsSecuritySettingsDoNotAllowPrinting;

    /// <summary>Tooltip for the toolbar Print button: the shortcut, or why it is disabled.</summary>
    public string PrintToolTip =>
        PrintDisabledReason is { } reason
            ? (_host.IsDocumentLoaded ? UiText.Format(Strings.TurnOffDocumentEnforceDocumentRestrictionsToPrint, reason) : reason)
            : (OperatingSystem.IsMacOS() ? Strings.PrintCmdP : Strings.PrintCtrlP);

    /// <summary>Tooltip for Print to PDF: what it leaves out, or why it is disabled.</summary>
    public string PrintToPdfToolTip => PrintToPdfTitle + ": " + (PrintDisabledReason
        ?? Strings.SaveANewPDFWithOnly);

    /// <summary>A print job is being prepared or sent.</summary>
    internal bool IsPrinting => _printCancellation != null;

    /// <summary>Abort a print job still being sent. A no-op when none is.</summary>
    internal void CancelPrintInProgress() => _printCancellation?.Cancel();

    /// <summary>The menu item follows whether a document is open and what /P allows.</summary>
    private void RaiseCanPrintWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IPrintHost.IsDocumentLoaded) or "PdfCoreDocument")
            RaiseCanPrint();
    }

    /// <summary>Print… is the one command whose enablement follows /P (#1545).</summary>
    private void RaiseCanPrintWithPermissions(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentPermissionGate.EnforceDocumentRestrictions))
            RaiseCanPrint();
    }

    private void RaiseCanPrint()
    {
        this.RaisePropertyChanged(nameof(CanPrint));
        this.RaisePropertyChanged(nameof(PrintDisabledReason));
        this.RaisePropertyChanged(nameof(PrintToolTip));
        this.RaisePropertyChanged(nameof(PrintToPdfToolTip));
    }

    private static bool IsPrintPermitted(PdfPermissions permissions) =>
        permissions.Allows(DocumentAction.PrintHighQuality);

    internal async Task PrintAsync()
    {
        _logger.LogInformation("Print command triggered");

        var document = _documentService.GetCurrentDocument();
        if (!_documentService.IsDocumentLoaded || document == null)
        {
            _logger.LogWarning("Cannot print: No document loaded");
            return;
        }

        if (!_permissions.EnsureDocumentPermission(DocumentAction.Print, PrintDeniedAction) ||
            !_permissions.EnsureDocumentPermission(DocumentAction.PrintHighQuality, PrintHighQualityDeniedAction))
        {
            return;
        }

        if (!_printWorkflow.Printer.IsSupported)
        {
            _logger.LogInformation("Print is not supported on this platform");
            await _dialogService.ShowMessageAsync(PrintDialogTitle, _printWorkflow.Printer.UnsupportedReason);
            return;
        }

        DocumentPrintWorkflowResult result;
        using var cancellation = new CancellationTokenSource();
        _printCancellation = cancellation;
        try
        {
            result = await _printWorkflow.PrintAsync(
                await CaptureJobAsync(document),
                new Progress<string>(status => _host.OperationStatus = status),
                cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // #2385: closing the window cancels the job; that is not a print failure.
            _logger.LogInformation("Printing cancelled");
            return;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Printing failed while preparing the print copy");
            await _dialogService.ShowMessageAsync(PrintDialogTitle, UiText.Format(Strings.PrintingFailed, ex.Message));
            return;
        }
#pragma warning restore CA1031
        finally
        {
            _printCancellation = null;
        }

        WarnAboutRedactions(result.RedactionSafety);

        switch (result.Print.Outcome)
        {
            case DocumentPrintOutcome.Failed:
                await _dialogService.ShowMessageAsync(PrintDialogTitle, result.Print.Error ?? Strings.PrintingFailed2);
                break;
            case DocumentPrintOutcome.Printed when _redactionWorkflow.PendingCount > 0:
                _toastService.ShowInfo(
                    Strings.PrintedWithPendingRedactionsApplied,
                    Strings.ThePrintedPagesHaveTheMarked);
                break;
        }
    }

    private async Task<DocumentPrintJob> CaptureJobAsync(PdfDocument document)
    {
        await _documentService.WaitForAllPagesAsync();
        await _host.FinishTypingOnPage(); // #2561: print what is on the screen
        _host.SyncPendingRedactionPages();
        return DocumentPrintJob.Capture(
            document,
            _redactionWorkflow.PendingRedactions,
            _host.TypewriterTextOperations,
            _host.PrintRedactionOptions,
            string.IsNullOrWhiteSpace(_host.DocumentName) ? "excise document" : _host.DocumentName,
            PrintScaling,
            _windowHost,
            PrintAsImage);
    }

    private void WarnAboutRedactions(RedactedCopySafetyReport? report)
    {
        if (report is not { HasWarnings: true })
            return;
        _toastService.ShowWarning(
            Strings.PrintCopyRedactionCheck,
            Strings.PendingRedactionsWereAppliedToThe);
    }

    /// <summary>File > Print to PDF (#2374): a new file with what would be on paper, and nothing else.</summary>
    internal async Task PrintToPdfAsync()
    {
        if (_documentService.GetCurrentDocument() is not { } document || !_documentService.IsDocumentLoaded)
            return;
        if (!_permissions.EnsureDocumentPermission(DocumentAction.Print, PrintDeniedAction) ||
            !_permissions.EnsureDocumentPermission(DocumentAction.PrintHighQuality, PrintHighQualityDeniedAction))
        {
            return;
        }

        var current = _host.CurrentFilePath;
        var path = await _outgoing.PickNewFileAsync(() => _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = PrintToPdfTitle,
            DefaultExtension = "pdf",
            SuggestedFileName = (string.IsNullOrWhiteSpace(current) ? "document" : Path.GetFileNameWithoutExtension(current)) + "_printed.pdf",
            SuggestedStartDirectory = FormFieldActions.SuggestedStartDirectoryOf(current),
            Filters = [FilePickerFilters.Pdf],
        }));
        if (path == null)
            return;

        RedactedCopySafetyReport? safety;
        using var cancellation = new CancellationTokenSource();
        _printCancellation = cancellation;
        try
        {
            safety = await _printWorkflow.SaveAsPdfAsync(
                await CaptureJobAsync(document),
                path,
                _documentService.GetReEncryptionOptions(),
                new Progress<string>(status => _host.OperationStatus = status),
                cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _logger.LogInformation("Print to PDF cancelled");
            return;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Print to PDF failed");
            await _dialogService.ShowMessageAsync(PrintToPdfTitle, UiText.Format(Strings.ThePDFWasNotSaved, ex.Message));
            return;
        }
#pragma warning restore CA1031
        finally
        {
            _printCancellation = null;
        }

        WarnAboutRedactions(safety);
        _toastService.ShowSuccess(
            Strings.PDFSaved,
            _redactionWorkflow.PendingCount > 0
                ? Strings.TheMarkedContentIsNotIn
                : UiText.Format(Strings.SavedToThisDocumentIsNot, Path.GetFileName(path)),
            ToastService.ToastAction.Open(path, _host.OpenSavedFileAsync));
    }
}
