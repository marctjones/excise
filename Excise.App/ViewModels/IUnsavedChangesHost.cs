using System.Threading.Tasks;
using Excise.App.Services;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="UnsavedChangesGuard"/> needs from the window's view-model: whether a document
/// is open, its name for the prompt, and the ordinary Save, which routes an original to a copy
/// (#2381).
/// </summary>
internal interface IUnsavedChangesHost
{
    bool IsDocumentLoaded { get; }

    /// <summary>The open document's file name; empty when it has none.</summary>
    string DocumentName { get; }

    /// <summary>
    /// The ordinary Save. <paramref name="original"/> is the answer to "replace the file you opened?"
    /// when the user already gave it (#2614); without one, Save asks before it replaces an original.
    /// </summary>
    Task SaveFileAsync(SaveOverOriginalDecision? original);
}
