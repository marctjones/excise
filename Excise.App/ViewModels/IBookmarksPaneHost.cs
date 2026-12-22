using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="BookmarksPaneViewModel"/> needs from the window's view-model.</summary>
internal interface IBookmarksPaneHost
{
    string CurrentFilePath { get; }

    PdfDocument? PdfCoreDocument { get; }

    int CurrentPageIndex { get; }

    /// <summary>Go to a 0-based page as a jump, so Go Back returns (#2314).</summary>
    void JumpToPage(int pageIndex);

    /// <summary>A 1-based page's label, or its number when it has none (#2315).</summary>
    string PageLabel(int pageNumber);

    /// <summary>Pages were added, removed, moved or edited since the file was last saved.</summary>
    bool HasUnsavedPageChanges { get; }
}
