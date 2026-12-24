using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Excise.App.Services;

namespace Excise.App.SingleView;

/// <summary>
/// The app's private copy of a document that came without a path, as Android's do. It stands in
/// until such a document is opened and saved where it is (#2679). It outlives the app, so the
/// document is there again after a restart; the next one opened takes its place.
/// </summary>
internal static class OpenedCopies
{
    private static string Root => Path.Combine(AppPaths.DataDir, "opened");

    /// <summary>
    /// Whether <paramref name="path"/> is such a copy. Saving over it would leave the user's own
    /// document as it was, so Save must ask for a file instead.
    /// </summary>
    internal static bool Owns(string path) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Copy <paramref name="file"/> in, and delete the copies made before it.</summary>
    internal static async Task<string> CopyInAsync(IStorageFile file)
    {
        // A folder of its own, so the document keeps its name.
        var folder = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, AttachmentFileNames.ToSafeFileName(file.Name, ordinal: 1));

        await using (var source = await file.OpenReadAsync())
        await using (var target = File.Create(path))
            await source.CopyToAsync(target);

        // The document still on screen may be one of these. Android keeps an open file readable
        // after it is deleted, and this one is about to be replaced.
        foreach (var other in Directory.GetDirectories(Root))
        {
            if (other != folder)
                Directory.Delete(other, recursive: true);
        }
        return path;
    }
}
