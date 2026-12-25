using System;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using Microsoft.Extensions.Logging;

namespace Excise.App.SingleView;

/// <summary>
/// The files given to other apps (#2695). Each is a copy in a folder of its own. The other app may
/// read it long after it was picked, as mail does when it sends, so a copy is kept for a day.
/// </summary>
internal sealed class SharedCopies(IContentDocuments documents, ILogger<SharedCopies> logger)
{
    private static readonly TimeSpan Kept = TimeSpan.FromDays(1);

    /// <summary>A path for a copy with this name. There is no file at it yet.</summary>
    internal string NewPath(string name)
    {
        var folder = Path.Combine(documents.ShareFolder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, AttachmentFileNames.ToSafeFileName(name, ordinal: 1));
    }

    /// <summary>Let the user pick an app and give it the copy at <paramref name="path"/>.</summary>
    internal void Share(string path) => documents.Share(path);

    /// <summary>The copy at <paramref name="path"/> will not be shared.</summary>
    internal void Discard(string path) => Delete(Path.GetDirectoryName(path)!);

    /// <summary>Delete the copies made more than a day ago.</summary>
    internal Task TidyAsync() => Task.Run(() =>
    {
        if (!Directory.Exists(documents.ShareFolder))
            return;
        foreach (var folder in Directory.GetDirectories(documents.ShareFolder))
        {
            if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(folder) > Kept)
                Delete(folder);
        }
    });

    private void Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not delete a shared copy");
        }
    }
}
