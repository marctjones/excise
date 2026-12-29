using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Redaction.Recovery;

namespace Excise.Cli.Commands;

/// <summary>Reads the files of <c>--words-from</c>: PDFs, saved articles and word lists, and folders of them.</summary>
internal static class UnredactWordFiles
{
    private static readonly string[] Known = [".pdf", ".txt", ".html", ".htm", ".xhtml", ".md", ".tsv"];

    /// <summary>The words of all files, and for each file that gave none, its name and why.</summary>
    public static (CandidateWords Words, IReadOnlyList<string> NotRead) Read(
        IReadOnlyList<string>? paths, string redactedFile, CancellationToken cancellationToken)
    {
        var words = new CandidateWords();
        var notRead = new List<string>();
        var redacted = Path.GetFullPath(redactedFile);
        var files = (paths ?? []).SelectMany(FilesIn).Select(Path.GetFullPath).Distinct(StringComparer.Ordinal)
            // Its own words are tested anyway, and would otherwise count as another file's.
            .Where(file => file != redacted);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            try
            {
                if (IsPdf(file))
                {
                    using var document = PdfDocument.Open(file);
                    if (words.AddPdf(document, name) is > 0 and var pages) notRead.Add($"{name}: {pages} of {document.PageCount} page(s) could not be read");
                }
                else
                {
                    words.AddFileText(File.ReadAllText(file), name);
                }
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { notRead.Add($"{name}: {ex.Message}"); }
        }
        return (words, notRead);
    }

    private static IEnumerable<string> FilesIn(string path) => !Directory.Exists(path)
        ? [path]
        : Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Where(file => Known.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal);

    private static bool IsPdf(string file)
    {
        if (Path.GetExtension(file).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return true;
        using var stream = File.OpenRead(file);
        Span<byte> start = stackalloc byte[5];
        return stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.SequenceEqual("%PDF-"u8);
    }
}
