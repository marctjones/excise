using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Services.Printing;
using Excise.Core.Encryption;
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
/// explanation.
/// </summary>
internal partial class MainWindowViewModel
{
    internal const string PrintDialogTitle = "Print";
    internal const string PrintNeedsDocumentMessage = "Open a PDF before printing.";
    internal const string PrintDeniedAction = "Printing";
    internal const string PrintHighQualityDeniedAction =
        "Printing (excise prints at full quality and cannot produce the degraded output this document allows)";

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
    public bool CanPrint => IsDocumentLoaded && (IsPrintPermitted(CurrentDocumentPermissions) || IgnoreDocumentPermissions);

    /// <summary>Why Print… is disabled, or null when it is not.</summary>
    public string? PrintDisabledReason =>
        !IsDocumentLoaded ? PrintNeedsDocumentMessage
        : CanPrint ? null
        : "This document's security settings do not allow printing.";

    /// <summary>Tooltip for the toolbar Print button: the shortcut, or why it is disabled.</summary>
    public string PrintToolTip =>
        PrintDisabledReason is { } reason
            ? (IsDocumentLoaded ? reason + " Turn off Document > Enforce Document Restrictions to print anyway." : reason)
            : (OperatingSystem.IsMacOS() ? "Print (Cmd+P)" : "Print (Ctrl+P)");

    /// <summary>Abort a print job still being sent. A no-op when none is.</summary>
    internal void CancelPrintInProgress() => _printCancellation?.Cancel();

    private static bool IsPrintPermitted(PdfPermissions permissions) =>
        permissions.Allows(DocumentAction.PrintHighQuality);

    private void RaiseCanPrintWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(PdfCoreDocument))
        {
            this.RaisePropertyChanged(nameof(CanPrint));
            this.RaisePropertyChanged(nameof(PrintDisabledReason));
            this.RaisePropertyChanged(nameof(PrintToolTip));
            RaiseContentPermissionsChanged();   // #1816: the context menu's Copy/annotate items follow /P too
        }
    }

    private async Task PrintAsync()
    {
        _logger.LogInformation("Print command triggered");

        var document = _documentService.GetCurrentDocument();
        if (!_documentService.IsDocumentLoaded || document == null)
        {
            _logger.LogWarning("Cannot print: No document loaded");
            await _dialogService.ShowMessageAsync(PrintDialogTitle, PrintNeedsDocumentMessage);
            return;
        }

        if (!EnsureDocumentPermission(DocumentAction.Print, PrintDeniedAction) ||
            !EnsureDocumentPermission(DocumentAction.PrintHighQuality, PrintHighQualityDeniedAction))
        {
            return;
        }

        if (!_printWorkflow.Printer.IsSupported)
        {
            _logger.LogInformation("Print is not supported on this platform");
            await _dialogService.ShowMessageAsync(PrintDialogTitle, _printWorkflow.Printer.UnsupportedReason);
            return;
        }

        SyncPendingRedactionPages();
        DocumentPrintWorkflowResult result;
        using var cancellation = new CancellationTokenSource();
        _printCancellation = cancellation;
        try
        {
            result = await _printWorkflow.PrintAsync(DocumentPrintJob.Capture(
                document,
                RedactionWorkflow.PendingRedactions,
                TypewriterTextOperations,
                RedactionPreferences.ToOptions(),
                string.IsNullOrWhiteSpace(DocumentName) ? "excise document" : DocumentName,
                PrintScaling,
                _windowHost.MainWindow),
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
            await _dialogService.ShowMessageAsync(PrintDialogTitle, $"Printing failed: {ex.Message}");
            return;
        }
#pragma warning restore CA1031
        finally
        {
            _printCancellation = null;
        }

        if (result.RedactionSafety is { HasWarnings: true })
        {
            _toastService.ShowWarning(
                "Print copy redaction check",
                "Pending redactions were applied to the printed copy, but the redaction check reported " +
                "warnings. Review them with Apply All before sharing the document.");
        }

        switch (result.Print.Outcome)
        {
            case DocumentPrintOutcome.Failed:
                await _dialogService.ShowMessageAsync(PrintDialogTitle, result.Print.Error ?? "Printing failed.");
                break;
            case DocumentPrintOutcome.Printed when RedactionWorkflow.PendingCount > 0:
                _toastService.ShowInfo(
                    "Printed with pending redactions applied",
                    "The printed pages have the marked content removed. The document itself is unchanged until you apply the redactions.");
                break;
        }
    }
}
