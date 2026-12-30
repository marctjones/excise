using System.Reactive;
using Excise.Core.Document;
using Excise.HiddenContent;
using Microsoft.Extensions.Logging;
using Excise.App.Services.Host;
using Excise.Avalonia.Controls;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// Reveal hidden text: scans the current page for text the PDF still contains but has hidden
/// behind an overlay and publishes it as highlights. Text inside images is not checked:
/// excise has no OCR (#2413). Split out of <c>MainWindowViewModel</c> (#2150); the main view-model keeps
/// forwarding members with the same names, so bindings are unchanged. Everything it needs from
/// the window comes through <see cref="IHiddenTextHost"/>.
/// </summary>
internal sealed class HiddenTextRevealViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly IUiThread _uiThread;
    private readonly IHiddenTextHost _host;

    public HiddenTextRevealViewModel(ILogger logger, IHiddenTextHost host, IUiThread? uiThread = null)
    {
        _uiThread = uiThread ?? AvaloniaUiThread.Instance;
        _logger = logger;
        _host = host;
        ToggleRevealHiddenTextCommand = ReactiveCommand.Create(() => { RevealHiddenText = !RevealHiddenText; });
    }

    public ReactiveCommand<Unit, Unit> ToggleRevealHiddenTextCommand { get; }

    private bool _revealHiddenText;
    private bool _isHiddenTextScanInProgress;
    private CancellationTokenSource? _hiddenTextRefreshCts;

    /// <summary>
    /// When true, scans the current page for hidden-behind-overlay text
    /// and surfaces it through <see cref="HiddenTextHighlights"/>.
    /// </summary>
    public bool RevealHiddenText
    {
        get => _revealHiddenText;
        set
        {
            this.RaiseAndSetIfChanged(ref _revealHiddenText, value);
            RefreshHiddenTextHighlights();
        }
    }

    /// <summary>
    /// Highlights to paint on top of the current page — each entry is a
    /// piece of text that the PDF still contains but has visually hidden
    /// behind an overlay. Coords are in rendered-image pixels at the
    /// current render DPI, top-left origin.
    /// </summary>
    public ObservableCollection<HiddenTextHighlight> HiddenTextHighlights { get; }
        = new();

    public bool IsHiddenTextScanInProgress
    {
        get => _isHiddenTextScanInProgress;
        private set => this.RaiseAndSetIfChanged(ref _isHiddenTextScanInProgress, value);
    }

    internal void RefreshHiddenTextHighlights()
    {
        var previous = Interlocked.Exchange(ref _hiddenTextRefreshCts, null);
        previous?.Cancel();
        HiddenTextHighlights.Clear();
        IsHiddenTextScanInProgress = false;
        if (!_revealHiddenText) return;
        if (!_host.IsDocumentLoaded || string.IsNullOrEmpty(_host.CurrentFilePath)) return;

        var filePath = _host.CurrentFilePath;
        var pageIndex = _host.CurrentPageIndex;
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _hiddenTextRefreshCts, cts)?.Cancel();
        IsHiddenTextScanInProgress = true;

        _ = RefreshHiddenTextHighlightsAsync(filePath, pageIndex, cts);
    }

    private async Task RefreshHiddenTextHighlightsAsync(
        string filePath,
        int pageIndex,
        CancellationTokenSource cts)
    {
        try
        {
            var token = cts.Token;
            await _host.WaitForAllPagesAsync();
            var highlights = await Task.Run(
                () => ScanHiddenTextHighlights(filePath, pageIndex, token),
                token);

            await _uiThread.InvokeAsync(() =>
            {
                if (!IsCurrentHiddenTextScan(cts, filePath, pageIndex))
                    return;

                HiddenTextHighlights.Clear();
                foreach (var highlight in highlights)
                    HiddenTextHighlights.Add(highlight);

                _logger.LogInformation(
                    "Reveal-hidden-text: {Count} leak(s) on page {Page}",
                    HiddenTextHighlights.Count, pageIndex + 1);
            });
        }
        catch (OperationCanceledException)
        {
            // Expected when the user changes page or toggles reveal options.
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Hidden-text scan failed for page {Page}", pageIndex + 1);
        }
#pragma warning restore CA1031
        finally
        {
            if (ReferenceEquals(Volatile.Read(ref _hiddenTextRefreshCts), cts))
            {
                await _uiThread.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(_hiddenTextRefreshCts, cts))
                        return;
                    _hiddenTextRefreshCts = null;
                    IsHiddenTextScanInProgress = false;
                });
            }
            cts.Dispose();
        }
    }

    private static IReadOnlyList<HiddenTextHighlight> ScanHiddenTextHighlights(
        string filePath,
        int pageIndex,
        CancellationToken cancellationToken)
    {
        // Scan fresh from disk so we see exactly what a downstream extractor
        // would see; the in-memory doc may have pending GUI edits we do not
        // want to audit against.
        cancellationToken.ThrowIfCancellationRequested();
        using var doc = PdfDocument.Open(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        if (pageIndex < 0 || pageIndex >= doc.PageCount)
            return Array.Empty<HiddenTextHighlight>();

        var pageNumber = pageIndex + 1;
        var page = doc.GetPage(pageNumber);
        var highlights = new List<HiddenTextHighlight>();

        // Structural — fast, exact characters, never wrong.
        foreach (var h in Excise.HiddenContent.HiddenTextDetector.ScanPage(page, includeVisibleFailedRedactions: true))
        {
            cancellationToken.ThrowIfCancellationRequested();
            highlights.Add(new HiddenTextHighlight(
                h.Text, PdfPageRect.FromContentPoints(pageNumber, h.BoundingBox), h.HiddenBy));
        }

        return highlights;
    }

    private bool IsCurrentHiddenTextScan(
        CancellationTokenSource cts,
        string filePath,
        int pageIndex)
    {
        return !cts.IsCancellationRequested
            && ReferenceEquals(Volatile.Read(ref _hiddenTextRefreshCts), cts)
            && _revealHiddenText
            && _host.CurrentPageIndex == pageIndex
            && string.Equals(_host.CurrentFilePath, filePath, StringComparison.Ordinal);
    }
}
