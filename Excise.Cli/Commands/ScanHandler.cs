using System.Globalization;
using Excise.Core.Safety;

namespace Excise.Cli.Commands;

/// <summary>Runs <see cref="SafetyScanner"/> over files and folders, one file after another.</summary>
internal static class ScanHandler
{
    /// <summary>The files to check: each one named, and every PDF in a folder and the folders in it.</summary>
    /// <exception cref="FileNotFoundException">A path names nothing.</exception>
    internal static IReadOnlyList<string> FilesOf(IEnumerable<string> paths)
    {
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
                files.AddRange(Directory.EnumerateFiles(path, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    // Following links to folders can go round in a circle.
                    AttributesToSkip = FileAttributes.ReparsePoint,
                }).Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal));
            else if (File.Exists(path))
                files.Add(path);
            else
                throw new FileNotFoundException($"File not found: {path}");
        }
        return [.. files.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Checks one file. Nothing it holds stops the scan of the others: a file that takes longer than
    /// <paramref name="limit"/> is given up, and reported as not checked.
    /// </summary>
    internal static SafetyReport Check(string path, string? password, TimeSpan limit)
    {
        using var stop = new CancellationTokenSource();
        var check = Task.Run(() =>
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return SafetyScanner.Scan(file, password, SafetyScanDepth.WholeFile, stop.Token);
        }, CancellationToken.None);
        try
        {
            if (check.Wait(limit))
                return check.Result;
        }
#pragma warning disable CA1031 // one file's failure, out of memory included, must not hide the results of the others
        catch (AggregateException ex)
        {
            return new SafetyReport([], ex.InnerException?.Message ?? ex.Message);
        }
#pragma warning restore CA1031
        // The work ends at its next look at the token, or with the program.
        stop.Cancel();
        _ = check.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return new SafetyReport([], string.Create(CultureInfo.InvariantCulture,
            $"The check took longer than {limit.TotalSeconds:0} seconds. A hostile file can do that, and so can a very large one."));
    }
}
