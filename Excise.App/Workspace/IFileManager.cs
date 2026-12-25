namespace Excise.App.Workspace;

/// <summary>The system's file manager: Finder, Explorer or the desktop's own.</summary>
internal interface IFileManager
{
    /// <summary>Open the file's folder with the file selected. A failure is only logged.</summary>
    void Reveal(string path);
}

/// <summary>For a system where the app has no folders to show.</summary>
internal sealed class NoFileManager : IFileManager
{
    public void Reveal(string path)
    {
    }
}
