using System.CommandLine;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.IO;
using Excise.Objects.Primitives;
using Excise.Safety;

namespace Excise.Cli.Commands;

/// <summary><c>excise clean</c>: a copy without what <c>excise scan</c> finds suspicious or damaged.</summary>
internal static class CleanCommand
{
    private const string ScopeNote =
        "This is no virus cleaner. Only what the scan recognises was removed, so the copy can still be harmful.";

    internal static Command Create()
    {
        var inputArgument = new Argument<string>("input") { Description = "The PDF to clean. It is not changed" };
        var outputArgument = new Argument<string>("output") { Description = "Where to write the copy" };
        var passwordOption = new Option<string?>("--password")
        {
            Description = "The user's or the owner's password for an encrypted PDF. The copy keeps its protection",
        };
        var jsonOption = new Option<bool>("--json")
        {
            Description = "Write what was removed and what is left as JSON",
            DefaultValueFactory = _ => false,
        };
        var ignorePermissionsOption = CliPermissionOptions.CreateIgnorePermissionsOption();
        var command = new Command("clean", "Write a copy of a PDF without what 'scan' finds suspicious or damaged. "
            + "A suspicious file loses all its scripts, so its form no longer calculates, and signatures don't survive")
        {
            inputArgument,
            outputArgument,
            passwordOption,
            jsonOption,
            ignorePermissionsOption,
        };

        command.SetAction((parseResult, cancellationToken) =>
        {
            try
            {
                return Task.FromResult(Run(parseResult.GetValue(inputArgument)!, parseResult.GetValue(outputArgument)!,
                    parseResult.GetValue(passwordOption), parseResult.GetValue(jsonOption),
                    parseResult.GetValue(ignorePermissionsOption), cancellationToken));
            }
#pragma warning disable CA1031 // process boundary: every failure, out of memory included, prints an error and exits non-zero (#1679)
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return Task.FromResult(1);
            }
#pragma warning restore CA1031
        });
        return command;
    }

    private static int Run(string input, string output, string? password, bool asJson, bool ignorePermissions, CancellationToken cancellationToken)
    {
        if (!File.Exists(input))
            throw new FileNotFoundException($"File not found: {input}");
        if (PdfDocumentLifetime.PathsReferToSameFile(Path.GetFullPath(input), Path.GetFullPath(output)))
            throw new InvalidOperationException("The output path is the input file. Choose another path; the original is the only way back.");

        SafetyCleanedCopy copy;
        using (var file = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            copy = SafetyCleaner.Clean(file, password, authorize: document => DocumentPermissionGuard.Require(
                document, DocumentAction.ModifyContents, "cleaning", ignorePermissions), cancellationToken: cancellationToken);
        // A copy that differs from the file only in how it is written would look as if something had been wrong with it.
        var isWritten = copy.Before.Result != SafetyResult.NothingFound;
        if (isWritten)
            AtomicFileReplace.Write(output, stream => stream.Write(copy.Bytes));

        if (asJson)
            WriteJson(input, isWritten ? output : null, copy);
        else
            WriteHuman(input, isWritten ? output : null, copy);
        return copy.After.Result switch
        {
            SafetyResult.Suspicious => ScanCommand.SuspiciousExitCode,
            SafetyResult.Damaged => ScanCommand.DamagedExitCode,
            _ => copy.NotRemoved.Count > 0 ? ScanCommand.DamagedExitCode : 0,
        };
    }

    private static void WriteHuman(string input, string? output, SafetyCleanedCopy copy)
    {
        if (output == null)
        {
            Console.WriteLine($"{UnicodeTextSafety.EscapeForDisplay(input)}: nothing found, so no copy was written.");
            Console.WriteLine(ScanCommand.ScopeNote);
            return;
        }
        Console.WriteLine($"Saved {UnicodeTextSafety.EscapeForDisplay(output)}");
        List("Removed or repaired:", copy.Removed.Select(ScanCommand.Line));
        List("Removed with it:", Extras(copy));
        List("Still in the copy:", copy.Left.Select(ScanCommand.Line)
            .Concat(copy.NotRemoved.Select(n => $"{n.Carrier}: {n.RefusedReason}")));
        Console.WriteLine(ScopeNote);

        static void List(string title, IEnumerable<string> lines)
        {
            var all = lines.ToList();
            if (all.Count == 0)
                return;
            Console.WriteLine(title);
            foreach (var line in all)
                Console.WriteLine($"  - {line}");
        }
    }

    private static IEnumerable<string> Extras(SafetyCleanedCopy copy)
    {
        if (copy.ScriptsRemoved > 0)
            yield return $"scripts: {copy.ScriptsRemoved}. A form that calculates or checks what is typed no longer does";
        if (copy.AttachmentsRemoved > 0)
            yield return $"attachments: {copy.AttachmentsRemoved}";
        if (copy.SignaturesRemoved > 0)
            yield return $"certificate signatures: {copy.SignaturesRemoved}. They would not match the copy; the original keeps them";
    }

    private static void WriteJson(string input, string? output, SafetyCleanedCopy copy) =>
        Console.WriteLine(CliJson.Serialize(new CleanJsonReport(
            1, "clean", ScopeNote, input, output,
            [.. copy.Removed.Select(ScanCommand.JsonOf)], [.. copy.Left.Select(ScanCommand.JsonOf)],
            [.. copy.NotRemoved.Select(n => $"{n.Carrier}: {n.RefusedReason}")],
            copy.ScriptsRemoved, copy.AttachmentsRemoved, copy.SignaturesRemoved), CliJsonContext.Default.CleanJsonReport));

    /// <param name="Output">Null when nothing was found, and so no copy was written.</param>
    internal sealed record CleanJsonReport(
        int SchemaVersion, string Command, string Note, string Input, string? Output,
        IReadOnlyList<ScanCommand.ScanFindingJson> Removed, IReadOnlyList<ScanCommand.ScanFindingJson> Left,
        IReadOnlyList<string> NotRemoved, int ScriptsRemoved, int AttachmentsRemoved, int SignaturesRemoved);
}
