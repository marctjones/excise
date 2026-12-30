using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Parsing;
using System.Runtime.ExceptionServices;

namespace Excise.Cli.Commands;

internal static class TextInspectionHandler
{
    internal static TextInspectionResult Execute(
        TextInspectionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FilePath);
        cancellationToken.ThrowIfCancellationRequested();

        var file = new FileInfo(request.FilePath);
        if (!file.Exists)
            throw new FileNotFoundException("The PDF input file does not exist.", file.FullName);

        using var document = string.IsNullOrEmpty(request.Password)
            ? PdfDocument.Open(file.FullName)
            : PdfDocument.Open(file.FullName, new PdfOpenOptions { UserPassword = request.Password });
        cancellationToken.ThrowIfCancellationRequested();

        DocumentPermissionGuard.Require(
            document,
            DocumentAction.Extract,
            "text extraction",
            request.IgnorePermissions,
            request.ForAccessibility,
            accessibilityHint: request.AccessibilityHint,
            overrideHint: request.OverrideHint);

        if (request.PageNumber is { } requestedPage &&
            (requestedPage < 1 || requestedPage > document.PageCount))
        {
            throw new DocumentPageOutOfRangeException(requestedPage, document.PageCount);
        }

        var firstPage = request.PageNumber ?? 1;
        var lastPage = request.PageNumber ?? document.PageCount;
        var pages = new TextPageResult[lastPage - firstPage + 1];
        Exception? failure = null;
        for (var pageNumber = firstPage; pageNumber <= lastPage; pageNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var (text, missing) = document.GetPage(pageNumber).GetReadableText();
                pages[pageNumber - firstPage] = new TextPageResult(pageNumber, text, missing);
            }
            catch (Exception ex) when (ex is PdfParseException or InvalidOperationException and not ObjectDisposedException or NotSupportedException or InvalidDataException)
            {
                // One lost page doesn't cost the others.
                failure ??= ex;
                pages[pageNumber - firstPage] = new TextPageResult(pageNumber, "", ex.Message, IsUnreadable: true);
            }
        }
        if (failure != null && pages.All(page => page.IsUnreadable))
            ExceptionDispatchInfo.Throw(failure);

        return new TextInspectionResult(
            file.FullName,
            document.PageCount,
            request.PageNumber,
            pages);
    }
}

internal readonly record struct TextInspectionRequest(
    string FilePath,
    string? Password,
    int? PageNumber,
    bool IgnorePermissions,
    bool ForAccessibility,
    string AccessibilityHint = "--for-accessibility",
    string OverrideHint = "--ignore-permissions");

internal sealed record TextInspectionResult(
    string FilePath,
    int PageCount,
    int? SelectedPageNumber,
    IReadOnlyList<TextPageResult> Pages);

/// <param name="PageNumber">From 1.</param>
/// <param name="Text">The page's text, or what can still be read of it.</param>
/// <param name="Missing">Why not all of a damaged page's text is there; null for any other page.</param>
/// <param name="IsUnreadable">Nothing of the page could be read.</param>
internal sealed record TextPageResult(
    int PageNumber,
    string Text,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Missing = null,
    [property: System.Text.Json.Serialization.JsonIgnore]
    bool IsUnreadable = false);

internal sealed class DocumentPageOutOfRangeException(int pageNumber, int pageCount)
    : ArgumentOutOfRangeException(
        nameof(pageNumber),
        pageNumber,
        $"Page {pageNumber} is outside the document range 1..{pageCount}.")
{
    internal int PageNumber { get; } = pageNumber;

    internal int PageCount { get; } = pageCount;
}
