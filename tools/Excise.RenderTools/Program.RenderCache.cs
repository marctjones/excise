using System.CommandLine;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Filters.Jbig2;
using Excise.Core.Graphics;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using Excise.ImageInspection;
using Excise.Rendering;
using Excise.ReferenceTools;
using SkiaSharp;

namespace Excise.RenderTools;

partial class Program
{
    private static OracleRenderOutcome RenderOracleWithCache(
        OracleRenderCache? cache,
        string oracleName,
        string pdfPath,
        int pageNumber,
        int dpi,
        string? userPassword,
        string invocationSignature,
        Func<ReferenceRenderResult> render)
    {
        return cache?.GetOrRender(oracleName, pdfPath, pageNumber, dpi, userPassword, invocationSignature, render)
               ?? new OracleRenderOutcome(render(), CacheEnabled: false, CacheHit: false,
                   CachedRenderMs: null, CachedStatus: null, CachedErrorMessage: null);
    }

    private static ExciseRenderOutcome RenderExciseWithCache(
        ExciseRenderCache? cache,
        string pdfPath,
        int pageNumber,
        int dpi,
        string? userPassword,
        Func<ExciseRenderResult> render)
    {
        return cache?.GetOrRender(pdfPath, pageNumber, dpi, userPassword, render)
               ?? new ExciseRenderOutcome(render(), CacheEnabled: false, CacheHit: false,
                   CachedRenderMs: null, CachedStatus: null, CachedErrorMessage: null);
    }

    private static void ApplyExciseCacheFields(CorpusScanEntry entry, ExciseRenderOutcome outcome)
    {
        if (!outcome.CacheEnabled)
            return;

        entry.exciseCacheHit = outcome.CacheHit;
        entry.exciseCachedRenderMs = outcome.CachedRenderMs;
        entry.exciseCachedStatus = outcome.CachedStatus;
        entry.exciseCachedError = TruncNullable(outcome.CachedErrorMessage, 200);
    }

    private static void ApplyOracleCacheFields(
        CorpusScanEntry entry,
        string oracleName,
        OracleRenderOutcome outcome)
    {
        if (!outcome.CacheEnabled)
            return;

        switch (oracleName)
        {
            case "mutool":
                entry.mutoolCacheHit = outcome.CacheHit;
                entry.mutoolCachedRenderMs = outcome.CachedRenderMs;
                entry.mutoolCachedStatus = outcome.CachedStatus;
                entry.mutoolCachedError = TruncNullable(outcome.CachedErrorMessage, 200);
                break;
            case "pdftocairo":
                entry.cairoCacheHit = outcome.CacheHit;
                entry.cairoCachedRenderMs = outcome.CachedRenderMs;
                entry.cairoCachedStatus = outcome.CachedStatus;
                entry.cairoCachedError = TruncNullable(outcome.CachedErrorMessage, 200);
                break;
            case "ghostscript":
                entry.ghostscriptCacheHit = outcome.CacheHit;
                entry.ghostscriptCachedRenderMs = outcome.CachedRenderMs;
                entry.ghostscriptCachedStatus = outcome.CachedStatus;
                entry.ghostscriptCachedError = TruncNullable(outcome.CachedErrorMessage, 200);
                break;
            case "pdfbox":
                entry.pdfboxCacheHit = outcome.CacheHit;
                entry.pdfboxCachedRenderMs = outcome.CachedRenderMs;
                entry.pdfboxCachedStatus = outcome.CachedStatus;
                entry.pdfboxCachedError = TruncNullable(outcome.CachedErrorMessage, 200);
                break;
            case "apple":
                entry.appleCacheHit = outcome.CacheHit;
                entry.appleCachedRenderMs = outcome.CachedRenderMs;
                entry.appleCachedStatus = outcome.CachedStatus;
                entry.appleCachedError = TruncNullable(outcome.CachedErrorMessage, 200);
                break;
            case "pdfium":
                entry.pdfiumCacheHit = outcome.CacheHit;
                entry.pdfiumCachedRenderMs = outcome.CachedRenderMs;
                entry.pdfiumCachedStatus = outcome.CachedStatus;
                entry.pdfiumCachedError = TruncNullable(outcome.CachedErrorMessage, 200);
                break;
        }
    }

