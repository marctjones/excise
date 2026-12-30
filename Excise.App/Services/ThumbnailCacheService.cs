using Microsoft.Extensions.Logging;
using Excise.Core.Document;
using Excise.Rendering;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services;

/// <summary>
/// Renders PDF page thumbnails on demand and caches them to disk.
/// Re-opening the same PDF reloads thumbnails from a sub-millisecond
/// WebP decode rather than re-running the renderer; first-time opens
/// only render the pages the user actually looks at (the View triggers
/// loads via <see cref="EffectiveViewportChanged"/> on each item).
///
/// Nothing is written to disk for an encrypted PDF, and the pictures of a
/// file's earlier versions are deleted when it is opened or saved (#2709).
///
/// Cache layout: <c>{cacheRoot}/thumbnails/v4/{path}-{fileIdentity}/p{NNNNN}.webp</c>
/// Cache root is OS-conventional:
///   Linux:   $XDG_CACHE_HOME/excise (default $HOME/.cache/excise)
///   macOS:   $HOME/Library/Caches/excise
///   Windows: %LOCALAPPDATA%/excise/Cache
/// </summary>
internal sealed class ThumbnailCacheService : IDisposable
{
    private readonly PdfDocument _doc;
    private readonly SkiaRenderer _renderer = new();
    private readonly ILogger _logger;
    private readonly string _cacheDir;
    private readonly bool _keepsOnDisk;

    // Guards the moment a finished picture gets its final name against Dispose, so
    // that no late write brings back a folder a newer version of the file deleted.
    private readonly object _publishLock = new();

    // How often each page (from 0) was changed since the file was read. The disk has pictures of the file, so a page
    // in here is drawn from the document and its picture is not kept there. Written under _publishLock.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> _changes = new();

    // Renders are serialised on a single SemaphoreSlim because the
    // underlying PdfDocument's parser holds shared lexer state — two
    // concurrent GetPage calls would corrupt it. Disk-cache hits skip
    // this gate entirely so the common path stays fast.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Loads may be waiting on it when the file closes, and a disposed semaphore never lets them go: each would hold a pool thread for good (#2749). It owns no handle.")]
    private readonly SemaphoreSlim _renderGate = new(1, 1);

    // De-duplicates concurrent in-flight requests for the same page. Every
    // field of an InFlightThumbnail, and membership in this map, is guarded by
    // _lock.
    private readonly Dictionary<int, InFlightThumbnail> _inFlight = new();
    private readonly object _lock = new();

    // Test seam (#1467): a hook that sees each coalesced master bitmap just
    // before it is disposed.
    internal Action<SKBitmap>? MasterReleasingForTest { get; set; }

    /// <summary>
    /// One coalesced load, shared by every caller that asked for the same page
    /// while it was in flight. The master bitmap it produces is disposed exactly
    /// once, by whichever of <see cref="RetireInFlight"/> and
    /// <see cref="ReleaseAwaiter"/> runs last, and only when BOTH hold:
    /// <list type="bullet">
    /// <item><see cref="Retired"/> — the entry has left <see cref="_inFlight"/>,
    /// so no new caller can join; set only once <see cref="Master"/> has
    /// completed.</item>
    /// <item><see cref="Awaiters"/> is 0 — every caller that joined has finished
    /// copying the master (or given up) and dropped its reference.</item>
    /// </list>
    /// Both are read and written only under <c>_lock</c>, and
    /// <see cref="Released"/> makes the release one-shot.
    /// </summary>
    private sealed class InFlightThumbnail(Task<SKBitmap?> master)
    {
        public Task<SKBitmap?> Master { get; } = master;
        public int Awaiters;
        public bool Retired;
        public bool Released;
    }

    private readonly int _thumbnailDpi;
    private bool _disposed;

    // Test seam (#733): counts renderer invocations so tests can assert
    // "cache hit did not re-render" directly instead of via a flaky
    // wall-clock threshold. Interlocked because renders run on the pool.
    private int _renderCount;

