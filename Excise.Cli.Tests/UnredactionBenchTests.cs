using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>
/// The benchmark of real failed redactions (scripts/score-unredaction-bench.py) keeps verdicts and no
/// recovered text (#1602). Here it runs on made-up documents, and everything it prints, saves or leaves in
/// the temporary folder is searched for the made-up answers.
/// </summary>
public class UnredactionBenchTests
{
    private const string Hidden = "Quagmire Zeppelin Obelisk";
    private const string NotInTheFile = "Marzipan Trombone Lighthouse";

    [Fact]
    public async Task ItsOutputAndFilesHoldNoRecoveredText()
    {
        var python = Python();
        Assert.SkipUnless(python != null, "python 3 is not on PATH");
        var script = TestRepoLayout.FindFile("scripts", "score-unredaction-bench.py");
        script.Should().NotBeNull();

        var root = Directory.CreateTempSubdirectory("excise-unredaction-bench-").FullName;
        try
        {
            var documents = Directory.CreateDirectory(Path.Combine(root, "documents")).FullName;
            var written = Directory.CreateDirectory(Path.Combine(root, "written")).FullName;
            var page = new UnredactFixtures.Page(
                $"BT /F1 14 Tf 72 700 Td ({Hidden}) Tj ET\nq 0 0 0 rg 68 694 260 24 re f Q\n", null, null);
            File.WriteAllBytes(Path.Combine(documents, "planted.pdf"), UnredactFixtures.Build(page));
            File.WriteAllText(Path.Combine(documents, "broken.pdf"), Hidden);
            var answers = Path.Combine(root, "answers.tsv");
            File.WriteAllLines(answers,
            [
                Answer("planted", "phrase", Hidden),
                Answer("planted", "phrase", NotInTheFile),
                Answer("planted", "nothing", null),
                Answer("broken", "phrase", Hidden),
            ]);

            var output = await RunAsync(python!, written,
                [script!, "--answers", answers, "--files", documents, "--output", Path.Combine(written, "results"), "--", .. ExciseCommand()]);

            var saved = Directory.GetFiles(Path.Combine(written, "results")).Should().ContainSingle().Subject;
            var verdicts = File.ReadAllLines(saved).Skip(2).Take(4).Select(line => line.Split('\t')[0]);
            verdicts.Should().Equal(
                ["right", "MISSED", "WRONG, read something", "no report"],
                "unredact has to read the hidden words, or their absence below proves nothing");
            File.ReadAllLines(saved).Should().Contain("1 text under a box\t3\t1\t0\t1\t1\t1\t1");

            var places = Directory.GetFiles(written, "*", SearchOption.AllDirectories)
                .ToDictionary(path => Path.GetRelativePath(written, path), path => Path.GetFileName(path) + File.ReadAllText(path));
            places["what it printed"] = output;
            var words = $"{Hidden} {NotInTheFile}".Split(' ');
            places.Where(place => words.Any(word => place.Value.Contains(word, StringComparison.OrdinalIgnoreCase)))
                .Select(place => place.Key)
                .Should().BeEmpty("the benchmark keeps verdicts only");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string Answer(string id, string expect, string? phrase)
    {
        var letters = string.Concat((phrase ?? "").Where(char.IsLetterOrDigit)).ToLowerInvariant();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(letters)));
        return string.Join('\t', id, "1", "1", expect, phrase == null ? "-" : $"{letters.Length}", phrase == null ? "-" : hash, "-", "-", "made up");
    }

    private static string[] ExciseCommand()
    {
        var here = Path.Combine(AppContext.BaseDirectory, typeof(UnredactionBenchTests).Assembly.GetName().Name!);
        return ["dotnet", "exec", "--runtimeconfig", here + ".runtimeconfig.json", "--depsfile", here + ".deps.json", typeof(Program).Assembly.Location];
    }

    private static string? Python() => new[] { "python3", "python" }.FirstOrDefault(name =>
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(name, ["-c", "import sys; sys.exit(sys.version_info < (3, 9))"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    });

    private static async Task<string> RunAsync(string python, string temporary, string[] arguments)
    {
        var start = new ProcessStartInfo(python, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var name in (string[])["TMPDIR", "TEMP", "TMP"])
            start.Environment[name] = temporary;
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return await output + await error;
    }
}