    private static DirectoryInfo ResolveCorpusOracleCacheDir(DirectoryInfo? explicitDir)
    {
        if (explicitDir != null)
            return explicitDir;

        var envDir = Environment.GetEnvironmentVariable("EXCISE_ORACLE_CACHE_DIR");
        return !string.IsNullOrWhiteSpace(envDir)
            ? new DirectoryInfo(envDir)
            // #1385: v2 alongside OracleRenderCache.CacheVersion bumping to
            // v2 -- old v1 entries (no invocationSignature in their key) are
            // simply orphaned on disk rather than reused, so a stale render
            // survives at most as unused bytes in /tmp, never as a wrong answer.
            : new DirectoryInfo(Path.Combine(Path.GetTempPath(), "excise-oracle-cache-v2"));
    }

    private static OracleRenderCache? CreateOracleRenderCache(DirectoryInfo? cacheDir)
    {
        if (cacheDir == null)
            return null;

        try
        {
            return new OracleRenderCache(cacheDir.FullName);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"warning: oracle cache disabled: {ex.Message}");
            return null;
        }
    }

    private static ExciseRenderCache? CreateExciseRenderCache(DirectoryInfo? cacheDir)
    {
        if (cacheDir == null)
            return null;

        try
        {
            return new ExciseRenderCache(cacheDir.FullName);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"warning: excise render cache disabled: {ex.Message}");
            return null;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of a scratch file.
        }
    }

    private static string HashCacheText(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private sealed class ExciseRenderCache
    {
        private const string CacheVersion = "excise-v1";
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _locks = new(StringComparer.Ordinal);
        private readonly string _rendererIdentity;
        private long _hits;
        private long _misses;
        private long _writes;
        private long _errors;

        public ExciseRenderCache(string cacheDirectory)
        {
            CacheDirectory = Path.GetFullPath(cacheDirectory);
            Directory.CreateDirectory(CacheDirectory);
            _rendererIdentity = BuildRendererIdentity();
        }

        public string CacheDirectory { get; }

        public ExciseRenderOutcome GetOrRender(
            string pdfPath,
            int pageNumber,
            int dpi,
            string? userPassword,
            Func<ExciseRenderResult> render)
        {
            var cachePath = GetCachePath(pdfPath, pageNumber, dpi, userPassword);
            var gate = _locks.GetOrAdd(cachePath, _ => new object());

            lock (gate)
            {
                if (TryDecode(cachePath, out var cachedBitmap, out var elapsedMs, out var metadata))
                {
                    System.Threading.Interlocked.Increment(ref _hits);
                    return new ExciseRenderOutcome(
                        new ExciseRenderResult(
                            cachedBitmap,
                            metadata?.status ?? "OK",
                            metadata?.errorMessage,
                            elapsedMs,
                            metadata?.diagnostics ?? Array.Empty<string>()),
                        CacheEnabled: true,
                        CacheHit: true,
                        CachedRenderMs: metadata?.elapsedMs,
                        CachedStatus: metadata?.status,
                        CachedErrorMessage: metadata?.errorMessage);
                }

                System.Threading.Interlocked.Increment(ref _misses);
                var result = render();
                if (result is { Status: "OK", Bitmap: not null })
                    TryWrite(cachePath, pageNumber, dpi, result);
                return new ExciseRenderOutcome(result, CacheEnabled: true, CacheHit: false,
                    CachedRenderMs: null, CachedStatus: null, CachedErrorMessage: null);
            }
        }

        public CorpusRenderCacheReport CreateReport() => new()
        {
            enabled = true,
            directory = CacheDirectory,
            hits = System.Threading.Interlocked.Read(ref _hits),
            misses = System.Threading.Interlocked.Read(ref _misses),
            writes = System.Threading.Interlocked.Read(ref _writes),
            errors = System.Threading.Interlocked.Read(ref _errors),
        };

        private string GetCachePath(
            string pdfPath,
            int pageNumber,
            int dpi,
            string? userPassword)
        {
            var fullPath = Path.GetFullPath(pdfPath);
            var info = new FileInfo(fullPath);
            var material = string.Join('\n',
                CacheVersion,
                _rendererIdentity,
                fullPath,
                info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
                pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                dpi.ToString(System.Globalization.CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(userPassword) ? "<none>" : HashCacheText(userPassword)); // #2174: null and "" both mean no password
            var key = HashCacheText(material);
            return Path.Combine(CacheDirectory, key[..2], key + ".png");
        }

        private bool TryDecode(
            string cachePath,
            out SKBitmap? bitmap,
            out long elapsedMs,
            out ExciseRenderCacheMetadata? metadata)
        {
            var sw = Stopwatch.StartNew();
            bitmap = null;
            elapsedMs = 0;
            metadata = null;
            if (!File.Exists(cachePath))
                return false;

            try
            {
                bitmap = SKBitmap.Decode(cachePath);
                sw.Stop();
                elapsedMs = sw.ElapsedMilliseconds;
                if (bitmap != null)
                {
                    metadata = TryReadMetadata(GetMetadataPath(cachePath));
                    return true;
                }

                TryDeleteFile(cachePath);
                TryDeleteFile(GetMetadataPath(cachePath));
                System.Threading.Interlocked.Increment(ref _errors);
                return false;
            }
            catch
            {
                sw.Stop();
                elapsedMs = sw.ElapsedMilliseconds;
                TryDeleteFile(cachePath);
                TryDeleteFile(GetMetadataPath(cachePath));
                System.Threading.Interlocked.Increment(ref _errors);
                return false;
            }
        }

        private void TryWrite(
            string cachePath,
            int pageNumber,
            int dpi,
            ExciseRenderResult result)
        {
            var directory = Path.GetDirectoryName(cachePath);
            if (directory == null || result.Bitmap == null)
                return;

            var tempPath = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var metadataPath = GetMetadataPath(cachePath);
            var tempMetadataPath = metadataPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(directory);
                using var image = SKImage.FromBitmap(result.Bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, quality: 100);
                if (data == null)
                    return;

                using (var stream = File.Create(tempPath))
                    data.SaveTo(stream);

                var metadata = new ExciseRenderCacheMetadata
                {
                    cacheVersion = CacheVersion,
                    rendererIdentity = _rendererIdentity,
                    pageNumber = pageNumber,
                    dpi = dpi,
                    status = result.Status,
                    errorMessage = result.ErrorMessage,
                    elapsedMs = result.ElapsedMs,
                    diagnostics = result.Diagnostics,
                    createdUtc = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                };
                var metadataJson = System.Text.Json.JsonSerializer.Serialize(metadata);
                File.WriteAllText(tempMetadataPath, metadataJson, Encoding.UTF8);

                File.Move(tempPath, cachePath, overwrite: true);
                File.Move(tempMetadataPath, metadataPath, overwrite: true);
                System.Threading.Interlocked.Increment(ref _writes);
            }
            catch
            {
                System.Threading.Interlocked.Increment(ref _errors);
            }
            finally
            {
                TryDeleteFile(tempPath);
                TryDeleteFile(tempMetadataPath);
            }
        }

        private ExciseRenderCacheMetadata? TryReadMetadata(string metadataPath)
        {
            if (!File.Exists(metadataPath))
                return null;

            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<ExciseRenderCacheMetadata>(
                    File.ReadAllText(metadataPath, Encoding.UTF8));
            }
            catch
            {
                System.Threading.Interlocked.Increment(ref _errors);
                return null;
            }
        }

        private static string BuildRendererIdentity()
        {
            static string DescribeAssembly(System.Reflection.Assembly assembly)
            {
                var location = assembly.Location;
                if (string.IsNullOrWhiteSpace(location) || !File.Exists(location))
                    return assembly.FullName ?? assembly.GetName().Name ?? "unknown";

                var info = new FileInfo(location);
                return string.Join('|',
                    Path.GetFullPath(location),
                    info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return string.Join('\n',
                DescribeAssembly(typeof(Program).Assembly),
                DescribeAssembly(typeof(SkiaRenderer).Assembly),
                DescribeAssembly(typeof(PdfDocument).Assembly),
                DescribeAssembly(typeof(SKBitmap).Assembly));
        }

        private static string GetMetadataPath(string cachePath) => cachePath + ".json";
    }

    // internal (not private), and CacheVersion/GetCachePath below (#1385):
    // OracleRenderCacheKeyTests asserts two different invocationSignature
    // values over the same (oracle, path, page, dpi, password) produce two
    // cache misses, not a false hit -- the acceptance criterion the issue
    // names directly. InternalsVisibleTo("Excise.Cli.Tests") is already
    // declared above.
    internal sealed class OracleRenderCache
    {
        // #1385: bumped so every pre-fix cache entry (none of which have an
        // invocationSignature) is invalidated once, on top of the real fix
        // (the signature is now part of the key going forward).
        private const string CacheVersion = "v2";
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _locks = new(StringComparer.Ordinal);
        private long _hits;
        private long _misses;
        private long _writes;
        private long _errors;

        public OracleRenderCache(string cacheDirectory)
        {
            CacheDirectory = Path.GetFullPath(cacheDirectory);
            Directory.CreateDirectory(CacheDirectory);
        }

        public string CacheDirectory { get; }

        public OracleRenderOutcome GetOrRender(
            string oracleName,
            string pdfPath,
            int pageNumber,
            int dpi,
            string? userPassword,
            string invocationSignature,
            Func<ReferenceRenderResult> render)
        {
            var cachePath = GetCachePath(oracleName, pdfPath, pageNumber, dpi, userPassword, invocationSignature);
            var gate = _locks.GetOrAdd(cachePath, _ => new object());

            lock (gate)
            {
                if (TryDecode(cachePath, out var cachedBitmap, out var elapsedMs, out var metadata))
                {
                    System.Threading.Interlocked.Increment(ref _hits);
                    return new OracleRenderOutcome(
                        new ReferenceRenderResult(cachedBitmap, "OK", null, elapsedMs),
                        CacheEnabled: true,
                        CacheHit: true,
                        CachedRenderMs: metadata?.elapsedMs,
                        CachedStatus: metadata?.status,
                        CachedErrorMessage: metadata?.errorMessage);
                }

                System.Threading.Interlocked.Increment(ref _misses);
                var result = render();
                if (result is { Status: "OK", Bitmap: not null })
                    TryWrite(cachePath, oracleName, pageNumber, dpi, result);
                return new OracleRenderOutcome(result, CacheEnabled: true, CacheHit: false,
                    CachedRenderMs: null, CachedStatus: null, CachedErrorMessage: null);
            }
        }

        public CorpusOracleCacheReport CreateReport() => new()
        {
            enabled = true,
            directory = CacheDirectory,
            hits = System.Threading.Interlocked.Read(ref _hits),
            misses = System.Threading.Interlocked.Read(ref _misses),
            writes = System.Threading.Interlocked.Read(ref _writes),
            errors = System.Threading.Interlocked.Read(ref _errors),
        };

        private string GetCachePath(
            string oracleName,
            string pdfPath,
            int pageNumber,
            int dpi,
            string? userPassword,
            string invocationSignature)
        {
            var fullPath = Path.GetFullPath(pdfPath);
            var info = new FileInfo(fullPath);
            var material = string.Join('\n',
                CacheVersion,
                oracleName,
                fullPath,
                info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
                pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                dpi.ToString(System.Globalization.CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(userPassword) ? "<none>" : HashText(userPassword), // #2174: null and "" both mean no password
                                                                                        // #1385: the flags the oracle is actually invoked with. Without
                                                                                        // this, changing a renderer's ArgumentList (#1380 added
                                                                                        // -cropbox to pdftocairo) left every pre-change cached render
                                                                                        // valid as far as the cache was concerned -- a rescan reported
                                                                                        // "changed nothing" because it never re-rendered anything.
                invocationSignature);
            var key = HashText(material);
            return Path.Combine(CacheDirectory, key[..2], key + ".png");
        }

        private bool TryDecode(
            string cachePath,
            out SKBitmap? bitmap,
            out long elapsedMs,
            out OracleCacheMetadata? metadata)
        {
            var sw = Stopwatch.StartNew();
            bitmap = null;
            elapsedMs = 0;
            metadata = null;
            if (!File.Exists(cachePath))
                return false;

            try
            {
                bitmap = SKBitmap.Decode(cachePath);
                sw.Stop();
                elapsedMs = sw.ElapsedMilliseconds;
                if (bitmap != null)
                {
                    metadata = TryReadMetadata(GetMetadataPath(cachePath));
                    return true;
                }

                TryDelete(cachePath);
                TryDelete(GetMetadataPath(cachePath));
                System.Threading.Interlocked.Increment(ref _errors);
                return false;
            }
            catch
            {
                sw.Stop();
                elapsedMs = sw.ElapsedMilliseconds;
                TryDelete(cachePath);
                TryDelete(GetMetadataPath(cachePath));
                System.Threading.Interlocked.Increment(ref _errors);
                return false;
            }
        }

        private void TryWrite(
            string cachePath,
            string oracleName,
            int pageNumber,
            int dpi,
            ReferenceRenderResult result)
        {
            var directory = Path.GetDirectoryName(cachePath);
            if (directory == null || result.Bitmap == null)
                return;

            var tempPath = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var metadataPath = GetMetadataPath(cachePath);
            var tempMetadataPath = metadataPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(directory);
                using var image = SKImage.FromBitmap(result.Bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, quality: 100);
                if (data == null)
                    return;

                using (var stream = File.Create(tempPath))
                    data.SaveTo(stream);

                var metadata = new OracleCacheMetadata
                {
                    cacheVersion = CacheVersion,
                    oracleName = oracleName,
                    pageNumber = pageNumber,
                    dpi = dpi,
                    status = result.Status,
                    errorMessage = result.ErrorMessage,
                    elapsedMs = result.ElapsedMs,
                    createdUtc = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                };
                var metadataJson = System.Text.Json.JsonSerializer.Serialize(metadata);
                File.WriteAllText(tempMetadataPath, metadataJson, Encoding.UTF8);

                File.Move(tempPath, cachePath, overwrite: true);
                File.Move(tempMetadataPath, metadataPath, overwrite: true);
                System.Threading.Interlocked.Increment(ref _writes);
            }
            catch
            {
                System.Threading.Interlocked.Increment(ref _errors);
            }
            finally
            {
                TryDelete(tempPath);
                TryDelete(tempMetadataPath);
            }
        }

        private OracleCacheMetadata? TryReadMetadata(string metadataPath)
        {
            if (!File.Exists(metadataPath))
                return null;

            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<OracleCacheMetadata>(
                    File.ReadAllText(metadataPath, Encoding.UTF8));
            }
            catch
            {
                System.Threading.Interlocked.Increment(ref _errors);
                return null;
            }
        }

        private static string GetMetadataPath(string cachePath) => cachePath + ".json";

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best-effort cleanup of a scratch file.
            }
        }

        private static string HashText(string text)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    internal sealed record OracleRenderOutcome(
        ReferenceRenderResult Result,
        bool CacheEnabled,
        bool CacheHit,
        long? CachedRenderMs,
        string? CachedStatus,
        string? CachedErrorMessage);

    private sealed record ExciseRenderResult(
        SKBitmap? Bitmap,
        string Status,
        string? ErrorMessage,
        long ElapsedMs,
        IReadOnlyList<string> Diagnostics);

    private sealed record ExciseRenderOutcome(
        ExciseRenderResult Result,
        bool CacheEnabled,
        bool CacheHit,
        long? CachedRenderMs,
        string? CachedStatus,
        string? CachedErrorMessage);

    private sealed class OracleCacheMetadata
    {
        public string cacheVersion { get; set; } = "";
        public string oracleName { get; set; } = "";
        public int pageNumber { get; set; }
        public int dpi { get; set; }
        public string status { get; set; } = "";
        public string? errorMessage { get; set; }
        public long elapsedMs { get; set; }
        public string createdUtc { get; set; } = "";
    }

    private sealed class ExciseRenderCacheMetadata
    {
        public string cacheVersion { get; set; } = "";
        public string rendererIdentity { get; set; } = "";
        public int pageNumber { get; set; }
        public int dpi { get; set; }
        public string status { get; set; } = "";
        public string? errorMessage { get; set; }
        public long elapsedMs { get; set; }
        public IReadOnlyList<string> diagnostics { get; set; } = Array.Empty<string>();
        public string createdUtc { get; set; } = "";
    }
}
