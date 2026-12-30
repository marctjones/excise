using Xunit;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// Independent saved-PDF text extraction through MuPDF's <c>mutool</c>.
/// Test code uses this instead of duplicating process discovery and invocation
/// in every corpus regression that needs a non-Excise oracle.
/// </summary>
internal static class MutoolTextOracle
{
    private static readonly string? Executable = FindOnPath("mutool");

    public static bool IsAvailable => Executable is not null;

    private static readonly Lazy<string> InstalledVersion = new(() =>
    {
        using var process = Process.Start(new ProcessStartInfo(Executable!, "-v") { RedirectStandardError = true, RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var banner = process.StandardError.ReadToEnd() + output.Result; // "mutool version 1.23.10"
        process.WaitForExit(30_000);
        return banner.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => char.IsDigit(w[0])) ?? "of an unknown version";
    });

    /// <summary>
    /// Skips where this mutool read a file in the way of a version that lacks what the test compares with (#2828).
    /// Only for that one reading: any other must fail. Call it after everything the test asserts about Excise.
    /// </summary>
    public static void SkipIfItLacks(string what, bool readAsWithoutIt) =>
        Xunit.Assert.SkipWhen(readAsWithoutIt, $"mutool {InstalledVersion.Value} {what}");

    public static string ExtractAllPages(byte[] pdf, string? password = null) => Extract(pdf, page: null, password);

    /// <summary>Text of one page (1-based).</summary>
    public static string ExtractPage(byte[] pdf, int page) => Extract(pdf, page);

    private static string Extract(byte[] pdf, int? page, string? password = null)
    {
        OracleTools.Require(Executable is not null, "mutool is not on PATH");

        var path = Path.Combine(Path.GetTempPath(), $"excise-mutool-text-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            var start = new ProcessStartInfo(Executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("draw");
            if (password is not null)
            {
                start.ArgumentList.Add("-p");
                start.ArgumentList.Add(password);
            }
            foreach (var argument in new[] { "-F", "txt", "-o", "-", path })
                start.ArgumentList.Add(argument);
            if (page is int number)
                start.ArgumentList.Add(number.ToString(System.Globalization.CultureInfo.InvariantCulture));

            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("mutool did not start");
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(30_000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("mutool text extraction exceeded 30 seconds");
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException(
                    $"mutool text extraction exited {process.ExitCode}: {stderr}");
            return stdout;
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// MuPDF's text with all whitespace and invisible format characters (soft hyphen, ZWSP, ...) removed and Unicode-folded (NFKC by
    /// default), so a comparison does not depend on spelling form (NFC/NFD,
    /// width, ligature, presentation form) or on the spaces MuPDF inserts around
    /// separate combining-mark glyphs. Fold the needle with <see cref="Fold"/>.
    /// </summary>
    public static string ExtractFolded(byte[] pdf, NormalizationForm form = NormalizationForm.FormKC) =>
        Fold(ExtractAllPages(pdf), form);

    /// <summary>Whitespace-stripped, normalised form used by <see cref="ExtractFolded"/>.</summary>
    public static string Fold(string text, NormalizationForm form = NormalizationForm.FormKC) =>
        string.Concat(text.Where(c => !char.IsWhiteSpace(c)
            && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)).Normalize(form);

    private static string? FindOnPath(string executable)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            var candidate = Path.Combine(directory, executable);
            if (File.Exists(candidate)) return candidate;
            if (File.Exists(candidate + ".exe")) return candidate + ".exe";
        }
        return null;
    }
}
