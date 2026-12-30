using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Services;
using Microsoft.Extensions.Logging;

namespace Excise.App.SingleView;

/// <summary>
/// The app's own copies of documents that have no path (#2679). The app opens and saves the copy
/// as it does any file, and <see cref="WriteBackAsync"/> then puts what was saved where the
/// document came from.
/// </summary>
/// <remarks>
/// <para>
/// A document without a path cannot be replaced in one step, so writing it back can leave it cut
/// short. The copy is complete before that starts, and a mark on disk says the write has not
/// finished. A copy with the mark is never read again from its source or deleted; the app opens it
/// at the next start with its changes still to be saved.
/// </para>
/// <para>
/// On disk: <c>opened/ID/name.pdf</c> is the copy, <c>opened/ID.address</c> says where it came
/// from, and <c>opened/ID.unfinished</c> is the mark. A recent file keeps only its address.
/// </para>
/// </remarks>
internal sealed class OpenedCopies(IContentDocuments documents, ILogger<OpenedCopies> logger)
{
    private sealed record Source(string Path, string Address, bool Kept);

    private readonly object _writing = new();
    private readonly HashSet<string> _writable = [];
    private string? _latest;

    /// <summary>
    /// The paths of the documents open now. Their copies are not read again from where they came:
    /// a document with changes would be saved over what is new there, unseen.
    /// </summary>
    internal Func<IReadOnlyCollection<string>> InUse { get; set; } = static () => [];

    private static string Root => Path.Combine(AppPaths.DataDir, "opened");

    /// <summary>Whether <paramref name="path"/> is one of these copies, or was.</summary>
    internal static bool Owns(string path) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Whether a recent file can be tried: it is there, or may be where it came from.</summary>
    internal static bool CanReopen(string path) => Owns(path) ? IsKept(path) : File.Exists(path);

    /// <summary>Whether <paramref name="path"/> can be read from its source again after a restart.</summary>
    internal static bool IsKept(string path) => ReadSource(path) is { Kept: true };

    internal static bool IsUnfinished(string path) => Owns(path) && File.Exists(Beside(path, ".unfinished"));

    /// <summary>The copies whose last save did not reach their source.</summary>
    internal static IReadOnlyList<string> FindUnfinished() =>
        Sources().Select(s => s.Path).Where(path => IsUnfinished(path) && File.Exists(path)).ToList();

    /// <summary>Whether <paramref name="path"/> is a copy whose source takes no changes.</summary>
    internal bool IsReadOnly(string path)
    {
        lock (_writable)
            return Owns(path) && !_writable.Contains(path);
    }

    /// <summary>Copy the document at <paramref name="address"/> in, and return the copy's path.</summary>
    internal Task<string> CopyInAsync(string address)
    {
        var inUse = InUse();
        return Task.Run(() => CopyIn(address, inUse));
    }

    private string CopyIn(string address, IReadOnlyCollection<string> inUse)
    {
        var name = documents.NameOf(address);
        // The same document again takes the same place, so the recent files list it once.
        var path = Sources().FirstOrDefault(s => s.Address == address && Path.GetFileName(s.Path) == SafeName(name))?.Path
            ?? NewPath(name);
        Remember(path, address);
        if (!IsUnfinished(path) && !inUse.Contains(path))
            Fetch(address, path);
        return path;
    }

    /// <summary>
    /// A path for a document about to be saved to <paramref name="address"/>. There is no file at
    /// it yet: the save makes it.
    /// </summary>
    internal Task<string> NewForAsync(string address) => Task.Run(() =>
    {
        var path = NewPath(documents.NameOf(address));
        Remember(path, address);
        return path;
    });

    /// <summary>The save that <see cref="NewForAsync"/> was for did not happen.</summary>
    internal Task AbandonAsync(string path) => Task.Run(() =>
    {
        if (ReadSource(path) is not { } source || File.Exists(path))
            return;
        DeleteIfEmpty(source.Address);
        Delete(source);
    });

    private void DeleteIfEmpty(string address)
    {
        try
        {
            documents.DeleteIfEmpty(address);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not delete the empty document made for a save");
        }
    }

    /// <summary>Whether a document that is open now came from <paramref name="address"/>.</summary>
    internal bool IsInUse(string address)
    {
        var inUse = InUse();
        return Sources().Any(source => source.Address == address && inUse.Contains(source.Path));
    }

    /// <summary>
    /// Put the file at <paramref name="path"/>, which <see cref="NewForAsync"/> gave, where the user wants it, and keep
    /// no copy: it is not a document to open. When that fails, no later start tries again.
    /// </summary>
    internal Task DeliverAsync(string path) => Task.Run(() =>
    {
        lock (_writing)
        {
            var source = ReadSource(path) ?? throw new IOException(Strings.NothingSaysWhereThisFileBelongs);
            var opened = false;
            try
            {
                using var content = File.OpenRead(path);
                documents.Write(source.Address, content, () => opened = true);
            }
            catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
            {
                if (!opened)
                    DeleteIfEmpty(source.Address);
                throw new IOException(ex.Message, ex);
            }
            finally
            {
                Delete(source);
            }
        }
    });

