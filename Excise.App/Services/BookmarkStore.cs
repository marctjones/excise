using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Excise.App.ViewModels;
using Excise.Core.IO;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>What <c>bookmarks.json</c> holds (#2379): each file's bookmarks, by path.</summary>
internal sealed class BookmarkFile
{
    public List<BookmarkedDocument> Documents { get; set; } = [];
}

/// <summary>One file's bookmarks.</summary>
internal sealed class BookmarkedDocument
{
    public string Path { get; set; } = string.Empty;
    public List<StoredBookmark> Bookmarks { get; set; } = [];
}

/// <summary>A 1-based page and the reader's name for it, empty for none.</summary>
internal sealed record StoredBookmark(int Page, string Name);

/// <summary>
/// The reader's own bookmarks on disk (#2379). A file of their own and not <c>window.json</c>:
/// that one forgets a document that is not there right now (an unplugged drive) and keeps only the
/// last 50, which suits a scroll position but would lose what the reader wrote.
/// </summary>
/// <remarks>Failures are logged and never stop an open; a file that cannot be read is set aside, not overwritten.</remarks>
internal sealed class BookmarkStore(ILogger<BookmarkStore> logger)
{
    private static readonly object StoreLock = new();

    private static string FilePath => AppPaths.BookmarksPath;

    /// <summary>The bookmarks of the PDF at <paramref name="documentPath"/>, or none.</summary>
    public IReadOnlyList<StoredBookmark> Load(string documentPath)
    {
        lock (StoreLock)
            return Find(Read(), documentPath)?.Bookmarks ?? [];
    }

    /// <summary>Replace the bookmarks of the PDF at <paramref name="documentPath"/>. False when they could not be written.</summary>
    public bool Save(string documentPath, IReadOnlyList<StoredBookmark> bookmarks)
    {
        try
        {
            lock (StoreLock)
            {
                var file = Read();
                var document = Find(file, documentPath);
                if (document == null && bookmarks.Count == 0)
                    return true;
                if (document != null)
                    file.Documents.Remove(document);
                if (bookmarks.Count > 0)
                    file.Documents.Add(new BookmarkedDocument { Path = Path.GetFullPath(documentPath), Bookmarks = [.. bookmarks] });
                AtomicFileReplace.Write(FilePath, stream =>
                    JsonSerializer.Serialize(stream, file, ExciseJsonContext.Default.BookmarkFile));
            }
            return true;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not save the bookmarks");
            return false;
        }
    }

    private static BookmarkedDocument? Find(BookmarkFile file, string documentPath) =>
        file.Documents.FirstOrDefault(d => EditingStateText.SamePath(d.Path, documentPath));

    private BookmarkFile Read()
    {
        if (!File.Exists(FilePath))
            return new BookmarkFile();
        try
        {
            using var stream = File.OpenRead(FilePath);
            return JsonSerializer.Deserialize(stream, ExciseJsonContext.Default.BookmarkFile) ?? new BookmarkFile();
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "The bookmarks file is damaged; keeping it aside");
            File.Move(FilePath, FilePath + ".damaged", overwrite: true);
            return new BookmarkFile();
        }
    }
}
