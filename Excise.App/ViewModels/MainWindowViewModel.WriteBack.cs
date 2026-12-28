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
}
