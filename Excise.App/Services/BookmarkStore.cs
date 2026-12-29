using System.Collections.Generic;
using System.IO;
using System.Linq;
using Excise.App.ViewModels;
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
/// that one keeps only the last 50 documents, which suits a scroll position but would lose what the reader wrote.
/// </summary>
/// <remarks>Failures are logged and never stop an open; a file that cannot be read is set aside, not overwritten.</remarks>
internal sealed class BookmarkStore(ILogger<BookmarkStore> logger)
{
    private readonly SavedList<BookmarkFile, BookmarkedDocument> _list = new(
        "the bookmarks", () => AppPaths.BookmarksPath, ExciseJsonContext.Default.BookmarkFile,
        file => file.Documents, logger);

    /// <summary>The bookmarks of the PDF at <paramref name="documentPath"/>, or none.</summary>
    public IReadOnlyList<StoredBookmark> Load(string documentPath) =>
        Find(_list.Read(), documentPath)?.Bookmarks ?? [];

    /// <summary>Replace the bookmarks of the PDF at <paramref name="documentPath"/>. False when they could not be written.</summary>
    public bool Save(string documentPath, IReadOnlyList<StoredBookmark> bookmarks) => _list.Change(documents =>
    {
        var document = Find(documents, documentPath);
        if (document == null && bookmarks.Count == 0)
            return false;
        if (document != null)
            documents.Remove(document);
        if (bookmarks.Count > 0)
            documents.Add(new BookmarkedDocument { Path = Path.GetFullPath(documentPath), Bookmarks = [.. bookmarks] });
        return true;
    });

    private static BookmarkedDocument? Find(IReadOnlyList<BookmarkedDocument> documents, string documentPath) =>
        documents.FirstOrDefault(d => EditingStateText.SamePath(d.Path, documentPath));
}
