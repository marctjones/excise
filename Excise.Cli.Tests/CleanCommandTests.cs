using System.Diagnostics;
using System.Text.Json;
using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary><c>excise clean</c>: what it writes, says and returns.</summary>
public sealed class CleanCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-clean-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, byte[] data)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static byte[] Hostile() =>
        UnsafeFeatureFixtures.ByItself(UnsafeFeatureFixtures.Actions.Single(a => a.Name == "launch-windows-program"));

    private static async Task<(int Exit, string Output, string Error)> RunAsync(params string[] arguments)
    {
        var here = Path.Combine(AppContext.BaseDirectory, typeof(CleanCommandTests).Assembly.GetName().Name!);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])
                 ["exec", "--runtimeconfig", here + ".runtimeconfig.json", "--depsfile", here + ".deps.json",
                  typeof(Program).Assembly.Location, .. arguments])
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output, await error);
    }

    [Fact]
    public async Task AHostileFile_GivesACopyThatTheScanPasses_AndStaysAsItIs()
    {
        var input = Write("in.pdf", Hostile());
        var output = Path.Combine(_folder, "out.pdf");

        var (exit, text, _) = await RunAsync("clean", input, output);

        exit.Should().Be(0);
        text.Should().Contain("Removed or repaired:").And.Contain(UnsafeFeatureFixtures.MissingProgram).And.Contain("can still be harmful");
        (await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken)).Should().Equal(Hostile());
        (await RunAsync("scan", output)).Exit.Should().Be(0);
    }

    [Fact]
    public async Task AnOrdinaryFile_GivesNoCopy()
    {
        var output = Path.Combine(_folder, "out.pdf");

        var (exit, text, _) = await RunAsync("clean", Write("in.pdf", new RawPdf().Build()), output, "--json");

        exit.Should().Be(0);
        File.Exists(output).Should().BeFalse();
        using var json = JsonDocument.Parse(text);
        json.RootElement.GetProperty("command").GetString().Should().Be("clean");
        json.RootElement.TryGetProperty("output", out var written).Should().Be(written.ValueKind != JsonValueKind.Undefined);
        written.ValueKind.Should().BeOneOf(JsonValueKind.Null, JsonValueKind.Undefined);
    }

    [Fact]
    public async Task TheOriginal_IsNeverOverwritten()
    {
        var input = Write("in.pdf", Hostile());

        var (exit, _, error) = await RunAsync("clean", input, input);

        exit.Should().Be(1);
        error.Should().Contain("Choose another path");
        (await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken)).Should().Equal(Hostile());
    }

    [Fact]
    public async Task ARestrictedFile_NeedsTheOverride()
    {
        byte[] restricted;
        using (var document = PdfDocument.Open(Hostile()))
            restricted = document.SaveToBytes(new PdfEncryptionOptions { UserPassword = "", OwnerPassword = "own", Permissions = -3904 });
        var input = Write("in.pdf", restricted);
        var output = Path.Combine(_folder, "out.pdf");

        (await RunAsync("clean", input, output)).Exit.Should().Be(1);
        File.Exists(output).Should().BeFalse();
        (await RunAsync("clean", input, output, "--ignore-permissions")).Exit.Should().Be(0);
        File.Exists(output).Should().BeTrue();
    }
}
