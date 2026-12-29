using Excise.App.Services;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>Jumping from an outline row, and the current page's extracted text.</summary>
internal sealed class OutlineJumpActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PageNavigationViewModel _navigation;
    private readonly PdfTextExtractionService _textExtraction;

    internal OutlineJumpActions(
        ILogger logger,
        OpenDocument document,
        PageNavigationViewModel navigation,
        PdfTextExtractionService textExtraction)
    {
        _logger = logger;
        _document = document;
        _navigation = navigation;
        _textExtraction = textExtraction;
    }

    internal void JumpToOutline(Models.OutlineNode? node)
    {
        if (node == null)
        {
            _logger.LogDebug("JumpToOutline: null node");
            return;
        }
        if (node.PageNumber == null)
        {
            _logger.LogInformation("JumpToOutline: '{Title}' has no resolvable page",
                Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(node.Title));
            return;
        }
        var idx = node.PageNumber.Value - 1;
        if (idx < 0 || idx >= _document.PageCount)
        {
            _logger.LogWarning("JumpToOutline: page {Page} out of range", node.PageNumber);
            return;
        }
        _logger.LogInformation("JumpToOutline: '{Title}' → page {Page}",
            Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(node.Title), node.PageNumber);
        _navigation.JumpTo(idx, node.DestinationLeft, node.DestinationTop);
    }

    internal string CurrentPageText
    {
        get
        {
            if (_document.Pdf == null || _navigation.CurrentPageIndex < 0 || _navigation.CurrentPageIndex >= _document.PageCount)
                return string.Empty;

            try
            {
                var text = _textExtraction.ExtractTextFromPage(_document.WorkingPath, _navigation.CurrentPageIndex);
                return text ?? string.Empty;
            }
            catch (System.Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                _logger.LogWarning(ex, "Failed to extract text from page {PageIndex}", _navigation.CurrentPageIndex);
                return string.Empty;
            }
        }
    }
}