    /// <summary>
    /// Number of times this instance invoked the renderer (as opposed to
    /// serving a disk-cache hit). Test observability (#733) and the
    /// <c>excise.app.thumbnail.renders</c> counter (#1491).
    /// </summary>
    internal int RenderCount => Volatile.Read(ref _renderCount);

    private static readonly string RendererCacheIdentity =
        typeof(SkiaRenderer).Module.ModuleVersionId.ToString("N");

    public ThumbnailCacheService(string pdfPath, PdfDocument doc, ILogger logger,
        int thumbnailDpi = 36,
        string? cacheSalt = null)
    {
        _doc = doc ?? throw new ArgumentNullException(nameof(doc));
        _logger = logger;
        _thumbnailDpi = thumbnailDpi;
        _keepsOnDisk = !doc.IsEncrypted;
        var identity = PathPrefix(pdfPath) + BuildCacheIdentity(pdfPath, thumbnailDpi, RendererCacheIdentity, cacheSalt);
        var versionRoot = VersionRoot;
        _cacheDir = Path.Combine(versionRoot, identity);
        _logger.LogInformation("Thumbnail cache for {File} → {Dir}",
            Path.GetFileName(pdfPath), _cacheDir);

        // LRU trim (#690): the cache grows across every file ever opened, and
        // until now nothing ever deleted anything (reads touch mtimes for
        // exactly this). Best-effort, off the open path, never touching the
        // document we just opened.
        var protectDir = identity;
        // A LOCAL logger, not _logger: reading the field would capture `this`,
        // and with it _doc, for as long as the directory walk runs. That kept a
        // replaced document alive past the #1481 collection that was queued to
        // free it (measured: still reachable 300 ms after open, gone by 600 ms).
        var trimLogger = _logger;
        // Listed now, so that a folder a later instance makes is never among them.
        var outdated = OutdatedFolders(pdfPath, keep: _keepsOnDisk ? identity : null);
        _ = Task.Run(() =>
        {
            DeleteFolders(outdated, trimLogger);
            TrimCacheRoot(versionRoot, DefaultCacheCapBytes, protectDir, trimLogger);
        });
    }

    private const string LayoutVersion = "v4";

    private static string VersionRoot =>
        Path.Combine(AppPaths.ThumbnailCacheRoot, "thumbnails", LayoutVersion);

    /// <summary>Delete every picture kept for <paramref name="pdfPath"/>: the file there was replaced (#2709).</summary>
    internal static void Forget(string pdfPath, ILogger? logger = null) =>
        DeleteFolders(OutdatedFolders(pdfPath, keep: null), logger);

    /// <summary>
    /// The folders of <paramref name="pdfPath"/> other than <paramref name="keep"/>, and the caches of
    /// earlier layouts, whose folders do not say which PDFs were encrypted (#2709).
    /// </summary>
    private static List<string> OutdatedFolders(string pdfPath, string? keep)
    {
        var folders = new List<string>();
        try
        {
            var root = VersionRoot;
            if (Directory.Exists(root))
                folders.AddRange(Directory.EnumerateDirectories(root, PathPrefix(pdfPath) + "*")
                    .Where(folder => Path.GetFileName(folder) != keep));
            if (Directory.GetParent(root) is { Exists: true } layouts)
                folders.AddRange(layouts.EnumerateDirectories()
                    .Where(folder => folder.Name != LayoutVersion).Select(folder => folder.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* tried again at the next open */ }
        return folders;
    }

    private static void DeleteFolders(List<string> folders, ILogger? logger)
    {
        foreach (var folder in folders)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (DirectoryNotFoundException) { /* already gone */ }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger?.LogWarning(ex, "Could not delete outdated thumbnails in {Folder}", folder);
            }
        }
    }

