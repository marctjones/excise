using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Signatures;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="CertificateSigningActions"/> needs from the window's view-model: the file, the state
/// of its edits, Save, the click-to-place frame, and opening the signed copy (#2666).
/// </summary>
internal interface ICertificateSigningHost
{
    /// <summary>The PDF on disk that is signed: for an opened image, its converted copy. Empty when there is none.</summary>
    string WorkingFilePath { get; }

    /// <summary>Where the name of the signed copy comes from: for an opened image, the image's own.</summary>
    string SuggestionPath { get; }

    /// <summary>Moves with every edit, undo and redo, so that two equal ones mean the document is as it was.</summary>
    (int, int) EditRevision { get; }

    /// <summary>Write text still being typed on the page, so that it counts as an edit.</summary>
    void FinishTypingOnPage();

    /// <summary>What can be added to the signed file on disk, or why it would break the signatures in it.</summary>
    (FormAnswers? Answers, string? Reason) AnswersForSignedFile();

    /// <summary>The ordinary Save. <paramref name="original"/> is the answer to "replace the file you opened?", or null to ask.</summary>
    Task SaveFileAsync(SaveOverOriginalDecision? original);

    /// <summary>Open the click-to-place frame, on the page shown unless one is named.</summary>
    Task BeginPlacementAsync(PlacementRequest request, int? pageNumber);

    /// <summary>Open a file a command just wrote (#2603), and tell the user when that fails.</summary>
    Task OpenSavedFileAsync(string path);
}
