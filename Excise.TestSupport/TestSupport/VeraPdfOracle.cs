using Xunit;
using System.Diagnostics;

namespace Excise.TestSupport;

/// <summary>The veraPDF validator, for tests that check a file against PDF/A or PDF/UA. Skips without it.</summary>
internal static class VeraPdfOracle
{
    private static readonly string? Executable = Find();

    /// <summary>Fails unless veraPDF calls <paramref name="pdf"/> compliant with <paramref name="flavour"/> ("ua1", "2b", ...).</summary>
    public static async Task ShouldAccept(byte[] pdf, string flavour)
    {
        Assert.SkipWhen(Executable is null, "veraPDF not installed (~/verapdf/verapdf or PATH)");

        var path = Path.Combine(Path.GetTempPath(), $"excise-verapdf-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            var start = new ProcessStartInfo(Executable!)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var argument in new[] { "--format", "xml", "-f", flavour, path })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start)!;
            // Read both pipes at once: a full one would block veraPDF (#925).
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120_000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("veraPDF exceeded 120 seconds");
            }
            string report = await stdout;
            await stderr;
            Assert.True(report.Contains("isCompliant=\"true\"", StringComparison.Ordinal),
                $"not {flavour} compliant:\n{report[..Math.Min(report.Length, 4000)]}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string? Find()
    {
        var home = Environment.GetEnvironmentVariable("HOME") ?? "";
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Prepend(Path.Combine(home, "verapdf"));
        return folders.Select(folder => Path.Combine(folder, "verapdf")).FirstOrDefault(File.Exists);
    }
}
