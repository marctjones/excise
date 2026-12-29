using System.Runtime.CompilerServices;
using Excise.Core.Document;
using Excise.Core.Redaction;

namespace Excise.App.Services;

/// <summary>
/// Each page's text and compact words (<see cref="IndexedWord"/>), kept once
/// the page has been walked, for as long as the page object lives (#1485).
/// </summary>
/// <remarks>
/// <para><b>Why this exists.</b> Letters are bounded to a few pages per
/// document, so a search that read <c>page.GetWords()</c> re-walked every
/// evicted page on every keystroke: repeat live search on
/// irs-1040-instructions.pdf went from ~25 ms to ~485 ms. Search needs only a
/// word's text and box, which is ~5 MB for that document where its letters
/// were ~80 MB, so those are kept for every walked page and the letters are
/// not. The document text index reads the same entries, so an indexed
/// document holds one copy, not two.</para>
/// <para><b>Invalidation.</b> Every entry is stamped with the page's
/// <see cref="PdfPage.TextContentGeneration"/> at the start of the walk that
/// produced it, and is served only while the page is still at that
/// generation. A content rewrite bumps the generation — the same event that
/// drops the page's cached letters — so the rewritten page is walked again on
/// its next read and a stale entry is replaced, never returned.</para>
/// <para>Redaction does not read this: it reads <c>page.Letters</c>, which
/// walks the page's current bytes, and searches them the same way
/// (<see cref="SearchablePage"/>).</para>
/// <para>Thread-safe: <see cref="ConditionalWeakTable{TKey,TValue}"/> is, and
/// a lost race only costs a walk, because a stale stamp is never served.</para>
/// </remarks>
internal static class PageWordStore
{
    private sealed record Entry(int Generation, PageText Page);

    /// <summary>A page's text and words.</summary>
    /// <param name="Text">The page's text.</param>
    /// <param name="Words">The page's words.</param>
    /// <param name="Find">The page as Find searches it; null when it could not be read.</param>
    /// <param name="ShowsOnlyPictures">
    /// The page draws something but no text (#2376): a scan, or letters drawn as shapes.
    /// </param>
    internal sealed record PageText(string Text, IReadOnlyList<IndexedWord> Words, PageFind? Find, bool ShowsOnlyPictures)
    {
        public bool HasText => !string.IsNullOrWhiteSpace(Text);
    }

    // Keyed weakly by the page object: an entry lives exactly as long as its
    // PdfPage, which lives as long as its document's page collection.
    private static readonly ConditionalWeakTable<PdfPage, Entry> Entries = new();

    internal static PageText Get(
        PdfPage page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (Entries.TryGetValue(page, out var entry) && entry.Generation == page.TextContentGeneration)
            return entry.Page;

        var (text, words, find, generation) = page.ExtractTextAndWordsWithoutRetainingLetters(cancellationToken);
        var fresh = new PageText(text, IndexedWord.FromWords(words), find,
            ShowsOnlyPictures: string.IsNullOrWhiteSpace(text) && DrawsSomething(page));
        Entries.AddOrUpdate(page, new Entry(generation, fresh));
        return fresh;
    }

    private static bool DrawsSomething(PdfPage page) =>
        !page.TryGetContentStreamBytes(out var content, out _) ||
        content.Any(b => b != 0 && !char.IsWhiteSpace((char)b));
}
