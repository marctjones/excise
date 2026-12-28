using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>Jumping from an outline row, and the current page's extracted text.</summary>
internal sealed class OutlineJumpActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;

    internal OutlineJumpActions(MainWindowViewModel vm, OpenDocument document)
    {
        _vm = vm;
        _document = document;
    }

    internal void JumpToOutline(Models.OutlineNode? node)
    {
        if (node == null)
        {
            _vm._logger.LogDebug("JumpToOutline: null node");
            return;
        }
        if (node.PageNumber == null)
        {
            _vm._logger.LogInformation("JumpToOutline: '{Title}' has no resolvable page",
                Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(node.Title));
            return;
        }
        var idx = node.PageNumber.Value - 1;
        if (idx < 0 || idx >= _document.PageCount)
        {
            _vm._logger.LogWarning("JumpToOutline: page {Page} out of range", node.PageNumber);
            return;
        }
        _vm._logger.LogInformation("JumpToOutline: '{Title}' → page {Page}",
            Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(node.Title), node.PageNumber);
        _vm.Navigation.JumpTo(idx);
    }

    internal string CurrentPageText
    {
        get
        {
            if (_document.Pdf == null || _vm.CurrentPageIndex < 0 || _vm.CurrentPageIndex >= _document.PageCount)
                return string.Empty;

            try
            {
                var text = _vm.TextExtraction.ExtractTextFromPage(_document.WorkingPath, _vm.CurrentPageIndex);
                return text ?? string.Empty;
            }
            catch (System.Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                _vm._logger.LogWarning(ex, "Failed to extract text from page {PageIndex}", _vm.CurrentPageIndex);
                return string.Empty;
            }
        }
    }
}
