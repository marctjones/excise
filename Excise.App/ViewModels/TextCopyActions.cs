using System;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Encryption;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Edit ▸ Copy and the copy that ends a selection drag. Putting text on the OS clipboard is
/// gated on the document's /P extract bit (#642); the selection itself is not. Excise keeps no
/// record of what was copied (#2469). Moved out of the main view-model (#2381).
/// </summary>
internal sealed class TextCopyActions
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly PdfTextExtractionService _textExtractionService;
    private readonly ITextClipboard _clipboard;
    private readonly ToastService _toastService;
    private readonly DocumentPermissionGate _permissions;
    private readonly ITextCopyHost _host;

    public TextCopyActions(
        ILogger logger,
        PdfDocumentService documentService,
        PdfTextExtractionService textExtractionService,
        ITextClipboard clipboard,
        ToastService toastService,
        DocumentPermissionGate permissions,
        ITextCopyHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _textExtractionService = textExtractionService;
        _clipboard = clipboard;
        _toastService = toastService;
        _permissions = permissions;
        _host = host;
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
        _host.SelectedText = text;
        if (!_permissions.EnsureDocumentPermission(DocumentAction.Extract, "Copying selected text"))
        {
            return;
        }

        await PublishToClipboardAsync(text);
    }

    internal async Task CopyTextAsync()
    {
        _logger.LogInformation("Copy text command triggered");

        if (!_documentService.IsDocumentLoaded || string.IsNullOrEmpty(_host.CurrentFilePath))
        {
            _logger.LogWarning("Cannot copy text: No document loaded");
            return;
        }

        // #642: user-initiated copy is gated on /P bit 5. Internal
        // extraction (search, accessibility tree) is deliberately not.
        if (!_permissions.EnsureDocumentPermission(DocumentAction.Extract, "Copying text"))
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
            if (!string.IsNullOrEmpty(_host.SelectedText))
            {
                textToCopy = _host.SelectedText;
            }
            else
            {
                // No live selection — fall back to whole-page extraction.
                _logger.LogInformation("No live selection; extracting all text from page {PageIndex}", _host.CurrentPageIndex + 1);
                textToCopy = _textExtractionService.ExtractTextFromPage(_host.CurrentFilePath, _host.CurrentPageIndex);
            }

            if (string.IsNullOrEmpty(textToCopy))
            {
                _logger.LogWarning("No text to copy");
                return;
            }

            _host.SelectedText = textToCopy;
            await PublishToClipboardAsync(textToCopy);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error copying text");
            _toastService.ShowError("Failed to copy text", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Copy the given text to the OS clipboard. Excise keeps no record of what was
    /// copied: the text lives only on the system clipboard (#2469).
    /// </summary>
    private async Task PublishToClipboardAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        try
        {
            if (await _clipboard.SetTextAsync(text))
            {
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
