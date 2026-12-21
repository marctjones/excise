using System;
using System.IO;

namespace Excise.App.Services;

/// <summary>
/// Suggests filenames for saved PDF operations (redactions, page extractions, etc.)
/// </summary>
internal class FilenameSuggestionService
{
    /// <summary>
    /// Suggest a filename for a redacted version of a PDF
    /// </summary>
    /// <param name="originalPath">Path to the original PDF file</param>
    /// <returns>Suggested path with "_REDACTED" appended before extension</returns>
    /// <example>
    /// "C:\docs\contract.pdf" → "C:\docs\contract_REDACTED.pdf"
    /// </example>
    public string SuggestRedactedFilename(string originalPath)
    {
        if (string.IsNullOrEmpty(originalPath))
            throw new ArgumentException("Original path cannot be empty", nameof(originalPath));

        var name = Path.GetFileNameWithoutExtension(originalPath);
        var ext = Path.GetExtension(originalPath);
        var dir = Path.GetDirectoryName(originalPath) ?? string.Empty;

        var suggestedFilename = $"{name}_REDACTED{ext}";
        return string.IsNullOrEmpty(dir) ? suggestedFilename : Path.Combine(dir, suggestedFilename);
    }

    /// <summary>
    /// The bare file name Save As proposes (#2497): "contract copy.pdf", as Finder and Preview name a
    /// duplicate, so one click never lands on the original; "contract copy 2.pdf" and on when a copy
    /// already sits beside it.
    /// </summary>
    public string SuggestCopyFilename(string? originalPath)
    {
        if (string.IsNullOrWhiteSpace(originalPath))
            return "document.pdf";

        var dir = Path.GetDirectoryName(originalPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(originalPath);
        var name = $"{stem} copy.pdf";
        for (var n = 2; File.Exists(Path.Combine(dir, name)); n++)
            name = $"{stem} copy {n}.pdf";
        return name;
    }
}
