using AwesomeAssertions;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>
/// #2704: every command ends by itself, with its result or an error, on files built to hang a reader or
/// use up its memory. Each runs as its own process with 1 GB of memory, so a crash, which no test could
/// catch, is a failure here and not the end of the run.
/// </summary>
public sealed class HangingFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-hanging-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<string> FileNames => new(HangingFileFixtures.All.Select(f => f.Name));

    [Theory]
    [MemberData(nameof(FileNames))]
    public async Task EveryCommand_EndsWithAResultOrAnError(string name)
    {
        var (_, textIsReadable, build) = HangingFileFixtures.All.Single(f => f.Name == name);
        var pdf = Path.Combine(_folder, "in.pdf");
        await File.WriteAllBytesAsync(pdf, build(), TestContext.Current.CancellationToken);

        var runs = await Task.WhenAll(
            CommandProcess.RunAsync("info", pdf),
            CommandProcess.RunAsync("text", pdf),
            CommandProcess.RunAsync("render", pdf, "--output", Path.Combine(_folder, "out.png")),
            CommandProcess.RunAsync("redact", pdf, Path.Combine(_folder, "out.pdf"), "Ordinary"));

        foreach (var (command, exit, output) in runs)
        {
            exit.Should().NotBeNull($"{command} must end within {CommandProcess.TimeLimit.TotalSeconds} seconds");
            exit.Should().BeInRange(0, 9, $"{command} must not crash: {output}");
            if (exit != 0)
                output.Should().ContainAny(["rror", "This redaction was NOT clean"], $"{command} must say why it didn't succeed");
        }
        if (textIsReadable)
            runs[1].Output.Should().Contain(HangingFileFixtures.PageText, "the page itself is an ordinary one");
    }
}
