using System.CommandLine;
using Excise.Core.Primitives;
using Excise.Core.Safety;

namespace Excise.Cli.Commands;

internal static class ScanCommand
{
    internal const string ScopeNote =
        "This is not a virus scan. It looks for known signs of attack and damage, so a file with nothing found can still be harmful.";

    internal const int DamagedExitCode = 3;
    internal const int SuspiciousExitCode = 4;
    internal const int NotCheckedExitCode = 5;

    internal static Command Create()
    {
        var pathsArgument = new Argument<string[]>("path")
        {
            Description = "PDF files, or folders to look through for them",
            Arity = ArgumentArity.OneOrMore,
        };
        var jsonOption = new Option<bool>("--json")
        {
            Description = "Write the result of every file as JSON",
            DefaultValueFactory = _ => false,
        };
        var passwordOption = new Option<string?>("--password")
        {
            Description = "The user's or the owner's password for encrypted PDFs",
        };
        var limitOption = new Option<int>("--time-limit")
        {
            Description = "Give a file up after this many seconds",
            DefaultValueFactory = _ => 60,
        };
        limitOption.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 1 or > 86_400)
                result.AddError("--time-limit must be from 1 to 86400 seconds.");
        });

        var command = new Command("scan", "Look for signs that PDFs are hostile or damaged: actions that run by themselves, "
            + "attached programs, known attack scripts, data that unpacks to a huge size. Not a virus scan")
        {
            pathsArgument,
            jsonOption,
            passwordOption,
            limitOption,
        };

        command.SetAction(parseResult =>
        {
            try
            {
                var files = ScanHandler.FilesOf(parseResult.GetValue(pathsArgument)!);
                var asJson = parseResult.GetValue(jsonOption);
                var reports = new List<(string File, SafetyReport Report)>();
                foreach (var file in files)
                {
                    var report = ScanHandler.Check(file, parseResult.GetValue(passwordOption),
                        TimeSpan.FromSeconds(parseResult.GetValue(limitOption)));
                    reports.Add((file, report));
                    // As they come: a folder can take minutes. Of many files, only those with a result.
                    if (!asJson && (files.Count == 1 || report.Result != SafetyResult.NothingFound))
                        WriteHuman(file, report);
                }

                if (asJson)
                    WriteJson(reports);
                else
                    WriteSummary(reports);
                return ExitCode(reports);
            }
#pragma warning disable CA1031 // process boundary: every failure, out of memory included, prints an error and exits non-zero (#1679)
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }
#pragma warning restore CA1031
        });

        return command;
    }

    /// <summary>The most serious result of any file.</summary>
    private static int ExitCode(List<(string File, SafetyReport Report)> reports)
    {
        var results = reports.Select(r => r.Report.Result).ToHashSet();
        return results.Contains(SafetyResult.Suspicious) ? SuspiciousExitCode
            : results.Contains(SafetyResult.NotChecked) ? NotCheckedExitCode
            : results.Contains(SafetyResult.Damaged) ? DamagedExitCode : 0;
    }

    private static string Label(SafetyReport report) => report.Result switch
    {
        SafetyResult.Suspicious => "SUSPICIOUS",
        SafetyResult.Damaged => "damaged",
        SafetyResult.NotChecked => report.NeedsPassword ? "not checked, it needs a password" : "not checked",
        _ => "nothing found",
    };

    /// <summary>The finding's sentence and its page.</summary>
    internal static string Line(SafetyFinding finding) =>
        finding.Text + (finding.PageNumber is { } number ? $" (page {number})" : "");

    internal static ScanFindingJson JsonOf(SafetyFinding f) =>
        new(f.Level.ToString().ToLowerInvariant(), f.Kind.ToString(), f.Text, f.Detail.Length == 0 ? null : f.Detail, f.Count, f.PageNumber);

    private static void WriteHuman(string file, SafetyReport report)
    {
        Console.WriteLine($"{UnicodeTextSafety.EscapeForDisplay(file)}: {Label(report)}");
        foreach (var finding in report.Findings)
        {
            var mark = finding.Level switch { SafetyLevel.Suspicious => "!", SafetyLevel.Damaged => "~", _ => "-" };
            Console.WriteLine($"  {mark} {Line(finding)}");
        }
        if (report.NotCheckedReason is { } reason)
            Console.WriteLine($"  ~ {UnicodeTextSafety.EscapeForDisplay(reason)}");
    }

    private static void WriteSummary(List<(string File, SafetyReport Report)> reports)
    {
        if (reports.Count != 1)
        {
            int Count(SafetyResult result) => reports.Count(r => r.Report.Result == result);
            Console.WriteLine($"{reports.Count} files: {Count(SafetyResult.Suspicious)} suspicious, {Count(SafetyResult.Damaged)} damaged, "
                + $"{Count(SafetyResult.NotChecked)} not checked, {Count(SafetyResult.NothingFound)} with nothing found.");
        }
        Console.WriteLine(ScopeNote);
    }

    private static void WriteJson(List<(string File, SafetyReport Report)> reports)
    {
        var json = new ScanJsonReport(1, "scan", ScopeNote, [.. reports.Select(r => new ScanFileJson(
            r.File,
            r.Report.Result switch
            {
                SafetyResult.Suspicious => "suspicious",
                SafetyResult.Damaged => "damaged",
                SafetyResult.NotChecked => "not-checked",
                _ => "nothing-found",
            },
            r.Report.NotCheckedReason,
            r.Report.NeedsPassword,
            [.. r.Report.Findings.Select(JsonOf)]))]);
        Console.WriteLine(CliJson.Serialize(json, CliJsonContext.Default.ScanJsonReport));
    }

    internal sealed record ScanJsonReport(int SchemaVersion, string Command, string Note, IReadOnlyList<ScanFileJson> Files);

    internal sealed record ScanFileJson(
        string File, string Result, string? NotCheckedReason, bool NeedsPassword, IReadOnlyList<ScanFindingJson> Findings);

    internal sealed record ScanFindingJson(string Level, string Kind, string Text, string? Detail, long Count, int? Page);
}
