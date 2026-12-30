using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.Rendering;
using SkiaSharp;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>
/// Excise reads and draws the files of <c>tests/damaged-files</c> at least as well as the best other tool did,
/// and ends by itself on all of them. All files take about three minutes, so that is only on request:
/// <c>EXCISE_DAMAGED_FILES=1 dotnet test --project Excise.Cli.Tests --filter-class '*DamagedFileTests'</c>.
/// </summary>
public sealed class DamagedFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-damaged-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task DamagedFiles_AreReadAndDrawnAsWellAsByTheBestOtherTool()
    {
        RequireRequest();
        var pictures = new ConcurrentDictionary<string, Task<SKBitmap?>>();
        var failures = await FailuresOfAsync("damaged.tsv", async (file, failures) =>
        {
            var (name, seed, damage, words, drawn, shortfall) = (file[0], file[1], file[2], file[3], file[4] == "yes", file[5]);
            var whole = PathOf("file-types", "files", "pdf", seed);
            var pdf = Path.Combine(_folder, name + ".pdf");
            await File.WriteAllBytesAsync(pdf, DamagedFile.Apply(await File.ReadAllBytesAsync(whole), damage));

            var text = await CommandProcess.RunAsync("text", pdf, "--page", "1");
            var picture = Path.Combine(_folder, name + ".png");
            var render = await CommandProcess.RunAsync("render", pdf, "--output", picture, "--dpi", "72");
            CheckEnding(name, text, failures);
            CheckEnding(name, render, failures);
            if (shortfall.Length > 0)
                return;

            var lost = words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => !text.Output.Contains(word)).ToList();
            if (lost.Count > 0)
                failures.Add($"{name}: another tool reads \"{string.Join(' ', lost)}\"; text said: {text.Output.Trim()}");
            if (!drawn)
                return;
            var before = await pictures.GetOrAdd(seed, _ => DrawAsync(whole, Path.Combine(_folder, seed + ".png")));
            using var after = render.Exit == 0 ? SKBitmap.Decode(picture) : null;
            if (!LookTheSame(before, after))
                failures.Add($"{name}: another tool draws page 1 as before the damage; render said: {render.Output.Trim()}");
        });
        foreach (var picture in pictures.Values)
            (await picture)?.Dispose();

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task HostileFiles_EndAndShowWhatAnotherToolShows()
    {
        RequireRequest();
        var failures = await FailuresOfAsync("hostile.tsv", async (file, failures) =>
        {
            var (name, read, drawn, shortfall) = (file[0], file[2] == "yes", file[3] == "yes", file[5]);
            var pdf = await UnpackAsync(name);

            var info = await CommandProcess.RunWithMemoryAsync(CommandProcess.OneAndAHalfGigabytes, "info", pdf);
            var text = await CommandProcess.RunWithMemoryAsync(CommandProcess.OneAndAHalfGigabytes, "text", pdf);
            var render = await CommandProcess.RunWithMemoryAsync(CommandProcess.OneAndAHalfGigabytes, "render", pdf, "--output", Path.Combine(_folder, name + ".png"), "--dpi", "72");
            foreach (var run in new[] { info, text, render })
                CheckEnding(name, run, failures);
            if (shortfall.StartsWith("redacting", StringComparison.Ordinal))
                shortfall = "";
            else
                CheckEnding(name, await CommandProcess.RunWithMemoryAsync(CommandProcess.OneAndAHalfGigabytes, "redact", pdf, Path.Combine(_folder, name + "-out.pdf"), "Ordinary"), failures);
            if (shortfall.Length > 0)
                return;
            if (read && !text.Output.Contains(HangingFileFixtures.PageText))
                failures.Add($"{name}: another tool reads page 1; text said: {text.Output[..Math.Min(300, text.Output.Length)]}");
            if (drawn && render.Exit != 0)
                failures.Add($"{name}: another tool draws page 1; render said: {render.Output.Trim()}");
        });

        failures.Should().BeEmpty();
    }

    /// <summary>One file for each way of reading past damage. Always run.</summary>
    [Theory]
    [InlineData("cut-off-mupdf-1")] // the end is lost, and with it the table
    [InlineData("start-lost-linearized-3")] // no header, and every position is wrong
    [InlineData("few-bytes-cairo-1")] // the name of the table's filter
    [InlineData("many-bytes-linearized-3")] // a dictionary that is not closed
    [InlineData("many-bytes-mupdf-2")] // page 2 is lost, not page 1
    [InlineData("syntax-lost-restricted-aes-256-3")] // an encrypted file's trailer
    [InlineData("digits-changed-cairo-2")] // an object with the number of another one
    [InlineData("digits-changed-cairo-3")] // the table's /Size and /Root
    [InlineData("digits-changed-restricted-aes-256-2")] // the number of the encryption dictionary
    [InlineData("sector-zeroed-object-streams-2.0-2")] // an object stream
    [InlineData("sector-zeroed-mupdf-2")] // a font whose tables are not where it says
    [InlineData("sector-lost-libreoffice-pdfa-1")] // a font that alone knew its codes
    public void DamagedFile_IsReadAndDrawn(string name)
    {
        var file = File.ReadLines(PathOf("damaged-files", "damaged.tsv")).Select(line => line.Split('\t')).Single(line => line[0] == name);
        var whole = File.ReadAllBytes(PathOf("file-types", "files", "pdf", file[1]));

        using var document = PdfDocument.Open(DamagedFile.Apply(whole, file[2]));
        document.GetPage(1).GetReadableText().Text.Should().Contain("Excise sample document");

        using var undamaged = PdfDocument.Open(whole);
        using var before = Draw(undamaged);
        using var after = Draw(document);
        if (file[4] == "yes")
            LookTheSame(before, after).Should().BeTrue("page 1 looks as before the damage");
    }

    /// <summary>The quick ones of the files that hung or crashed Excise. Always run.</summary>
    [Theory]
    [InlineData("patterns-multiply")]
    [InlineData("letters-of-a-billion-points")]
    [InlineData("letter-codes-of-2-billion")]
    public async Task HostileFile_EndsAndShowsItsText(string name)
    {
        var pdf = await UnpackAsync(name);

        var text = await CommandProcess.RunAsync("text", pdf);
        var render = await CommandProcess.RunAsync("render", pdf, "--output", Path.Combine(_folder, name + ".png"), "--dpi", "72");

        text.Output.Should().Contain(HangingFileFixtures.PageText);
        render.Exit.Should().Be(0, render.Output);
    }

    private static SKBitmap Draw(PdfDocument document)
    {
        return new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
    }

    private async Task<string> UnpackAsync(string name)
    {
        var pdf = Path.Combine(_folder, name + ".pdf");
        await using var packed = new GZipStream(File.OpenRead(PathOf("damaged-files", "hostile", name + ".pdf.gz")), CompressionMode.Decompress);
        await using var unpacked = File.Create(pdf);
        await packed.CopyToAsync(unpacked);
        return pdf;
    }

    private static void RequireRequest() =>
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EXCISE_DAMAGED_FILES") == "1",
            "damaged files: set EXCISE_DAMAGED_FILES=1 to run it");

    private static string PathOf(params string[] parts) =>
        TestRepoLayout.FindFile(["tests", .. parts]) ?? throw new FileNotFoundException(Path.Combine(parts));

    private static async Task<IReadOnlyCollection<string>> FailuresOfAsync(string list, Func<string[], ConcurrentBag<string>, Task> check)
    {
        var failures = new ConcurrentBag<string>();
        var files = File.ReadLines(PathOf("damaged-files", list)).Where(line => line.Length > 0 && line[0] != '#');
        await Parallel.ForEachAsync(
            files,
            new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = TestContext.Current.CancellationToken },
            async (line, _) => await check(line.Split('\t'), failures));
        return failures.Order().ToList();
    }

    private static void CheckEnding(string name, (string Command, int? Exit, string Output) run, ConcurrentBag<string> failures)
    {
        if (run.Exit is not { } exit)
            failures.Add($"{name}: {run.Command} did not end within {CommandProcess.TimeLimit.TotalSeconds} seconds");
        else if (exit is < 0 or > 9 || run.Output.Contains("Unhandled exception"))
            failures.Add($"{name}: {run.Command} crashed: {run.Output}");
        else if (exit != 0 && !run.Output.Contains("rror") && !run.Output.Contains("NOT clean"))
            failures.Add($"{name}: {run.Command} ended with {exit} and didn't say why: {run.Output}");
    }

    private static async Task<SKBitmap?> DrawAsync(string pdf, string picture)
    {
        await CommandProcess.RunAsync("render", pdf, "--output", picture, "--dpi", "72");
        return SKBitmap.Decode(picture);
    }

    /// <summary>As <c>same</c> in measure.py: at most one pixel in a thousand differs visibly.</summary>
    private static bool LookTheSame(SKBitmap? one, SKBitmap? other)
    {
        if (one == null || other == null || one.Width != other.Width || one.Height != other.Height)
            return false;
        var (a, b) = (one.Pixels, other.Pixels);
        var different = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i].Red - b[i].Red) > 64 || Math.Abs(a[i].Green - b[i].Green) > 64 || Math.Abs(a[i].Blue - b[i].Blue) > 64)
                different++;
        }
        return different <= a.Length / 1000;
    }
}

