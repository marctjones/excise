using System.CommandLine;
using Excise.Core.Automation;

using Excise.Cli;

namespace Excise.Cli.Commands;

internal static class RenderCommand
{
    internal static Command Create()
    {
        var fileArgument = new Argument<FileInfo>("file") { Description = "PDF file" };
        var outputOption = new Option<FileInfo>("--output", "-o")
        {
            Description = "Output image file (PNG)",
            Required = true,
        };
        var pageOption = new Option<int>("--page", "-p")
        {
            Description = "Page number (1-based)",
            DefaultValueFactory = _ => 1,
        };
        var dpiOption = new Option<int>("--dpi")
        {
            Description = "Resolution in DPI",
            DefaultValueFactory = _ => 150,
        };
        var passwordOption = new Option<string?>("--password")
        {
            Description = "User password for encrypted PDFs",
        };
        var jsonOption = new Option<bool>("--json")
        {
            Description = "Write render result as JSON",
            DefaultValueFactory = _ => false,
        };
        var ignorePermissionsOption = CliPermissionOptions.CreateIgnorePermissionsOption();

        var command = new Command("render", "Render PDF page to image")
        {
            fileArgument,
            outputOption,
            pageOption,
            dpiOption,
            passwordOption,
            jsonOption,
            ignorePermissionsOption,
        };

        command.SetAction(parseResult =>
        {
            var file = parseResult.GetValue(fileArgument)!;
            if (!file.Exists)
            {
                Console.Error.WriteLine($"File not found: {file.FullName}");
                return 1;
            }

            var output = parseResult.GetValue(outputOption)!;
            var page = parseResult.GetValue(pageOption);
            var dpi = parseResult.GetValue(dpiOption);
            var json = parseResult.GetValue(jsonOption);

            try
            {
                if (!json)
                    Console.WriteLine($"Rendering page {page} at {dpi} DPI...");

                var result = RenderPageHandler.Execute(new RenderPageRequest(
                    file.FullName,
                    output.FullName,
                    parseResult.GetValue(passwordOption),
                    page,
                    dpi,
                    parseResult.GetValue(ignorePermissionsOption)));

                if (json)
                    WriteJson(result);
                else
                    WriteHuman(result);
                // #1679: stderr in both modes, so --json stdout stays parseable and a
                // human sees what the renderer recovered from. Exit stays 0 — a
                // recovered malformation is a drawn page with a note, not a failure;
                // a real OutOfMemoryException reaches the catch below and exits 1.
                if (result.Diagnostics is { Count: > 0 } notes)
                {
                    foreach (var note in notes)
                        Console.Error.WriteLine($"render note: {note}");
                }
                return 0;
            }
            catch (DocumentPageOutOfRangeException ex)
            {
                Console.Error.WriteLine($"Invalid page number. Document has {ex.PageCount} pages.");
                return 1;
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

    private static void WriteJson(RenderPageResult result)
    {
        var report = new RenderPageJsonReport(
            SchemaVersion: 1,
            Command: PdfCommandIds.RenderPage,
            Status: "PASS",
            InputPath: result.InputPath,
            OutputPath: result.OutputPath,
            PageNumber: result.PageNumber,
            Dpi: result.Dpi,
            Width: result.Width,
            Height: result.Height,
            OpenMs: Math.Round(result.OpenMs, 2),
            RenderMs: Math.Round(result.RenderMs, 2),
            WriteMs: Math.Round(result.WriteMs, 2),
            // IsDynamicCodeSupported is the runtime's own answer, not a guess from the file
            // layout: it is false in a Native AOT image and true under JIT/ReadyToRun.
            RuntimeMode: System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ? "jit" : "aot");
        Console.WriteLine(CliJson.Serialize(report, CliJsonContext.Default.RenderPageJsonReport));
    }

    private static void WriteHuman(RenderPageResult result)
    {
        Console.WriteLine($"Output size: {result.Width} x {result.Height} pixels");
        Console.WriteLine($"Saved to: {result.OutputPath}");
    }

    internal sealed record RenderPageJsonReport(
        int SchemaVersion,
        string Command,
        string Status,
        string InputPath,
        string OutputPath,
        int PageNumber,
        int Dpi,
        int Width,
        int Height,
        double OpenMs,
        double RenderMs,
        double WriteMs,
        /// <summary>
        /// "aot" or "jit" (#1389/#1387). The reference-performance bench compares renderMs
        /// across runs, and Native AOT and the JIT generate different code for the same
        /// source — no tiered recompilation or dynamic PGO under AOT. Comparing a number
        /// from one against a baseline recorded with the other is a hidden variable, so the
        /// binary states which it is rather than the bench guessing from the publish layout.
        /// </summary>
        string RuntimeMode);
}
