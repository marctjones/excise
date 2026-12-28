namespace Excise.App.ViewModels;

/// <summary>What <see cref="TextCopyActions"/> needs from the window's view-model.</summary>
internal interface ITextCopyHost
{
    /// <summary>The open document's path, read for the whole-page copy.</summary>
    string CurrentFilePath { get; }

    /// <summary>The page on screen, copied whole when nothing is selected.</summary>
    int CurrentPageIndex { get; }
}
