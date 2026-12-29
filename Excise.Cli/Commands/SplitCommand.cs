using System.CommandLine;
using System.Globalization;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Encryption;

namespace Excise.Cli.Commands;

internal static class SplitCommand
{
    internal static Command Create()
    {
        var inputArgument = new Argument<FileInfo>("input") { Description = "Input PDF file" };
        var outputOption = new Option<DirectoryInfo>("--output", "-o")
        {
            Description = "Output folder for split PDFs",
            Required = true,
        };
        var everyOption = new Option<int?>("--every")
        {
            Description = "Split into fixed-size chunks of N pages each (last chunk may be smaller)",
        };
        var singleOption = new Option<bool>("--single")
        {
            Description = "Split into one PDF per page",
            DefaultValueFactory = _ => false,
        };
        var bookmarksOption = new Option<bool>("--bookmarks")
        {
            Description = "Split at each root-level bookmark destination",
            DefaultValueFactory = _ => false,
        };
        var boundariesOption = new Option<string?>("--boundaries")
        {
            Description = "Comma-separated 1-based page numbers where a new output file starts, e.g. '1,5,10'",
        };
        var ignorePermissionsOption = CliPermissionOptions.CreateIgnorePermissionsOption();

        var command = new Command(
            "split",
            "Split a PDF into multiple documents by page count, boundaries, or bookmarks")
        {
            inputArgument,
            outputOption,
            everyOption,
            singleOption,
            bookmarksOption,
            boundariesOption,
            ignorePermissionsOption,
        };

        command.SetAction(parseResult =>
        {
            var input = parseResult.GetValue(inputArgument)!;
            var every = parseResult.GetValue(everyOption);
            var single = parseResult.GetValue(singleOption);
            var bookmarks = parseResult.GetValue(bookmarksOption);
            var boundariesText = parseResult.GetValue(boundariesOption);

            if (!input.Exists)
            {
                Console.Error.WriteLine($"File not found: {input.FullName}");
                return 1;
            }

            var selectedModes = new[]
            {
                every.HasValue,
                single,
                bookmarks,
                boundariesText != null,
            }.Count(selected => selected);
            if (selectedModes == 0)
            {
                Console.Error.WriteLine(
                    "Choose exactly one split mode: --every N, --single, --bookmarks, or --boundaries.");
                return 1;
            }
            if (selectedModes > 1)
            {
                Console.Error.WriteLine(
                    "Choose only one of --every, --single, --bookmarks, --boundaries.");
                return 1;
            }
            if (every is < 1)
            {
                Console.Error.WriteLine("--every must be at least 1.");
                return 1;
            }

            if (!TryParseBoundaries(boundariesText, out var boundaries, out var boundariesError))
            {
                Console.Error.WriteLine($"Invalid --boundaries '{boundariesText}': {boundariesError}.");
                return 1;
            }

            try
            {
                var mode = every.HasValue
                    ? SplitDocumentMode.Every
                    : single
                        ? SplitDocumentMode.Single
                        : bookmarks
                            ? SplitDocumentMode.Bookmarks
                            : SplitDocumentMode.Boundaries;
                var ignorePermissions = parseResult.GetValue(ignorePermissionsOption);
                using var document = PdfDocument.Open(input.FullName);
                if (boundaries.Any(index => index >= document.PageCount))
                {
                    Console.Error.WriteLine(
                        $"Invalid --boundaries '{boundariesText}': page {boundaries.Max() + 1} is past the end, " +
                        $"the document has {document.PageCount} page(s).");
                    return 1;
                }
                var result = PdfDocumentAssembly.Split(
                    document,
                    userPassword: null,
                    new SplitDocumentSpecification(mode, every ?? 1, boundaries),
                    parseResult.GetValue(outputOption)!.FullName,
                    Path.GetFileNameWithoutExtension(input.Name),
                    (source, operation) => DocumentPermissionGuard.Require(
                        source, DocumentAction.AssembleDocument, operation, ignorePermissions));

                Console.WriteLine($"Split into {result.WrittenPaths.Count} file(s)");
                foreach (var path in result.WrittenPaths)
                    Console.WriteLine($"  {path}");
                if (result.DroppedCatalogEntries.Count > 0)
                {
                    Console.WriteLine(
                        "  note: not conserved into the split outputs: " +
                        string.Join(", ", result.DroppedCatalogEntries.Select(entry => "/" + entry)));
                }
                if (result.AttachmentsLeftOut.Count > 0)
                    Console.WriteLine("  note: attached files left out: " + string.Join(", ", result.AttachmentsLeftOut));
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

    /// <summary>The 0-based pages that 1-based <paramref name="value"/> names; false when an entry isn't a page number.</summary>
    internal static bool TryParseBoundaries(string? value, out IReadOnlyList<int> boundaries, out string? error)
    {
        boundaries = [];
        error = null;
        if (value == null)
            return true;

        var pages = new List<int>();
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var page) || page < 1)
            {
                error = part.Length == 0
                    ? "an entry is empty"
                    : $"'{part}' is not a page number; pages count from 1";
                return false;
            }
            pages.Add(page - 1);
        }

        boundaries = pages;
        return true;
    }
}
