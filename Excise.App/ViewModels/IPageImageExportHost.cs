namespace Excise.App.ViewModels;

/// <summary>What <see cref="PageImageExportActions"/> needs from the window's view-model.</summary>
internal interface IPageImageExportHost
{
    /// <summary>The page the export acts on: the selected page, else the page on screen.</summary>
    int CommandTargetPageIndex { get; }

    /// <summary>The open document's path; the suggested file name comes from it.</summary>
    string CurrentFilePath { get; }
}
