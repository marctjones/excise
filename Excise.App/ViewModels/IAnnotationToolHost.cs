using Excise.Core.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="AnnotationToolModes"/> needs from the window's view-model: the one active tool
/// and the way to change it, the /P gate, and the mode text and armed-tool key the window shows.
/// </summary>
internal interface IAnnotationToolHost
{
    /// <summary>The window's one active tool (#2149).</summary>
    ActiveTool ActiveTool { get; }

    /// <summary><c>true</c> activates <paramref name="tool"/>; <c>false</c> deactivates it only if it is the active one.</summary>
    void SetTool(ActiveTool tool, bool on);

    /// <summary>Make <paramref name="tool"/> the active tool.</summary>
    void SetActiveTool(ActiveTool tool);

    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>Keep the polygon or polyline being clicked out on the page, if there is one.</summary>
    void FinishDrawing();

    /// <summary>Raise <c>CurrentModeText</c> and <c>ArmedAnnotationTool</c> after an armed kind changed.</summary>
    void RaiseArmedToolChanged();
}
