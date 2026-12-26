using System.CommandLine;
using Excise.Core.Operations;
using Excise.Core.Encryption;

namespace Excise.Cli.Commands;

internal static class MergeCommand
{
    internal static Command Create()
    {
        var inputOption = new Option<string[]>("--input", "-i")
        {
            Description = "Source PDF file to merge, in order. Repeat for multiple sources.",
            AllowMultipleArgumentsPerToken = false,
        };
        var outputOption = new Option<FileInfo>("--output", "-o")
        {
            Description = "Output PDF path",
            Required = true,
        };
        var ignorePermissionsOption = CliPermissionOptions.CreateIgnorePermissionsOption();

        var command = new Command(
            "merge",
            "Combine pages from multiple PDFs into a new document, preserving links, bookmarks, and form fields")
        {
            inputOption,
            outputOption,
            ignorePermissionsOption,
        };

        command.SetAction(parseResult =>
        {
            var inputs = parseResult.GetValue(inputOption);
            if (inputs == null || inputs.Length == 0)
            {
                Console.Error.WriteLine("At least one --input <file> is required.");
                return 1;
            }

            // Keep the established adapter-level diagnostic. PdfDocumentAssembly
            // also validates its inputs for non-CLI callers, but its exception
            // text is not the CLI's public text-output contract.
            foreach (var path in inputs)
            {
                if (!File.Exists(path))
                {
                    Console.Error.WriteLine($"File not found: {path}");
                    return 1;
                }
            }

            try
            {
                var ignorePermissions = parseResult.GetValue(ignorePermissionsOption);
                var result = PdfDocumentAssembly.Merge(
                    inputs,
                    parseResult.GetValue(outputOption)!.FullName,
                    (document, operation) => DocumentPermissionGuard.Require(
                        document, DocumentAction.AssembleDocument, operation, ignorePermissions));
                Console.WriteLine(
                    $"Merged {inputs.Length} document(s), {result.PageCount} page(s) total");
                try
                {
                    using var merged = Excise.Core.Document.PdfDocument.Open(result.OutputPath);
                    if (AssembledDocuments.DocumentAttachmentNames(merged).Count > 0)
                        Console.WriteLine("  Files attached to the documents were kept.");
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException
                    or Excise.Core.Parsing.PdfParseException
                    or Excise.Core.Parsing.PdfEncryptionNotSupportedException)
                {
                    // An encrypted combined file stays closed here; the attachments were still copied.
                }
                if (result.DroppedCatalogEntries.Count > 0)
                {
                    Console.WriteLine(
                        "  note: not conserved from the primary source's catalog: " +
                        string.Join(", ", result.DroppedCatalogEntries.Select(entry => "/" + entry)));
                }
                Console.WriteLine($"Output: {result.OutputPath}");
                return 0;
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
}
