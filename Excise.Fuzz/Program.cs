using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Tests.Parsing;
using SharpFuzz;

namespace Excise.Fuzz;

/// <summary>
/// Entry point. scripts/fuzz.sh is the normal way in; see README.md.
/// <code>
///   Excise.Fuzz list                               targets and their budgets
///   Excise.Fuzz limits &lt;target&gt;                    "timeoutSeconds memoryMegabytes maxInputBytes"
///   Excise.Fuzz fuzz &lt;target&gt;                      run under libFuzzer (started by libfuzzer-dotnet)
///   Excise.Fuzz repro &lt;target&gt; &lt;file&gt;...          classify inputs; exit 1 if any is a finding
///   Excise.Fuzz extract-content &lt;outdir&gt; &lt;pdf&gt;... decoded page content streams, as content seeds
/// </code>
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0) return Usage();
        switch (args[0])
        {
            case "list":
                foreach (var t in FuzzTargets.All)
                    Console.WriteLine($"{t.Name,-8} {t.TimeoutSeconds,3}s {t.MemoryMegabytes,5} MB  {t.Description}");
                return 0;
            case "limits" when args.Length == 2 && FuzzTargets.Find(args[1]) is { } lt:
                Console.WriteLine($"{lt.TimeoutSeconds} {lt.MemoryMegabytes} {lt.MaxInputBytes}");
                return 0;
            case "fuzz" when args.Length == 2 && FuzzTargets.Find(args[1]) is { } ft:
                return Fuzz(ft);
            case "repro" when args.Length >= 3 && FuzzTargets.Find(args[1]) is { } rt:
                return Repro(rt, args[2..]);
            case "extract-content" when args.Length >= 3:
                return ExtractContent(args[1], args[2..]);
            default:
                return Usage();
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: Excise.Fuzz list | limits <target> | fuzz <target> | repro <target> <file>... | extract-content <outdir> <pdf>...");
        Console.Error.WriteLine("targets: " + string.Join(", ", FuzzTargets.All.Select(t => t.Name)));
        return 2;
    }

    /// <summary>
    /// Under libFuzzer. A non-graceful exception is saved once per stack hash and the run
    /// continues, so one shallow bug does not end a 20-minute run. With
    /// <c>EXCISE_FUZZ_STRICT_HASH</c> set, only that hash is reported to libFuzzer as a
    /// crash: <c>-minimize_crash</c> then cannot drift to a different bug.
    /// Hangs are libFuzzer's <c>-timeout</c>; a process death (stack overflow) is a crash
    /// in the patched libfuzzer-dotnet driver. Memory: the managed heap is capped by
    /// <c>DOTNET_GCHeapHardLimit</c>, so an allocation bomb is an OutOfMemoryException.
    /// </summary>
    private static int Fuzz(FuzzTarget target)
    {
        long capBytes = (long)target.MemoryMegabytes * 1024 * 1024;
        long available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (available > capBytes + capBytes / 8)
        {
            Console.Error.WriteLine(
                $"excise-fuzz: the managed heap is not capped ({available / (1024 * 1024)} MB available, " +
                $"target budget {target.MemoryMegabytes} MB). Set DOTNET_GCHeapHardLimit; scripts/fuzz.sh does.");
            return 3;
        }

        var findings = Environment.GetEnvironmentVariable("EXCISE_FUZZ_FINDINGS");
        var strictHash = Environment.GetEnvironmentVariable("EXCISE_FUZZ_STRICT_HASH");

        Fuzzer.LibFuzzer.Run(span =>
        {
            if (span.Length > target.MaxInputBytes) return;
            var data = span.ToArray();
            try
            {
                target.Run(data);
            }
            catch (Exception ex) when (!AdversarialInputContract.IsGraceful(ex))
            {
                var finding = Classify(ex);
                if (strictHash != null)
                {
                    if (finding.Hash == strictHash) throw;
                    return;
                }
                if (findings != null) Save(findings, target, finding, data);
            }
            catch (Exception)
            {
                // Graceful: a typed refusal of a malformed document is the correct outcome.
            }
        });
        return 0;
    }

    private static int Repro(FuzzTarget target, string[] files)
    {
        int worst = 0;
        foreach (var file in files)
        {
            var data = File.ReadAllBytes(file);
            string verdict;
            Exception? error = null;
            // A dedicated thread with the main thread's 8 MB stack, so a recursion depth that
            // survives under libFuzzer also survives here.
            var worker = new Thread(() =>
            {
                try { target.Run(data); }
                catch (Exception ex) { error = ex; }
            }, maxStackSize: 8 * 1024 * 1024)
            { IsBackground = true };
            var clock = Stopwatch.StartNew();
            worker.Start();
            if (!worker.Join(TimeSpan.FromSeconds(target.TimeoutSeconds)))
            {
                verdict = $"hang (> {target.TimeoutSeconds}s)";
                worst = 1;
            }
            else if (error == null)
            {
                verdict = $"ok ({clock.ElapsedMilliseconds} ms)";
            }
            else if (AdversarialInputContract.IsGraceful(error))
            {
                verdict = $"graceful {error.GetType().Name}: {error.Message}";
            }
            else
            {
                var f = Classify(error);
                verdict = $"{f.Kind} {f.Hash} {error.GetType().FullName}: {error.Message}\n{f.Signature}\n{error.StackTrace}";
                worst = 1;
            }
            Console.WriteLine($"{file}: {verdict}");
            if (worst == 1 && verdict.StartsWith("hang", StringComparison.Ordinal))
                break; // the runaway thread cannot be stopped; later files would share its CPU
        }
        return worst;
    }

    private static int ExtractContent(string outDir, string[] pdfs)
    {
        Directory.CreateDirectory(outDir);
        int written = 0;
        foreach (var path in pdfs)
        {
            try
            {
                using var doc = PdfDocument.Open(File.ReadAllBytes(path));
                for (int p = 1; p <= Math.Min(doc.PageCount, 3); p++)
                {
                    var bytes = doc.GetPage(p).GetContentStreamBytes();
                    if (bytes.Length == 0 || bytes.Length > 64 * 1024) continue;
                    var name = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
                    File.WriteAllBytes(Path.Combine(outDir, name), bytes);
                    written++;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"skip {path}: {ex.GetType().Name}");
            }
        }
        Console.WriteLine($"{written} content streams written to {outDir}");
        return 0;
    }

    internal readonly record struct Finding(string Kind, string Hash, string Signature);

    /// <summary>
    /// Dedupe key (#2121): the exception type and the innermost excise frame, without offsets,
    /// so the same missing guard reached from different inputs hashes the same. The signature
    /// keeps the top four frames for the reader.
    /// </summary>
    internal static Finding Classify(Exception ex)
    {
        string kind = ex switch
        {
            OutOfMemoryException => "oom",
            InsufficientExecutionStackException => "stack",
            _ => "exception",
        };
        var methods = new StackTrace(ex, fNeedFileInfo: false).GetFrames()
            .Select(f => f.GetMethod())
            .Where(m => m?.DeclaringType != null)
            .ToList();
        // The top excise frames; the top frames of any assembly when excise is not on the stack.
        var core = methods.Where(m => m!.DeclaringType!.FullName?.StartsWith("Excise.Core", StringComparison.Ordinal) == true).ToList();
        var frames = (core.Count > 0 ? core : methods)
            .Take(4)
            .Select(m => $"{m!.DeclaringType!.FullName}.{m.Name}")
            .ToList();
        var signature = ex.GetType().FullName + " | " + string.Join(" < ", frames);
        // The hash keys on the type and the innermost frame only: Release inlining drops caller
        // frames differently in the instrumented and plain builds, and the same missing guard
        // reached through two callers is one bug.
        var key = ex.GetType().FullName + " | " + frames.FirstOrDefault();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
        return new Finding(kind, hash, signature);
    }

    private static void Save(string dir, FuzzTarget target, Finding finding, byte[] data)
    {
        var stem = Path.Combine(dir, $"{finding.Kind}-{finding.Hash}");
        if (File.Exists(stem)) return;
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(stem, data);
        File.WriteAllText(stem + ".txt", $"target: {target.Name}\nsignature: {finding.Signature}\n");
        Console.Error.WriteLine($"excise-fuzz: NEW {finding.Kind} {finding.Hash} {finding.Signature}");
    }
}