    private static string PathPrefix(string pdfPath) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(pdfPath))), 0, 8)
            .ToLowerInvariant() + "-";

    /// <summary>Disk budget for the whole thumbnail cache across all files (#690).</summary>
    internal const long DefaultCacheCapBytes = 500L * 1024 * 1024;

    /// <summary>
    /// Delete least-recently-used per-file cache directories until the version
    /// root is under <paramref name="capBytes"/> (#690). Recency is the newest
    /// last-access/mtime of any file in the directory — reads touch mtimes for
    /// exactly this purpose. <paramref name="protectDirName"/> (the currently
    /// open document) is never deleted. Best-effort: IO races with another
    /// instance are swallowed; a trimmed file simply re-renders on next open.
    /// </summary>
    internal static void TrimCacheRoot(string versionRoot, long capBytes, string? protectDirName, ILogger? logger = null)
    {
        try
        {
            if (!Directory.Exists(versionRoot)) return;

            var entries = new List<(string Dir, long Bytes, DateTime LastUsed)>();
            foreach (var dir in Directory.EnumerateDirectories(versionRoot))
            {
                long bytes = 0;
                var lastUsed = DateTime.MinValue;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        var info = new FileInfo(file);
                        bytes += info.Length;
                        var used = info.LastAccessTimeUtc > info.LastWriteTimeUtc
                            ? info.LastAccessTimeUtc : info.LastWriteTimeUtc;
                        if (used > lastUsed) lastUsed = used;
                    }
                }
                catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex)) { continue; }
                entries.Add((dir, bytes, lastUsed));
            }

            var total = entries.Sum(e => e.Bytes);
            if (total <= capBytes) return;

            foreach (var entry in entries.OrderBy(e => e.LastUsed))
            {
                if (total <= capBytes) break;
                if (protectDirName != null &&
                    string.Equals(Path.GetFileName(entry.Dir), protectDirName, StringComparison.Ordinal))
                    continue;
                try
                {
                    Directory.Delete(entry.Dir, recursive: true);
                    total -= entry.Bytes;
                    logger?.LogInformation("Thumbnail cache trim: removed {Dir} ({Bytes} bytes)",
                        Path.GetFileName(entry.Dir), entry.Bytes);
                }
                catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
                {
                    logger?.LogDebug(ex, "Thumbnail cache trim: could not remove {Dir}", entry.Dir);
                }
            }
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger?.LogDebug(ex, "Thumbnail cache trim failed (best-effort)");
        }
    }

    /// <summary>
    /// An unsaved edit changed the page (from 0): the next picture of it is drawn again. A picture asked for before may
    /// still show the old page, which <see cref="ChangesOf"/> tells whoever asked.
    /// </summary>
    internal void PageChanged(int pageIndex)
    {
        lock (_publishLock)
            _changes.AddOrUpdate(pageIndex, 1, (_, count) => count + 1);
        // Nobody else joins a load that may have the old page.
        lock (_lock)
            _inFlight.Remove(pageIndex);
    }

    /// <summary>A number that moves whenever the page (from 0) is changed.</summary>
    internal int ChangesOf(int pageIndex) => _changes.GetValueOrDefault(pageIndex);

    /// <summary>Path on disk where this document's thumbnails are stored.</summary>
    public string CacheDir => _cacheDir;

    /// <summary>
    /// Make sure page <paramref name="pageIndex"/> (zero-based) is in the DISK
    /// cache, producing no bitmap for the caller (#1565).
    /// </summary>
    /// <remarks>
    /// <para>The sidebar pre-warm wants the WebP on disk and nothing else — it
    /// disposed the bitmap <see cref="GetThumbnailAsync"/> handed it. Going
    /// through that path cost three native bitmaps per page (the master, the
    /// caller's <c>Copy()</c>, and <see cref="QueueCacheWrite"/>'s
    /// <c>Copy()</c>), and on a re-open it DECODED every cached WebP just to
    /// throw the pixels away.</para>
    /// <para>Measured on irs-1040-instructions.pdf (126 pages) with the
    /// headless open-cost probe, macOS phys_footprint over the process, deltas
    /// from the same run's baseline: pre-warm through
    /// <see cref="GetThumbnailAsync"/> peaked at +186 MB and left +113 MB after
    /// the document was closed and the heap compacted; the whole document
    /// without pre-warm was +77 MB peak and +35 MB after. So the copies, not
    /// the retained thumbnails (~15 MB), were most of a cold open's cost. The
    /// residue is SkiaSharp allocating each 306x396 BGRA bitmap through malloc:
    /// one allocation per page instead of three shrinks it but cannot remove
    /// it — reusing a single surface across same-sized pages would, and is not
    /// done here.</para>
    /// <para>A load already in flight for the same page is left to write the
    /// cache itself, so a demand load and a warm never render the same page
    /// twice.</para>
    /// </remarks>
    internal async Task WarmAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        if (!_keepsOnDisk || _disposed || pageIndex < 0 || pageIndex >= _doc.PageCount || ChangesOf(pageIndex) > 0)
            return;

        var cachePath = CachePathFor(pageIndex);
        if (File.Exists(cachePath))
        {
            // The LRU trim keys off the access time, exactly as the decode path
            // does when it serves a hit.
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
            try { File.SetLastAccessTimeUtc(cachePath, DateTime.UtcNow); } catch { /* LRU hint only: a stale access time evicts this entry sooner */ }
#pragma warning restore CA1031
            return;
        }

        lock (_lock)
        {
            if (_inFlight.ContainsKey(pageIndex))
                return;
        }

        await Task.Run(() => RenderToCacheOnly(pageIndex, cachePath, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private void RenderToCacheOnly(int pageIndex, string cachePath, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _renderGate.Wait(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed || pageIndex < 0 || pageIndex >= _doc.PageCount)
                    return;
                var page = _doc.GetPage(pageIndex + 1);
                Interlocked.Increment(ref _renderCount);
                using var bmp = _renderer.RenderPage(page,
                    new RenderOptions { Dpi = _thumbnailDpi, ReleaseDecodedImageSamples = true }, cancellationToken);
                if (bmp == null)
                    return;
                // Encoded inside the gate, unlike QueueCacheWrite: a warm has
                // no caller waiting on pixels, and the alternative is the copy
                // this method exists to avoid.
                TryWriteCache(pageIndex, cachePath, bmp);
            }
            finally { _renderGate.Release(); }
        }
        catch (OperationCanceledException)
        {
            // The document session changed or pre-warm was turned off.
        }
        catch (ObjectDisposedException)
        {
            // The service was disposed while this warm waited on the gate.
        }
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
        catch (Exception ex)
        {
            _logger.LogError(ex, "Thumbnail warm failed for page {Page}", pageIndex);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Get the thumbnail for <paramref name="pageIndex"/> (zero-based).
    /// Returns from disk cache if present, otherwise renders and caches.
    /// Concurrent calls for the same page coalesce on a single in-flight
    /// Task to protect the renderer (and the disk cache) from duplicated
    /// work; <strong>each caller receives its own owned copy of the
    /// SKBitmap and is responsible for disposing it</strong>. Callers never
    /// see the shared master: handing it out would make every awaiter's
    /// `using`/Dispose race on the same handle, and SkiaSharp crashed on the
    /// second disposal (the "app ended unexpectedly while scrolling thumbnails"
    /// crash). The service owns the master and disposes it once the last
    /// joined caller has taken its copy (#1467) — see
    /// <see cref="InFlightThumbnail"/> for the rule.
    /// </summary>
    public async Task<SKBitmap?> GetThumbnailAsync(int pageIndex,
        CancellationToken cancellationToken = default)
    {
        if (_disposed) return null;

        InFlightThumbnail entry;
        bool created = false;
        lock (_lock)
        {
            if (!_inFlight.TryGetValue(pageIndex, out entry!))
            {
                entry = new InFlightThumbnail(
                    Task.Run(() => LoadOrRender(pageIndex, cancellationToken), cancellationToken));
                _inFlight[pageIndex] = entry;
                created = true;
            }
            // Joining is only possible while the entry is in _inFlight, i.e.
            // before it is retired, so a retired entry's count never grows.
            entry.Awaiters++;
        }

        if (created)
        {
            // Registered after this caller has joined: if the load already
            // finished, the continuation runs inline here and sees Awaiters >= 1.
            _ = entry.Master.ContinueWith(
                _ => RetireInFlight(pageIndex, entry),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        try
        {
            var src = await entry.Master.WaitAsync(cancellationToken).ConfigureAwait(false);
            // The copy completes before the finally below drops this caller's
            // claim, so the master cannot be released while it is being read.
            return src?.Copy();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Thumbnail task failed for page {Page}", pageIndex);
            return null;
        }
#pragma warning restore CA1031
        finally
        {
            ReleaseAwaiter(entry);
        }
    }

    /// <summary>
    /// The load has completed: take the entry out of <see cref="_inFlight"/> so
    /// no further caller can join, then release the master if nobody still holds
    /// a claim on it. The single point of retirement: <see cref="PageChanged"/> only
    /// takes an entry out of the map early.
    /// </summary>
    private void RetireInFlight(int pageIndex, InFlightThumbnail entry)
    {
        SKBitmap? toRelease;
        lock (_lock)
        {
            if (_inFlight.TryGetValue(pageIndex, out var current) && ReferenceEquals(current, entry))
                _inFlight.Remove(pageIndex);
            entry.Retired = true;
            toRelease = TakeMasterIfUnclaimed(entry);
        }
        ReleaseMaster(toRelease);
    }

    private void ReleaseAwaiter(InFlightThumbnail entry)
    {
        SKBitmap? toRelease;
        lock (_lock)
        {
            entry.Awaiters--;
            toRelease = TakeMasterIfUnclaimed(entry);
        }
        ReleaseMaster(toRelease);
    }

    // Caller holds _lock. Returns the master to dispose at most once over the
    // entry's life; null while it is still joinable or claimed, or when the load
    // produced no bitmap (cancelled, failed, or null).
    private static SKBitmap? TakeMasterIfUnclaimed(InFlightThumbnail entry)
    {
        if (!entry.Retired || entry.Awaiters > 0 || entry.Released)
            return null;
        entry.Released = true;
        return entry.Master.IsCompletedSuccessfully ? entry.Master.Result : null;
    }

    // Outside _lock: the entry is retired and unclaimed, so nothing else can
    // reach this bitmap any more.
    private void ReleaseMaster(SKBitmap? master)
    {
        if (master == null) return;
        MasterReleasingForTest?.Invoke(master);
        master.Dispose();
    }

    private SKBitmap? LoadOrRender(int pageIndex, CancellationToken ct)
    {
        try
        {
            // 1) Disk cache hit. Common path on re-open.
            var cachePath = CachePathFor(pageIndex);
            if (_keepsOnDisk && ChangesOf(pageIndex) == 0 && File.Exists(cachePath))
            {
                try
                {
                    using var fs = File.OpenRead(cachePath);
                    var loaded = SKBitmap.Decode(fs);
                    if (loaded != null)
                    {
                        // Touch the file's mtime so a future LRU eviction
                        // sees it as recently used.
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
                        try { File.SetLastAccessTimeUtc(cachePath, DateTime.UtcNow); } catch { /* LRU hint only: a stale access time evicts this entry sooner */ }
#pragma warning restore CA1031
                        return loaded;
                    }
                }
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Cache decode failed for page {Page}; will re-render", pageIndex);
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
                    try { File.Delete(cachePath); } catch { /* best-effort cleanup */ }
#pragma warning restore CA1031
                }
#pragma warning restore CA1031
            }

            // 2) Render (serialised — see _renderGate comment).
            ct.ThrowIfCancellationRequested();
            _renderGate.Wait(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                if (_disposed || pageIndex < 0 || pageIndex >= _doc.PageCount) return null;
                var page = _doc.GetPage(pageIndex + 1);
                Interlocked.Increment(ref _renderCount);
                // Pre-warm renders every page of the document exactly once, and
                // the result is cached as pixels here and on disk, so the image
                // samples it decodes are not needed again. Without the release
                // they stayed inflated in the document's object cache until
                // close — the main GUI retention driver after #1468's first
                // increment. The viewer's own renders keep them.
                var bmp = _renderer.RenderPage(page,
                    new RenderOptions { Dpi = _thumbnailDpi, ReleaseDecodedImageSamples = true }, ct);
                if (bmp == null) return null;

                // 3) Best-effort write to disk after returning the pixels to
                // the UI. WebP encoding can dominate first-visible-thumbnail
                // latency, while cache persistence is only an optimization.
                QueueCacheWrite(pageIndex, cachePath, bmp);
                return bmp;
            }
            finally { _renderGate.Release(); }
        }
        catch (OperationCanceledException) { return null; }
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
        catch (Exception ex)
        {
            _logger.LogError(ex, "Thumbnail render failed for page {Page}", pageIndex);
            return null;
        }
#pragma warning restore CA1031
        // No _inFlight removal here (#1467): this ran BEFORE the task completed
        // and removed the entry by page number, a second retirement point next
        // to RetireInFlight. The master-release rule needs exactly one.
    }

    // The write task gets its own copy, taken synchronously before the master is
    // published to any caller, and disposes it itself — so it never aliases the
    // master or a caller's copy.
    private void QueueCacheWrite(int pageIndex, string path, SKBitmap bmp)
    {
        if (!_keepsOnDisk || ChangesOf(pageIndex) > 0)
            return;

        var cacheBitmap = bmp.Copy();
        if (cacheBitmap == null)
            return;

        _ = Task.Run(() =>
        {
            using (cacheBitmap)
            {
                TryWriteCache(pageIndex, path, cacheBitmap);
            }
        });
    }

    private void TryWriteCache(int pageIndex, string path, SKBitmap bmp)
    {
        string? tempPath = null;
        try
        {
            Directory.CreateDirectory(_cacheDir);
            using var img = SKImage.FromBitmap(bmp);
            // WebP @ 90 quality is ~10× smaller than PNG for thumbnails
            // and visually identical at 36 DPI display sizes.
            using var data = img.Encode(SKEncodedImageFormat.Webp, 90);
            // Write a sibling temp file and rename it into place. File.Create on the
            // final path makes the name visible before the bytes are written, so a
            // concurrent reader (another service instance, a second window, or a
            // test waiting for the file) could decode a truncated WebP, delete it and
            // re-render. A same-directory rename is atomic. See issue #1474.
            tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
            using (var fs = File.Create(tempPath))
                data.SaveTo(fs);
            lock (_publishLock)
            {
                if (_disposed || ChangesOf(pageIndex) > 0)
                    return;
                File.Move(tempPath, path, overwrite: true);
            }
            tempPath = null;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogDebug(ex, "Failed to write thumbnail cache {Path}", path);
        }
        finally
        {
            if (tempPath != null)
            {
                try { File.Delete(tempPath); } catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex)) { /* best-effort cleanup */ }
            }
        }
    }

    private string CachePathFor(int pageIndex) =>
        Path.Combine(_cacheDir, $"p{pageIndex:D5}.webp");

    public void Dispose()
    {
        lock (_publishLock)
            _disposed = true;
    }

    // --- Helpers ---

    /// <summary>
    /// SHA-256 of cheap file identity plus render-affecting cache salt,
    /// truncated to 16 hex chars. This intentionally avoids hashing the full
    /// PDF during document open; large books should not block startup just to
    /// choose a thumbnail cache directory.
    /// </summary>
    private static string BuildCacheIdentity(
        string path,
        int thumbnailDpi,
        string rendererCacheIdentity,
        string? cacheSalt)
    {
        var info = new FileInfo(path);
        var identity = string.Join('\n',
            $"thumbnail-dpi={thumbnailDpi}",
            $"renderer={rendererCacheIdentity}",
            $"cache-salt={cacheSalt ?? string.Empty}",
            $"path={Path.GetFullPath(path)}",
            $"length={(info.Exists ? info.Length : 0)}",
            $"last-write-utc={(info.Exists ? info.LastWriteTimeUtc.Ticks : 0)}");
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return Convert.ToHexString(bytes, 0, 8).ToLowerInvariant();
    }
}
