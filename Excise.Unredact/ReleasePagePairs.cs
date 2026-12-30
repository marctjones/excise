using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Excise.Core.Document;
using Excise.Objects;

namespace Excise.Unredact;

/// <summary>
/// Finds, for each page of a document, the page of another release that holds the same text. A release can have pages
/// added, left out or moved, so the page number alone doesn't say.
/// </summary>
internal static class ReleasePagePairs
{
    /// <summary>A phrase on more pages than this is a header or a form's own text, and tells no pages apart.</summary>
    private const int MostPagesWithPhrase = 20;

    /// <returns>Every page of <paramref name="document"/> with its counterpart, or null where there is none.</returns>
    public static IEnumerable<(int Page, int? Other)> Find(
        PdfDocument document, PdfDocument other, CancellationToken cancellationToken)
    {
        var pagesOf = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var p = 1; p <= other.PageCount; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var phrase in Phrases(other, p))
            {
                if (!pagesOf.TryGetValue(phrase, out var pages)) pagesOf[phrase] = pages = [];
                pages.Add(p);
            }
        }

        for (var p = 1; p <= document.PageCount; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var shared = new Dictionary<int, int>();
            var anyShared = false;
            foreach (var phrase in Phrases(document, p))
            {
                if (!pagesOf.TryGetValue(phrase, out var pages)) continue;
                anyShared = true;
                if (pages.Count > MostPagesWithPhrase) continue;
                foreach (var page in pages) shared[page] = shared.GetValueOrDefault(page) + 1;
            }

            if (shared.Count > 0)
                yield return (p, shared.OrderByDescending(x => x.Value).ThenBy(x => Math.Abs(x.Key - p)).First().Key);
            else
                yield return (p, anyShared && p <= other.PageCount ? p : null);
        }
    }

    /// <summary>Every three words in a row on the page.</summary>
    private static HashSet<string> Phrases(PdfDocument document, int pageNumber)
    {
        var phrases = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var words = document.GetPage(pageNumber).GetWords();
            for (var i = 0; i + 2 < words.Count; i++)
                phrases.Add($"{words[i].Text} {words[i + 1].Text} {words[i + 2].Text}");
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // No phrases, so the page is reported as one without a counterpart.
        }
        return phrases;
    }
}