    /// <summary>
    /// Read the document from its source again, which may have changed since. False when it could
    /// not be read; an earlier copy is then left as it was.
    /// </summary>
    internal Task<bool> RefreshAsync(string path)
    {
        var inUse = InUse();
        return Task.Run(() => Refresh(path, inUse));
    }

    private bool Refresh(string path, IReadOnlyCollection<string> inUse)
    {
        if (ReadSource(path) is not { } source)
            return false;
        try
        {
            NoteWhetherWritable(source);
            if (!IsUnfinished(path) && !inUse.Contains(path))
                Fetch(source.Address, path);
            return true;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not read a document from its source again");
            return false;
        }
    }

    /// <summary>Put the saved copy at <paramref name="path"/> where the document came from.</summary>
    /// <exception cref="IOException">It is not there, or not all of it. The copy is.</exception>
    internal Task WriteBackAsync(string path) => Task.Run(() =>
    {
        lock (_writing)
        {
            var source = ReadSource(path) ?? throw new IOException(Strings.NothingSaysWhereThisDocumentCame);
            var mark = Beside(path, ".unfinished");
            var wasUnfinished = File.Exists(mark);
            var opened = false;
            try
            {
                using var content = File.OpenRead(path);
                File.WriteAllText(mark, string.Empty);
                documents.Write(source.Address, content, () => opened = true);
            }
            catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
            {
                // Never opened for writing, so the source is as it was before.
                if (!opened && !wasUnfinished)
                    File.Delete(mark);
                throw new IOException(ex.Message, ex);
            }
            File.Delete(mark);
        }
    });

    /// <summary>What the copy at <paramref name="path"/> held has been saved somewhere else.</summary>
    internal static void ForgetUnfinished(string path)
    {
        if (Owns(path))
            File.Delete(Beside(path, ".unfinished"));
    }

    /// <summary>
    /// Delete the copies nothing needs. A recent file keeps its address, and is copied in again
    /// when it is opened. The newest copy stays too: it may be about to be opened.
    /// </summary>
    internal void Tidy(IReadOnlyCollection<string> open, IReadOnlyCollection<string> recent)
    {
        foreach (var source in Sources())
        {
            if (open.Contains(source.Path) || source.Path == _latest || IsUnfinished(source.Path))
                continue;
            if (source.Kept && recent.Contains(source.Path))
                DeleteFolder(source.Path);
            else
                Delete(source);
        }
    }

    private void Delete(Source source)
    {
        DeleteFolder(source.Path);
        File.Delete(Beside(source.Path, ".address"));
        if (source.Kept && !Sources().Any(other => other.Address == source.Address))
            documents.Forget(source.Address);
    }

    private static void DeleteFolder(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    private static string NewPath(string name) => Path.Combine(Root, Guid.NewGuid().ToString("N"), SafeName(name));

    private static string SafeName(string name) => AttachmentFileNames.ToSafeFileName(name, ordinal: 1);

    private void Remember(string path, string address)
    {
        _latest = path;
        // A folder of its own, so the document keeps its name.
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var source = new Source(path, address, documents.Keep(address));
        File.WriteAllLines(Beside(path, ".address"), [address, Path.GetFileName(path), source.Kept ? "kept" : "once"]);
        NoteWhetherWritable(source);
    }

    private void NoteWhetherWritable(Source source)
    {
        var canWrite = documents.CanWrite(source.Address);
        lock (_writable)
        {
            if (canWrite)
                _writable.Add(source.Path);
            else
                _writable.Remove(source.Path);
        }
    }

    private void Fetch(string address, string path)
    {
        // Moved into place, so a document open on the earlier copy can still read it.
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = Beside(path, ".part");
        using (var source = documents.OpenRead(address))
        using (var target = File.Create(part))
            source.CopyTo(target);
        File.Move(part, path, overwrite: true);
    }

    private static string Beside(string path, string extension) => Path.GetDirectoryName(path) + extension;

    private static Source? ReadSource(string path) => Owns(path) ? Read(Beside(path, ".address")) : null;

    private static List<Source> Sources() => Directory.Exists(Root)
        ? Directory.GetFiles(Root, "*.address").Select(Read).OfType<Source>().ToList()
        : [];

    private static Source? Read(string addressFile)
    {
        if (!File.Exists(addressFile) || File.ReadAllLines(addressFile) is not [var address, var name, var kept])
            return null;
        return new Source(Path.Combine(Path.ChangeExtension(addressFile, null), name), address, kept == "kept");
    }
}
