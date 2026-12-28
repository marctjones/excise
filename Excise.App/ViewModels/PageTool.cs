using System;
using Excise.Avalonia.Controls;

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
    Crop,
    CopyArea,
}

/// <summary>
/// Holds the window's <see cref="ActiveTool"/> and changes it. It knows none of the features: the
/// window's view-model listens and does what a change asks of them.
/// </summary>
internal sealed class PageTool
{
    /// <summary>
    /// A tool was asked for, the active one included; <see cref="Active"/> has not changed yet. What
    /// the user was in the middle of on the page ends here.
    /// </summary>
    public event EventHandler? Choosing;

    /// <summary><see cref="Active"/> changed. The argument is the tool that was active before.</summary>
    public event EventHandler<ActiveTool>? Changed;

    public ActiveTool Active { get; private set; }

    public bool Is(ActiveTool tool) => Active == tool;

    /// <summary><c>true</c> activates <paramref name="tool"/>; <c>false</c> deactivates it only if it is the active one.</summary>
    public void Set(ActiveTool tool, bool on)
    {
        if (on)
            Activate(tool);
        else if (Active == tool)
            Activate(ActiveTool.None);
    }

    /// <summary>
    /// The only place a tool changes. Switching tools needs no cleanup of the old one by the new one:
    /// there is one value, so the old tool is simply no longer active.
    /// </summary>
    public void Activate(ActiveTool next)
    {
        Choosing?.Invoke(this, EventArgs.Empty);

        var previous = Active;
        if (previous == next)
            return;

        Active = next;
        Changed?.Invoke(this, previous);
    }

    /// <summary>
    /// The draw and edit tools: each works on one page at a time, so each forces single-page view
    /// on entry. Text selection is excluded (#815): it works in the continuous reading view.
    /// </summary>
    public static bool IsEditing(ActiveTool tool) => tool is not (ActiveTool.None or ActiveTool.TextSelection);

    public bool IsEditing() => IsEditing(Active);

    /// <summary>The gesture the viewer captures for the active tool.</summary>
    public InteractionMode InteractionMode => Active switch
    {
        ActiveTool.Redaction => InteractionMode.Redaction,
        ActiveTool.TextSelection => InteractionMode.TextSelection,
        ActiveTool.FormAuthoring => InteractionMode.FormAuthoring,
        ActiveTool.Typewriter => InteractionMode.Typewriter,
        ActiveTool.PathAnnotation => InteractionMode.PathAnnotation,
        ActiveTool.StickyNote => InteractionMode.StickyNote,
        ActiveTool.ShapeAnnotation => InteractionMode.ShapeAnnotation,
        // #2327: the same gesture, a box with the rest of the page dimmed; only what is done with it differs.
        ActiveTool.Crop or ActiveTool.CopyArea => InteractionMode.Crop,
        _ => InteractionMode.None,
    };
}
