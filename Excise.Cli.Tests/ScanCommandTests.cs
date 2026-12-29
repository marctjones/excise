using System.Diagnostics;
using System.Text.Json;
using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.Core.Safety;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary><c>excise scan</c>: which files it looks at, what it prints and how it ends.</summary>
public sealed class ScanCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-scan-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, byte[] data)
    {
        var path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    private string Ordinary(string name = "ordinary.pdf") => Write(name, new RawPdf().Build());

    private string Hostile(string name = "hostile.pdf") =>
        Write(name, UnsafeFeatureFixtures.ByItself(UnsafeFeatureFixtures.Actions.Single(a => a.Name == "launch-windows-program")));

    private string Damaged(string name = "damaged.pdf") =>
        Write(name, [.. new RawPdf().Build(), .. "\n90 0 obj\n<< /Unused true >>\nendobj\n"u8]);

    private static async Task<(int Exit, string Output, string Error)> RunAsync(params string[] arguments)
    {
        var here = Path.Combine(AppContext.BaseDirectory, typeof(ScanCommandTests).Assembly.GetName().Name!);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])
                 ["exec", "--runtimeconfig", here + ".runtimeconfig.json", "--depsfile", here + ".deps.json",
                  typeof(Program).Assembly.Location, "scan", .. arguments])
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output, await error);
    }

    [Fact]
    public async Task OneFile_SaysWhatWasFound_AndTheExitCodeTellsTheResult()
    {
        var runs = await Task.WhenAll(
            RunAsync(Ordinary()), RunAsync(Damaged()), RunAsync(Hostile()),
            RunAsync(Write("letter.pdf", "not a PDF"u8.ToArray())), RunAsync(Path.Combine(_folder, "missing.pdf")));

        runs.Select(r => r.Exit).Should().Equal(
            0, ScanCommand.DamagedExitCode, ScanCommand.SuspiciousExitCode, ScanCommand.NotCheckedExitCode, 1);
        runs[0].Output.Should().Contain("nothing found").And.Contain("not a virus scan").And.NotContain("safe");
        runs[2].Output.Should().Contain("SUSPICIOUS").And.Contain(UnsafeFeatureFixtures.MissingProgram);
        runs[4].Error.Should().Contain("File not found");
    }

    [Fact]
    public async Task AFolder_ListsOnlyFilesWithAResult_AndEndsWithTheWorst()
    {
        Ordinary();
        Damaged("more/damaged.PDF");
        Hostile("more/hostile.pdf");
        Write("notes.txt", "not a PDF"u8.ToArray());

        var (exit, output, _) = await RunAsync(_folder);

        exit.Should().Be(ScanCommand.SuspiciousExitCode);
        output.Should().Contain("3 files: 1 suspicious, 1 damaged, 0 not checked, 1 with nothing found.")
            .And.Contain("hostile.pdf: SUSPICIOUS").And.Contain("damaged.PDF: damaged").And.NotContain("ordinary.pdf");
    }

    [Fact]
    public async Task Json_HasEveryFile()
    {
        var (exit, output, _) = await RunAsync(Ordinary(), Hostile(), "--json");

        exit.Should().Be(ScanCommand.SuspiciousExitCode);
        using var json = JsonDocument.Parse(output);
        var files = json.RootElement.GetProperty("files").EnumerateArray().ToList();
        files.Select(f => f.GetProperty("result").GetString()).Should().Equal("nothing-found", "suspicious");
        files[1].GetProperty("findings")[0].GetProperty("kind").GetString().Should().Be(nameof(SafetyFindingKind.ProgramStartsByItself));
    }

    [Fact]
    public void AFileThatTakesTooLong_IsGivenUp()
    {
        var report = ScanHandler.Check(Ordinary(), password: null, TimeSpan.Zero);

        report.Result.Should().Be(SafetyResult.NotChecked);
        report.NotCheckedReason.Should().Contain("longer than");
    }
}