/// <summary>The damage that a line of <c>damaged.tsv</c> does to a sample file.</summary>
internal static class DamagedFile
{
    /// <summary>The same edits as <c>apply</c> in <c>make.py</c>.</summary>
    internal static byte[] Apply(byte[] data, string edits)
    {
        foreach (var edit in edits.Split(' '))
        {
            var (what, values) = edit.Split(':', 2) is [var name, var rest] ? (name, rest.Split(',')) : (edit, []);
            var at = values.Length > 0 ? Math.Min(int.Parse(values[0], CultureInfo.InvariantCulture), data.Length) : 0;
            int EndOf(string length) => (int)Math.Min((long)at + int.Parse(length, CultureInfo.InvariantCulture), data.Length);
            data = what switch
            {
                "keep" => data[..at],
                "drop" => data[at..],
                "delete" => [.. data[..at], .. data[EndOf(values[1])..]],
                "insert" => [.. data[..at], .. Convert.FromHexString(values[1]), .. data[at..]],
                "set" => [.. data[..at], .. Convert.FromHexString(values[1]), .. data[Math.Min(at + values[1].Length / 2, data.Length)..]],
                "zero" => [.. data[..at], .. new byte[EndOf(values[1]) - at], .. data[EndOf(values[1])..]],
                "repeat" => [.. data[..EndOf(values[1])], .. data[at..]],
                "lf-to-crlf" => LineEnds(data, "\r\n"),
                "crlf-to-lf" => LineEnds(data, "\n"),
                "seven-bits" => Array.ConvertAll(data, b => (byte)(b & 127)),
                _ => throw new FormatException("Unknown damage: " + edit),
            };
        }
        return data;
    }

    private static byte[] LineEnds(byte[] data, string wanted) =>
        System.Text.Encoding.Latin1.GetBytes(System.Text.Encoding.Latin1.GetString(data)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n", wanted, StringComparison.Ordinal));
}
