using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Safety;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The banner over a file that is damaged or looks hostile. When the parser had to repair a document to open it
/// (#2276), it shows the document's <see cref="Excise.Core.Document.PdfDocument.LoadWarnings"/>: what is on screen
/// is excise's reconstruction, and content the damage cut off is not in it; another reader may show the file
/// differently. When <see cref="SafetyScanner"/> finds signs of an attack, it names them. Persistent and closable,
/// like the attachments and XFA notices beside it, because that stays true while the document is open. XAML binds
/// to it directly.
/// </summary>
/// <remarks>
/// The scan reads the file on disk once more, off the UI thread and after the first page is up, so opening doesn't
/// wait for it and it doesn't wait for the open document. It looks at what the file asks a reader to do;
/// <c>excise scan</c> also unpacks everything in it.
/// </remarks>
internal sealed class RepairNoticeViewModel : ViewModelBase, IDisposable
{
    /// <summary>The banner names this many findings; more would cover the page.</summary>
    private const int MaxShown = 2;

    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly SafetyCopyActions _cleaning;
    private readonly IUserDialogService _dialogService;
    private IReadOnlyList<SafetyFinding> _findings = [];
    private bool _isOpen;
    private string _title = string.Empty;
    private string _message = string.Empty;
    private string? _detailsLabel;
    private CancellationTokenSource? _scanCancellation;

    public RepairNoticeViewModel(
        ILogger logger, OpenDocument document, PdfDocumentService documentService, SafetyCopyActions cleaning, IUserDialogService dialogService)
    {
        _logger = logger;
        _document = document;
        _documentService = documentService;
        _cleaning = cleaning;
        _dialogService = dialogService;
    }

    public string Title
    {
        get => _title;
        private set => this.RaiseAndSetIfChanged(ref _title, value);
    }

    /// <summary>Whether the banner is showing; its close button writes false back.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => this.RaiseAndSetIfChanged(ref _isOpen, value);
    }

    /// <summary>What looks hostile, what the parser repaired, and what that means for a redaction.</summary>
    public string Message
    {
        get => _message;
        private set => this.RaiseAndSetIfChanged(ref _message, value);
    }

    /// <summary>The text of the button that lists all findings; null while there are none to list.</summary>
    public string? DetailsLabel
    {
        get => _detailsLabel;
        private set => this.RaiseAndSetIfChanged(ref _detailsLabel, value);
    }

    /// <summary>The scan in progress or last finished; a test awaits it.</summary>
    internal Task Scan { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Show the banner when the document just opened carries load warnings, and again when the scan that starts
    /// here finds something suspicious.
    /// </summary>
    internal void ShowOnOpen()
    {
        Clear();
        if (_document.Pdf is not { } pdf)
            return;
        var repairs = pdf.LoadWarnings.Count == 0 ? null
            : UiText.Format(Strings.OtherReadersMayShowThisFile, string.Join(" ", pdf.LoadWarnings.Distinct()));
        if (repairs != null)
            Show(Strings.DocumentWasRepairedToOpen, repairs);

        // The phone's window has no place for the banner.
        if (OperatingSystem.IsAndroid())
            return;
        var cancellation = _scanCancellation = new CancellationTokenSource();
        Scan = ScanAsync(_document.WorkingPath, _documentService.CurrentUserPassword, repairs, cancellation);
    }

    private async Task ScanAsync(string path, string? password, string? repairs, CancellationTokenSource cancellation)
    {
        try
        {
            var token = cancellation.Token;
            var report = await Task.Run(() =>
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return SafetyScanner.Scan(file, password, SafetyScanDepth.Actions, token);
            }, token);
            if (cancellation.IsCancellationRequested || report.Result != SafetyResult.Suspicious)
                return;
            _logger.LogWarning("The file has signs of an attack: {Kinds}",
                string.Join(", ", report.Findings.Where(f => f.Level == SafetyLevel.Suspicious).Select(f => f.Kind)));
            _findings = report.Findings;
            ShowSuspicious(report.Findings, repairs);
        }
        catch (OperationCanceledException)
        {
            // The document was closed.
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "The scan for signs of an attack failed");
        }
        finally
        {
            if (ReferenceEquals(_scanCancellation, cancellation))
                _scanCancellation = null;
            cancellation.Dispose();
        }
    }

    /// <summary>The banner's button: a copy without what it is about.</summary>
    internal Task SaveCleanedCopyAsync() => _cleaning.SaveAsync(_findings, _document.Pdf is { LoadWarnings.Count: > 0 }, HasXfa);

    /// <summary>Everything the scan found, and what Excise blocks of it.</summary>
    internal Task ShowDetailsAsync() =>
        _dialogService.ShowMessageAsync(Strings.WhatExciseFound, SafetyWords.Details(_findings, HasXfa));

    private bool HasXfa => _document.Pdf is { } pdf && pdf.DetectXfaForm() != PdfXfaFormKind.None;

    /// <summary>What Excise blocked comes first; what it can't block is said to be so.</summary>
    private void ShowSuspicious(IReadOnlyList<SafetyFinding> findings, string? repairs)
    {
        var hasXfa = HasXfa;
        var suspicious = SafetyWords.Suspicious(findings);
        var blocked = suspicious.Where(f => SafetyWords.IsBlocked(f, hasXfa)).ToList();
        var open = suspicious.Except(blocked).ToList();
        var lines = blocked.Take(open.Count > 0 ? MaxShown - 1 : MaxShown).Select(f => f.Text).ToList();
        lines.AddRange(open.Take(MaxShown - lines.Count)
            .Select(f => blocked.Count > 0 ? UiText.Format(Strings.NotBlocked, f.Text) : f.Text));
        if (suspicious.Count > lines.Count)
            lines.Add(UiText.Plural(nameof(Strings.MoreSignsOfAnAttack_Other), suspicious.Count - lines.Count));
        lines.Add(open.Count > 0 ? Strings.BeCarefulWithTheFile : Strings.AnotherProgramMayNotBlockThis);
        if (repairs != null)
            lines.Add(repairs);
        Show(blocked.Count > 0 ? Strings.ExciseBlockedHarmfulContent : Strings.ThisFileMayBeHarmful, string.Join("\n", lines));
        DetailsLabel = Strings.Details;
    }

    private void Show(string title, string message)
    {
        Title = title;
        Message = message;
        IsOpen = true;
    }

    /// <summary>Stop a scan that is running and hide the banner; the document it described is gone or replaced.</summary>
    internal void Clear()
    {
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _scanCancellation = null;
        IsOpen = false;
        _findings = [];
        Title = string.Empty;
        Message = string.Empty;
        DetailsLabel = null;
    }

    /// <summary>The window's session is over; closing its document has already stopped the scan.</summary>
    public void Dispose() => _scanCancellation?.Dispose();
}
