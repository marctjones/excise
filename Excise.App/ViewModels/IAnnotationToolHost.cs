using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="AnnotationToolModes"/> needs from the window's view-model besides the
/// <see cref="PageTool"/>: the /P gate, and the mode text and armed-tool key the window shows.
/// </summary>
internal interface IAnnotationToolHost
{
    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>Keep the polygon or polyline being clicked out on the page, if there is one.</summary>
    void FinishDrawing();

    /// <summary>Raise <c>CurrentModeText</c> and <c>ArmedAnnotationTool</c> after an armed kind changed.</summary>
    void RaiseArmedToolChanged();
}
