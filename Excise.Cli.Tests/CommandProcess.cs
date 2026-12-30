using System.Diagnostics;

namespace Excise.Cli.Tests;

/// <summary>
/// Runs a command as its own process with 1 GB of memory, for files made to hang a reader, use up its memory
/// or crash it.
/// </summary>
internal static class CommandProcess
{
    private const string OneGigabyte = "40000000"; // hexadecimal, as the runtime reads it

    internal static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(30);

    /// <summary>What the other tools got in measure.py, for files that take that much elsewhere too.</summary>
    internal const string OneAndAHalfGigabytes = "60000000";

    /// <summary>The exit code is null for a command that had to be stopped.</summary>
    internal static Task<(string Command, int? Exit, string Output)> RunAsync(params string[] arguments)
        => RunWithMemoryAsync(OneGigabyte, arguments);

    internal static async Task<(string Command, int? Exit, string Output)> RunWithMemoryAsync(string heapLimit, params string[] arguments)
    {
        var here = Path.Combine(AppContext.BaseDirectory, typeof(CommandProcess).Assembly.GetName().Name!);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])
                 ["exec", "--runtimeconfig", here + ".runtimeconfig.json", "--depsfile", here + ".deps.json",
                  typeof(Program).Assembly.Location, .. arguments])
            start.ArgumentList.Add(argument);
        start.Environment["DOTNET_GCHeapHardLimit"] = heapLimit;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeLimit);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            return (arguments[0], null, "");
        }
        return (arguments[0], process.ExitCode, await output + await error);
    }
}
