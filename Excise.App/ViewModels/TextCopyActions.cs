using System;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Avalonia.Controls;
using Excise.Objects.Encryption;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Edit ▸ Copy and the copy that ends a selection drag. Putting text on the OS clipboard is
/// gated on the document's /P extract bit (#642); the selection itself is not. What was
/// copied is listed in <see cref="CopyHistoryViewModel"/> (#2540). Moved out of the main view-model (#2381).
/// </summary>
internal sealed class TextCopyActions
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly PdfTextExtractionService _textExtractionService;
    private readonly ITextClipboard _clipboard;
    private readonly ToastService _toastService;
    private readonly DocumentPermissionGate _permissions;
    private readonly CopyHistoryViewModel _history;
    private readonly PageTextSelection _selection;
    private readonly OpenDocument _document;
    private readonly PageNavigationViewModel _navigation;

    public TextCopyActions(
        ILogger logger,
        PdfDocumentService documentService,
        PdfTextExtractionService textExtractionService,
        ITextClipboard clipboard,
        ToastService toastService,
        DocumentPermissionGate permissions,
        CopyHistoryViewModel history,
        PageTextSelection selection,
        OpenDocument document,
        PageNavigationViewModel navigation)
    {
        _logger = logger;
        _documentService = documentService;
        _textExtractionService = textExtractionService;
        _clipboard = clipboard;
        _toastService = toastService;
        _permissions = permissions;
        _history = history;
        _selection = selection;
        _document = document;
        _navigation = navigation;
    }

    /// <summary>
    /// Called by the View when the user finishes a text-line selection
    /// drag. The text is already known at the View layer (computed via
    /// letter hit-testing in PdfViewerControl), so we don't need to
    /// re-extract from the rect: publish it as the selection and copy it
    /// to the clipboard.
    /// </summary>
    public async Task SetSelectedTextAndCopyAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        // The in-app selection itself stays available (it powers highlight
        // annotations and search); what /P bit 5 gates is putting the text
        // on the OS clipboard (#642).
        _selection.Text = text;
        if (!_permissions.EnsureDocumentPermission(DocumentAction.Extract, Strings.CopyingSelectedText))
        {
            return;
        }

        await PublishToClipboardAsync(Copied(text), _navigation.CurrentPageIndex + 1);
    }

    /// <summary>
    /// Puts the current selection on the Linux PRIMARY selection (#2391). Silent when copying
    /// is not allowed: a finished selection is not a Copy, so it must not raise a toast.
    /// </summary>
    internal Task PublishPrimarySelectionAsync()
    {
        if (string.IsNullOrEmpty(_selection.Text) || !_permissions.CanCopyContent)
            return Task.CompletedTask;
        return _clipboard.PublishPrimaryTextAsync(() => _selection.Text);
    }

    /// <summary>
    /// The selected text for a drag to another app (#2462), under the same permission as Copy;
    /// null when there is none or it may not leave the document.
    /// </summary>
    internal CopiedText? TextToDrag() =>
        !string.IsNullOrEmpty(_selection.Text) &&
        _permissions.EnsureDocumentPermission(DocumentAction.Extract, Strings.DraggingTextToAnotherApp)
            ? Copied(_selection.Text)
            : null;

    /// <summary>The selection as it leaves the app: with its formatting, or as plain text when that cannot be read.</summary>
    private CopiedText Copied(string selectedText)
    {
        try
        {
            return _selection.Format?.Invoke() is { } formatted
                ? new CopiedText(formatted.Text, formatted)
                : new CopiedText(selectedText, null);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Could not read the selection's formatting; copying plain text only");
            return new CopiedText(selectedText, null);
        }
    }

    internal void ReportDragFailed(Exception ex)
    {
        _logger.LogError(ex, "Dragging the selected text failed");
        _toastService.ShowError(Strings.CouldntDragTheText, ex.Message);
    }

    /// <summary>The Copy History pane's Copy Again (#2540): the entry's text, under the same permission as the first copy.</summary>
    internal async Task CopyAgainAsync(CopyHistoryEntry entry)
    {
        if (_permissions.EnsureDocumentPermission(DocumentAction.Extract, Strings.CopyingText))
            await PublishToClipboardAsync(new CopiedText(entry.Text, null), entry.PageNumber);
    }

    internal async Task CopyTextAsync()
    {
        _logger.LogInformation("Copy text command triggered");

        if (!_documentService.IsDocumentLoaded || string.IsNullOrEmpty(_document.WorkingPath))
        {
            _logger.LogWarning("Cannot copy text: No document loaded");
            return;
        }

        // #642: user-initiated copy is gated on /P bit 5. Internal
        // extraction (search, accessibility tree) is deliberately not.
        if (!_permissions.EnsureDocumentPermission(DocumentAction.Extract, Strings.CopyingText))
        {
            return;
        }

        try
        {
            string textToCopy;

            // Letter-walk selection (PdfViewerControl.OnInteractionLayerPointerReleased)
            // already populated SelectedText with the exact text the user
            // dragged over. Use it directly. The earlier rect-based path
            // re-extracted from the selection's bounding box, which silently
            // grabbed extra glyphs from neighbouring lines/columns when
            // the bbox extended past the actual selection — the user's
            // "Ctrl+C copies wrong text" bug.
            if (!string.IsNullOrEmpty(_selection.Text))
            {
                textToCopy = _selection.Text;
            }
            else
            {
                // No live selection — fall back to whole-page extraction.
                _logger.LogInformation("No live selection; extracting all text from page {PageIndex}", _navigation.CurrentPageIndex + 1);
                textToCopy = _document.ReadPageText(_textExtractionService, _navigation.CurrentPageIndex);
            }

            if (string.IsNullOrEmpty(textToCopy))
            {
                _logger.LogWarning("No text to copy");
                return;
            }

            // Another text than the selected one drops the selection's formatting.
            _selection.Text = textToCopy;
            await PublishToClipboardAsync(Copied(textToCopy), _navigation.CurrentPageIndex + 1);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error copying text");
            _toastService.ShowError(Strings.FailedToCopyText, ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Copy the given text to the OS clipboard and, once it is there, list it in the copy history.
    /// </summary>
    private async Task PublishToClipboardAsync(CopiedText copied, int pageNumber)
    {
        var text = copied.Text;
        if (string.IsNullOrEmpty(text)) return;

        try
        {
            if (await _clipboard.SetTextAsync(copied))
            {
                _history.Record(text, pageNumber);
                _logger.LogInformation("✓ Copied {Length} characters to clipboard", text.Length);
            }
            else
            {
                _logger.LogWarning("OS clipboard unavailable; text was not copied");
            }
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set OS clipboard");
        }
#pragma warning restore CA1031
    }
}
