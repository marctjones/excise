using Excise.Avalonia.Controls;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The one tool that owns the page's pointer gestures. Exactly one is active at a time, so entering
/// one leaves the previous one by construction (#2149). <see cref="None"/> is plain reading: a drag
/// scrolls the page and no click selects anything. An armed markup annotation is not a tool of its
/// own; it is <see cref="TextSelection"/> with a kind armed (<c>IsMarkupAnnotationMode</c>).
/// </summary>
internal enum ActiveTool
{
    None,
    TextSelection,
    Redaction,
    FormAuthoring,
    Typewriter,
    PathAnnotation,
    StickyNote,
    ShapeAnnotation,
}

internal partial class MainWindowViewModel
{
    private ActiveTool _activeTool;

    /// <summary>The active tool. Set it through <see cref="SetActiveTool"/> or the <c>Is…Mode</c> properties.</summary>
    public ActiveTool ActiveTool => _activeTool;

    /// <summary>
    /// The draw and edit tools: each works on one page at a time, so each forces single-page view
    /// on entry. Text selection is excluded (#815): it works in the continuous reading view.
    /// </summary>
    private static bool IsEditingTool(ActiveTool tool) => tool is not (ActiveTool.None or ActiveTool.TextSelection);

    /// <summary>The <c>Is…Mode</c> setters: <c>true</c> activates <paramref name="tool"/>; <c>false</c> deactivates it only if it is the active one.</summary>
    private void SetTool(ActiveTool tool, bool on)
    {
        if (on)
            SetActiveTool(tool);
        else if (_activeTool == tool)
            SetActiveTool(ActiveTool.None);
    }

    /// <summary>
    /// The only place a tool changes. Switching tools needs no cleanup of the old one by the new one:
    /// there is one value, so the old tool is simply no longer active.
    /// </summary>
    private void SetActiveTool(ActiveTool next)
    {
        var previous = _activeTool;
        if (previous == next)
            return;

        _activeTool = next;

        // Markup is a kind armed on text selection; any other tool drops it.
        if (next != ActiveTool.TextSelection && _isMarkupAnnotationMode)
        {
            _isMarkupAnnotationMode = false;
            this.RaisePropertyChanged(nameof(IsMarkupAnnotationMode));
        }

        if (IsEditingTool(next))
            ViewMode = PdfViewMode.SinglePage;
        else if (IsEditingTool(previous))
            RestoreViewModeFromPreference();

        if (previous == ActiveTool.Typewriter)
            TypewriterStyle.ClearActiveTypewriterOperation(); // #781: hide the style inspector on exit

        RaiseToolChanged(previous);
        RaiseToolChanged(next);
        this.RaisePropertyChanged(nameof(ActiveTool));
        this.RaisePropertyChanged(nameof(InteractionMode));
        this.RaisePropertyChanged(nameof(CurrentModeText));
        this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
        this.RaisePropertyChanged(nameof(IsTypewriterStyleInspectorVisible));
        // The right sidebar's panel selector depends on redaction mode, and so does whether the
        // host shows at all (#1654).
        this.RaisePropertyChanged(nameof(ShowPendingRedactionsPanel));
        this.RaisePropertyChanged(nameof(ShowClipboardHistoryPanel));
        this.RaisePropertyChanged(nameof(ShowRightModePanel));
        this.RaisePropertyChanged(nameof(IsRightSidebarVisible));
    }

    private void RaiseToolChanged(ActiveTool tool)
    {
        switch (tool)
        {
            case ActiveTool.TextSelection: this.RaisePropertyChanged(nameof(IsTextSelectionMode)); break;
            case ActiveTool.Redaction: this.RaisePropertyChanged(nameof(IsRedactionMode)); break;
            case ActiveTool.FormAuthoring: this.RaisePropertyChanged(nameof(IsFormAuthoringMode)); break;
            case ActiveTool.Typewriter: this.RaisePropertyChanged(nameof(IsTypewriterMode)); break;
            case ActiveTool.PathAnnotation: this.RaisePropertyChanged(nameof(IsPathAnnotationMode)); break;
            case ActiveTool.StickyNote: this.RaisePropertyChanged(nameof(IsStickyNoteToolActive)); break;
            case ActiveTool.ShapeAnnotation: this.RaisePropertyChanged(nameof(IsShapeAnnotationMode)); break;
        }
    }
}
