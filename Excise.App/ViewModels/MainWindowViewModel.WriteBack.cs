using System.Threading.Tasks;
using Excise.App.SingleView;

namespace Excise.App.ViewModels;

/// <summary>Saving where the open file is the app's copy of a document kept elsewhere (#2679).</summary>
internal partial class MainWindowViewModel
{
    /// <summary>The app's copies of documents without paths; null where documents have paths.</summary>
    internal OpenedCopies? Copies
    {
        get => WriteBack.Copies;
        set => WriteBack.Copies = value;
    }

    /// <summary>
    /// The copy at <paramref name="path"/> is saved: put it where the document came from. Until that
    /// is done the document counts as unsaved, so nothing closes it without asking.
    /// </summary>
    /// <returns>True when it is there, or belongs nowhere else.</returns>
    internal Task<bool> WriteBackAsync(string path) => WriteBack.WriteBackAsync(path);

    internal Task<bool> ConfirmSaveCopyOfReadOnlyAsync() => WriteBack.ConfirmSaveCopyOfReadOnlyAsync();

    internal Task AbandonSaveAsAsync(string path) => WriteBack.AbandonSaveAsAsync(path);
}
