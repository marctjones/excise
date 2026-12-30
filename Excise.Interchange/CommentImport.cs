using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Interchange;

/// <summary>A comment on a page, found again by its name after the document was saved and read again.</summary>
internal readonly record struct CommentPlace(int PageNumber, string Name);

/// <summary>What importing comments did.</summary>
/// <param name="Added">Every annotation added, the review states too.</param>
/// <param name="Comments">How many of them a reader sees as comments or replies.</param>
/// <param name="AlreadyThere">How many comments the PDF had already.</param>
/// <param name="Problems">What was not imported and why, in sentences for the user.</param>
internal sealed record CommentImportResult(
    IReadOnlyList<CommentPlace> Added, int Comments, int AlreadyThere, IReadOnlyList<string> Problems);

/// <summary>
/// Adds the comments of a data file to a PDF. Only what describes the comment is copied: no action, no
/// script and no link to anything else.
/// </summary>
internal static class CommentImport
{
    internal static CommentImportResult Apply(PdfDocument document, FormsDataFile file) =>
        ApplyInSteps(document, file).Last()!;

    /// <summary>One comment a step, so that a window can stay in use between them (#2896). Only the last step has the result.</summary>
    internal static IEnumerable<CommentImportResult?> ApplyInSteps(PdfDocument document, FormsDataFile file)
    {
        var run = new CommentImportRun(document, file);
        foreach (var from in file.Annotations)
        {
            run.Add(from);
            yield return null;
        }
        run.LinkReplies();
        yield return run.Finish();
    }

    /// <summary>Take an import back. Nothing else on the pages is touched.</summary>
    internal static void Remove(PdfDocument document, IReadOnlyList<CommentPlace> places)
    {
        foreach (var page in places.GroupBy(p => p.PageNumber).Where(g => g.Key <= document.PageCount))
        {
            var names = page.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var annotation in document.GetPage(page.Key).GetAnnotations())
                if (annotation.Name is { } name && names.Contains(name))
                    document.RemoveAnnotation(page.Key, annotation);
        }
    }

    /// <summary>Remove what ties an appearance to the document it came from.</summary>
    internal static void CutTies(PdfObject look, PdfDocument document)
    {
        var resolved = document.Resolve(look);
        var forms = resolved is PdfStream one
            ? [one]
            : (resolved as PdfDictionary)?.Values.Select(document.Resolve).OfType<PdfStream>().ToArray() ?? [];
        foreach (var form in forms)
            foreach (var tie in PdfAnnotationTransfer.AppearanceTies)
                form.Remove(tie);
    }
}
