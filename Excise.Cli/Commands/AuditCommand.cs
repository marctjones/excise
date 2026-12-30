using System.CommandLine;
using System.Text.Json.Serialization;
using Excise.HiddenContent;
using Excise.Objects.Primitives;
using Excise.Redaction;

using Excise.Cli;

namespace Excise.Cli.Commands;

internal static class AuditCommand
{
    internal static Command Create()
    {
        var fileArgument = new Argument<FileInfo>("file") { Description = "PDF file to audit" };
        var jsonOption = new Option<bool>("--json")
        {
            Description = "Emit machine-readable JSON instead of the human-readable report",
            DefaultValueFactory = _ => false,
        };
        var command = new Command(
            "audit",
            "Detect text hidden behind opaque overlays (black-box redaction audit)")
        {
            fileArgument,
            jsonOption,
        };

        command.SetAction(parseResult =>
        {
            var file = parseResult.GetValue(fileArgument)!;
            if (!file.Exists)
            {
                Console.Error.WriteLine($"File not found: {file.FullName}");
                return 1;
            }

            try
            {
                var result = AuditInspectionHandler.Execute(new AuditInspectionRequest(
                    file.FullName,
                    Password: null));

                if (parseResult.GetValue(jsonOption))
                    WriteJson(result);
                else
                    WriteHuman(result);
                return result.TotalHitCount == 0 ? 0 : 2;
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

    private static void WriteHuman(AuditInspectionResult result)
    {
        if (result.TotalHitCount == 0)
        {
            Console.WriteLine("✓ No hidden text detected in the PDF's text.");
        }
        else
        {
            Console.WriteLine($"✗ {result.StructuralHits.Count} structural hidden-text leak(s):");
            foreach (var hit in result.StructuralHits)
            {
                Console.WriteLine(
                    $"  Page {hit.PageNumber} at ({hit.BoundingBox.Left:F1}, {hit.BoundingBox.Bottom:F1}): " +
                    $"\"{hit.Text}\" covered by {hit.HiddenBy}");
            }
        }

        // #2413: the audit reads the PDF's structure, not pixels; a file with an
        // image says so instead of letting "no hidden text" read as covering it.
        if (result.ImageTextNotChecked)
            Console.WriteLine(ImageTextCoverage.AuditNote);
    }

    private static void WriteJson(AuditInspectionResult result)
    {
        var report = new AuditJsonReport(
            Structural: result.StructuralHits.Select(hit => new StructuralHitJson(
                Page: hit.PageNumber,
                Text: hit.Text,
                BoundingBox: Box(hit.BoundingBox),
                HiddenBy: hit.HiddenBy)).ToArray(),
            NotChecked: result.ImageTextNotChecked ? [ImageTextCoverage.AuditNote] : []);
        Console.WriteLine(CliJson.Serialize(report, CliJsonContext.Default.AuditJsonReport));
    }

    private static double[] Box(PdfRectangle rectangle)
        => [rectangle.Left, rectangle.Bottom, rectangle.Right, rectangle.Top];

    internal sealed record AuditJsonReport(
        IReadOnlyList<StructuralHitJson> Structural,
        [property: JsonPropertyName("not_checked")] IReadOnlyList<string> NotChecked);

    internal sealed record StructuralHitJson(
        int Page,
        string Text,
        [property: JsonPropertyName("bbox")] double[] BoundingBox,
        [property: JsonPropertyName("hidden_by")] string HiddenBy);
}
