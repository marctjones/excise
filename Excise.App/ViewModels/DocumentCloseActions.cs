using System;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Closing the open document, and Exit: ask about unsaved changes, close the file, then empty what
/// the window showed of it.
/// </summary>
internal sealed class DocumentCloseActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly PageTool _tool;
    private readonly DocumentOutline _outline;
    private readonly ReadingPlaceActions _readingPlace;
    private readonly DocumentThumbnails _thumbnails;
    private readonly DocumentTextIndexSession _textIndex;
    private readonly DocumentSearchViewModel _search;
    private readonly HiddenTextRevealViewModel _hiddenText;
    private readonly DocumentAttachmentsViewModel _attachments;
    private readonly RepairNoticeViewModel _repairNotice;
    private readonly FormScriptsNoticeViewModel _formScriptsNotice;
    private readonly AnnotationInventory _annotations;
    private readonly PageNavigationViewModel _navigation;
    private readonly DocumentLifecycle _lifecycle;
    private readonly SessionActions _session;
    private readonly IWindowHost _windowHost;
    private readonly IUnsavedChangesPrompt _prompt;
    private readonly IDocumentCloseHost _host;

    internal DocumentCloseActions(
        ILogger logger,
        OpenDocument document,
        PdfDocumentService documentService,
        PageTool tool,
        DocumentOutline outline,
        ReadingPlaceActions readingPlace,
        DocumentThumbnails thumbnails,
        DocumentTextIndexSession textIndex,
        DocumentSearchViewModel search,
        HiddenTextRevealViewModel hiddenText,
        DocumentAttachmentsViewModel attachments,
        RepairNoticeViewModel repairNotice,
        FormScriptsNoticeViewModel formScriptsNotice,
        AnnotationInventory annotations,
        PageNavigationViewModel navigation,
        DocumentLifecycle lifecycle,
        SessionActions session,
        IWindowHost windowHost,
        IUnsavedChangesPrompt prompt,
        IDocumentCloseHost host)
    {
        _logger = logger;
        _document = document;
        _documentService = documentService;
        _tool = tool;
        _outline = outline;
        _readingPlace = readingPlace;
        _thumbnails = thumbnails;
        _textIndex = textIndex;
        _search = search;
        _hiddenText = hiddenText;
        _attachments = attachments;
        _repairNotice = repairNotice;
        _formScriptsNotice = formScriptsNotice;
        _annotations = annotations;
        _navigation = navigation;
        _lifecycle = lifecycle;
        _session = session;
        _windowHost = windowHost;
        _prompt = prompt;
        _host = host;
    }

    /// <summary>
    /// Ctrl+W / File ▸ Close Document. Prompts first when the document has
    /// unsaved changes (#1233) — before this it discarded every pending edit
    /// silently, exactly like the window-close path did.
    /// </summary>
    internal async Task CloseDocumentAsync()
    {
        if (!await _prompt.ConfirmDiscardUnsavedChangesAsync("close this document"))
            return;

        // #1463: with other documents open, closing this one closes its
        // window or tab. The last one keeps the empty window, as before.
        if (_session.SessionHost?.TryCloseSession() == true)
            return;

        CloseDocument();
    }

    internal void CloseDocument()
    {
        _logger.LogInformation("Close document command triggered");
        _textIndex.Cancel();
        _search.Cancel();

        if (!_document.IsLoaded)
        {
            _logger.LogWarning("No document to close");
            return;
        }

        try
        {
            _readingPlace.Save();
            _documentService.CloseDocument();
            _document.ReleaseImage(_document.Image);
            ResetClosedDocumentWorkspaceState();
            PublishClosedDocumentState();

            _logger.LogInformation("Document closed successfully - all state cleared");
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Error closing document");
        }
    }

    private void ResetClosedDocumentWorkspaceState()
    {
        _document.WorkingPath = string.Empty;
        _document.Pdf = null;
        _thumbnails.Reset();

        _host.ClearAreaAndTextSelection();
        // Each feature clears what it keeps about the closed document (#2381).
        _lifecycle.RaiseClosing();

        _host.ClearSearch();

        // #1562: per-document panels the open path refreshes but close never
        // did. Each of these showed the CLOSED document's data afterwards.
        _outline.Clear();
        _attachments.RefreshAttachments(); // no document loaded -> empties the list
        _repairNotice.Clear(); // #2276
        _formScriptsNotice.Clear(); // #2369
        _hiddenText.RefreshHiddenTextHighlights(); // no document loaded -> cancels + empties
        _host.OperationStatus = string.Empty; // e.g. a stale "Indexing for search… 3/10"

        _tool.Set(ActiveTool.Redaction, on: false);
        _tool.Set(ActiveTool.Typewriter, on: false);
        _tool.Set(ActiveTool.FormAuthoring, on: false);
        _tool.Set(ActiveTool.PathAnnotation, on: false);
        _navigation.CurrentPageIndex = 0;
        _navigation.ResetZoomWithoutPersisting();
    }

    private void PublishClosedDocumentState()
    {
        _document.RaisePropertyChanged(nameof(OpenDocument.Name));
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _annotations.Refresh();
        _host.RaiseStatusBarText();
        _document.RaisePropertyChanged(nameof(OpenDocument.IsLoaded));
        _host.RaiseClosedDocumentState();
        _document.RaisePropertyChanged(nameof(OpenDocument.SaveButtonText));
    }

    /// <summary>
    /// File ▸ Exit. Asks about unsaved changes before quitting (#1233).
    /// </summary>
    /// <remarks>
    /// The prompt is issued HERE rather than relying on the window's
    /// <c>Closing</c> handler to catch it. <c>IControlledApplicationLifetime
    /// .Shutdown()</c> is the non-cancellable overload — Avalonia's own docs
    /// reserve cancellation for <c>TryShutdown()</c> — so a quit that went
    /// through <c>Shutdown()</c> could tear the window down regardless of what
    /// <c>Closing</c> decided. Asking first makes the answer independent of
    /// that framework detail, and <c>TryShutdown</c> then keeps the window's
    /// own guard meaningful as a second line rather than a contradiction.
    /// </remarks>
    internal async Task ExitAsync()
    {
        _logger.LogInformation("Exit command triggered");

        // #1463: every open document is reviewed, not only this one.
        if (_session.SessionHost is { } host)
        {
            await host.RequestQuitAsync();
            return;
        }

        if (!await _prompt.ConfirmDiscardUnsavedChangesAsync("quit excise"))
            return;

        _windowHost.RequestShutdown();
    }
}
