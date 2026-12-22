using System;

namespace Excise.App.Services;

/// <summary>
/// Pages dragged out of the thumbnails (#2462), as the PDF that a folder, another app or another
/// Excise window receives. It is kept until the app exits once something took it, because the
/// receiver may still be copying it when the drag ends.
/// </summary>
internal sealed class DraggedPages(string fileName) : IDisposable
{
    private const string FolderPrefix = "excise-pages-";
    private readonly PrivateTempFile _file = new(FolderPrefix, fileName);

    public string Path => _file.Path;

    /// <summary>
    /// Whether a dropped file is one of these, from this or another running Excise. It must not be
    /// opened as a document: it goes away, and edits saved to it would go with it.
    /// </summary>
    public static bool IsOne(string path) =>
        System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path))?
            .StartsWith(FolderPrefix, StringComparison.Ordinal) == true;

    public void Dispose() => _file.Dispose();
}
