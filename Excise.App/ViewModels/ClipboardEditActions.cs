using System.Reactive;
using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Cut, copy, paste and select-all (#1888, #2643, #1814, #2814). The window
/// says whether the keyboard is in a text box, and does what is asked of that box.
/// </summary>
internal sealed class ClipboardEditActions : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PageTextSelection _selection;
    private readonly AnnotationSelectionActions _annotationSelection;
    private readonly TextCopyActions _textCopy;
    private readonly ContextMenuTarget _contextMenu;
    private readonly PageTool _tool;
    private readonly AnnotationToolModes _annotationTools;
    private bool _canCutFocusedText;
    private bool _canPasteFocusedText;

    internal ClipboardEditActions(
        ILogger logger,
        OpenDocument document,
        PageTextSelection selection,
        AnnotationSelectionActions annotationSelection,
        TextCopyActions textCopy,
        ContextMenuTarget contextMenu,
        PageTool tool,
        AnnotationToolModes annotationTools)
    {
        _logger = logger;
        _document = document;
        _selection = selection;
        _annotationSelection = annotationSelection;
        _textCopy = textCopy;
        _contextMenu = contextMenu;
        _tool = tool;
        _annotationTools = annotationTools;
        ToggleTextSelectionModeCommand = ReactiveCommand.Create(ToggleTextSelectionMode);
        CopyTextCommand = ReactiveCommand.CreateFromTask(CopyAsync);
        SelectAllTextCommand = ReactiveCommand.Create(SelectAllText);
        CutFocusedTextCommand = ReactiveCommand.CreateFromTask(CutAsync);
        PasteFocusedTextCommand = ReactiveCommand.CreateFromTask(PasteAsync);
    }

    public ReactiveCommand<Unit, Unit> ToggleTextSelectionModeCommand { get; }

    public ReactiveCommand<Unit, Unit> CopyTextCommand { get; }

    /// <summary>Select all text on the current or right-clicked page (#1814).</summary>
    public ReactiveCommand<Unit, Unit> SelectAllTextCommand { get; }

    /// <summary>Cut the focused text box's selection (#1888).</summary>
    public ReactiveCommand<Unit, Unit> CutFocusedTextCommand { get; }

    public ReactiveCommand<Unit, Unit> PasteFocusedTextCommand { get; }

    /// <summary>
    /// Whether the currently focused control is an editable text box that Cut can
    /// act on. Set by MainWindow's window-level GotFocus handler; nothing here
    /// ever holds a reference to the control itself (#1888).
    /// </summary>
    public bool CanCutFocusedText
    {
        get => _canCutFocusedText;
        set => this.RaiseAndSetIfChanged(ref _canCutFocusedText, value);
    }

    /// <summary>
    /// Whether an editable text box or form field has focus, so Paste has somewhere to put
    /// text. Set as <see cref="CanCutFocusedText"/> is.
    /// </summary>
    public bool CanPasteFocusedText
    {
        get => _canPasteFocusedText;
        set => this.RaiseAndSetIfChanged(ref _canPasteFocusedText, value);
    }

    /// <summary>Asks the viewer to select all text on the target page (#1814).</summary>
    internal event EventHandler? SelectAllTextRequested;

    /// <summary>Asks the view to cut the focused text box's selection (#1888). Always
    /// invocable, like Undo/Redo: it no-ops if nothing is focused to cut from, and
    /// the Edit menu binds IsEnabled to <see cref="MainWindowViewModel.CanCut"/> separately.</summary>
    internal event EventHandler? CutFocusedTextRequested;

    /// <summary>Asks the view to paste the clipboard into the focused text box. The Edit menu
    /// binds IsEnabled to <see cref="MainWindowViewModel.CanPaste"/>.</summary>
    internal event EventHandler? PasteFocusedTextRequested;

    /// <summary>
    /// Whether Cut and Copy mean the selected annotation: from its right-click menu always, else unless
    /// the keyboard is in a text box.
    /// </summary>
    internal bool ActsOnSelectedAnnotation =>
        _annotationSelection.Selected != null && (_contextMenu.PageNumber > 0 || !CanCutFocusedText);

    internal void CutFocusedText() => CutFocusedTextRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Edit &gt; Cut: the focused text box's selection, else the selected annotation (#2643).</summary>
    internal async Task CutAsync()
    {
        if (ActsOnSelectedAnnotation)
            await _annotationSelection.CutAsync();
        else
            CutFocusedText();
    }

    /// <summary>Copy: the selected annotation (#2643), else the selected text.</summary>
    internal Task CopyAsync() =>
        ActsOnSelectedAnnotation ? _annotationSelection.CopyAsync() : _textCopy.CopyTextAsync();

    /// <summary>Edit &gt; Paste: into the focused text box, else onto the page (#2643).</summary>
    internal async Task PasteAsync()
    {
        if (CanPasteFocusedText && _contextMenu.PageNumber == 0)
            PasteFocusedText();
        else
            await _annotationSelection.PasteAsync();
    }

    internal void PasteFocusedText() => PasteFocusedTextRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Select All Text. Leaves the app in text-selection mode when nothing else is active, so the
    /// Copy command (enabled only in that mode) works on the result.
    /// </summary>
    internal void SelectAllText()
    {
        if (!_document.IsLoaded) return;
        SelectAllTextRequested?.Invoke(this, EventArgs.Empty);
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
            _logger.LogInformation("Select Text Mode pressed while markup-armed: dropping the markup tool, staying in text selection");
            _annotationTools.IsMarkupAnnotationMode = false;
            return;
        }

        _logger.LogInformation("Toggle text selection mode. Current: {Current}", _tool.Is(ActiveTool.TextSelection));
        _tool.Set(ActiveTool.TextSelection, !_tool.Is(ActiveTool.TextSelection));

        if (!_tool.Is(ActiveTool.TextSelection))
        {
            // Clear selection when exiting mode
            _selection.Clear();
        }
    }
}
