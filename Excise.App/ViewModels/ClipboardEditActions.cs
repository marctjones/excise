using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Cut, copy, paste and select-all (#1888, #2643, #1814, #2814). The view-model
/// keeps the command names and the focus flags the window sets.
/// </summary>
internal sealed class ClipboardEditActions
{
    private readonly MainWindowViewModel _vm;
    private readonly PageTextSelection _selection;
    private readonly PageTool _tool;
    private readonly AnnotationToolModes _annotationTools;

    internal ClipboardEditActions(MainWindowViewModel vm, PageTextSelection selection, PageTool tool, AnnotationToolModes annotationTools)
    {
        _vm = vm;
        _selection = selection;
        _tool = tool;
        _annotationTools = annotationTools;
    }

    internal void CutFocusedText() => _vm.RaiseCutFocusedTextRequested();

    /// <summary>Edit &gt; Cut: the focused text box's selection, else the selected annotation (#2643).</summary>
    internal async Task CutAsync()
    {
        if (_vm.ActsOnSelectedAnnotation)
            await _vm.AnnotationSelection.CutAsync();
        else
            CutFocusedText();
    }

    /// <summary>Copy: the selected annotation (#2643), else the selected text.</summary>
    internal Task CopyAsync() =>
        _vm.ActsOnSelectedAnnotation ? _vm.AnnotationSelection.CopyAsync() : _vm.TextCopy.CopyTextAsync();

    /// <summary>Edit &gt; Paste: into the focused text box, else onto the page (#2643).</summary>
    internal async Task PasteAsync()
    {
        if (_vm.CanPasteFocusedText && _vm.ContextMenuPageNumber == 0)
            PasteFocusedText();
        else
            await _vm.AnnotationSelection.PasteAsync();
    }

    internal void PasteFocusedText() => _vm.RaisePasteFocusedTextRequested();

    /// <summary>
    /// Select All Text. Leaves the app in text-selection mode when nothing else is active, so the
    /// Copy command (enabled only in that mode) works on the result.
    /// </summary>
    internal void SelectAllText()
    {
        if (!_vm._documentService.IsDocumentLoaded) return;
        _vm.RaiseSelectAllTextRequested();
    }

    /// <summary>
    /// The page is what Select All acts on. On macOS the menu's ⌘A reaches the command even while a
    /// form field has the focus, and then the field's own text is what the user means.
    /// </summary>
    internal void SelectAllPageText(Action select)
    {
        if (_tool.InteractionMode == Excise.Avalonia.Controls.InteractionMode.None && !_tool.Is(ActiveTool.TextSelection))
            _tool.Activate(ActiveTool.TextSelection);
        select();
    }

    internal void ToggleTextSelectionMode()
    {
        // Markup mode (#1792 follow-up) is the one mode that REUSES this
        // flag rather than turning it off — arming Highlight etc. sets
        // IsTextSelectionMode = true, same as plain "Select Text Mode"
        // would. So a plain toggle here, while markup is armed, would flip
        // an ALREADY-true flag to false and exit text interaction entirely,
        // not "drop back to plain selection" — the read a user pressing
        // Select Text Mode while a markup tool is active actually wants.
        if (_annotationTools.IsMarkupAnnotationMode)
        {
            _vm._logger.LogInformation("Select Text Mode pressed while markup-armed: dropping the markup tool, staying in text selection");
            _annotationTools.IsMarkupAnnotationMode = false;
            return;
        }

        _vm._logger.LogInformation("Toggle text selection mode. Current: {Current}", _tool.Is(ActiveTool.TextSelection));
        _tool.Set(ActiveTool.TextSelection, !_tool.Is(ActiveTool.TextSelection));

        if (!_tool.Is(ActiveTool.TextSelection))
        {
            // Clear selection when exiting mode
            _selection.Clear();
        }
    }
}
