using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Where a term is besides the pages, counted before anything is redacted (#2568): the bookmarks, comments and
/// document properties a redaction of it will cut. <see cref="RedactionCarrierAudit"/> counts what is left
/// afterwards, and more loosely; this uses the redaction's own matching rules.
/// </summary>
internal sealed record CarrierMentions(int Bookmarks, int Comments, int Properties)
{
    private static readonly string[] CommentKeys = ["Contents", "T", "Subj", "RC"];

    public static CarrierMentions Find(PdfDocument document, string term, RedactionOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(term)) return new CarrierMentions(0, 0, 0);
        bool Holds(string? value) =>
            !string.IsNullOrEmpty(value)
            && TermMatch.Holds(value, [term], options.CaseSensitive, options.WholeWord, options.Separators);

        return new CarrierMentions(
            Read(() => CountTitles(PdfOutlineParser.Parse(document), Holds)),
            Enumerable.Range(1, document.PageCount).Sum(page => Read(() => CountComments(document, page, Holds))),
            Read(() => CountProperties(document, Holds)));
    }

    // Unreadable: the redaction's own report says so. A count here would name something nobody saw.
    private static int Read(Func<int> count)
    {
        try { return count(); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return 0; }
    }

    private static int CountTitles(IReadOnlyList<PdfOutlineItem> items, Func<string?, bool> holds) =>
        items.Sum(item => (holds(item.Title) ? 1 : 0) + CountTitles(item.Children, holds));

    private static int CountComments(PdfDocument document, int pageNumber, Func<string?, bool> holds)
    {
        if (document.Resolve(document.GetPage(pageNumber).Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
            is not PdfArray annotations) return 0;
        return annotations.Select(document.Resolve).OfType<PdfDictionary>().Count(annotation =>
            annotation.GetNameOrNull("Subtype") is not ("Widget" or "Popup" or "Link")
            // A text box's drawn text is a match on the page.
            && !(annotation.GetNameOrNull("Subtype") == "FreeText" && annotation.GetOptional("AP") != null)
            && CommentKeys.Any(key => holds(Text(document, annotation, key))));
    }

    private static int CountProperties(PdfDocument document, Func<string?, bool> holds)
    {
        var fields = document.Info is { } info
            ? info.Keys.Count(key => holds(Text(document, info, key.Value)))
            : 0;
        // The packet restates the fields, so it counts only when it is the only place.
        return fields > 0 ? fields
            : document.GetXmpMetadata() is { } xmp && holds(Encoding.UTF8.GetString(xmp)) ? 1 : 0;
    }

    private static string? Text(PdfDocument document, PdfDictionary dictionary, string key) =>
        document.Resolve(dictionary.GetOptional(key) ?? PdfNull.Instance) is PdfString value ? value.Value : null;
}
