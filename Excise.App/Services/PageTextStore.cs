using System.Runtime.CompilerServices;
using Excise.Content.Text.Search;
using Excise.Core.Document;

namespace Excise.App.Services;

/// <summary>
/// Each page's text, and the page as Find searches it (<see cref="PageFind"/>), kept once
/// the page has been walked, for as long as the page object lives (#1485).
/// </summary>
/// <remarks>
/// <para><b>Why this exists.</b> Letters are bounded to a few pages per
/// document, so a search that read them re-walked every evicted page on every
/// keystroke. Search needs only the text and where each letter stands, which
/// takes a fraction of the memory, so those are kept for every walked page and
/// the letters are not. The document text index reads the same entries, so an
/// indexed document holds one copy, not two.</para>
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
internal static class PageTextStore
{
    private sealed record Entry(int Generation, PageText Page);

    /// <summary>What is kept of a page.</summary>
    /// <param name="Text">The page's text.</param>
    /// <param name="Find">The page as Find searches it; null when it could not be read.</param>
    /// <param name="ShowsOnlyPictures">
    /// The page draws something but no text (#2376): a scan, or letters drawn as shapes.
    /// </param>
    /// <param name="IsDamaged">Only the part of the page before the damage could be read.</param>
    internal sealed record PageText(string Text, PageFind? Find, bool ShowsOnlyPictures, bool IsDamaged = false)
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

        var (text, find, generation, isDamaged) = page.ReadForFind(cancellationToken);
        var fresh = new PageText(text, find,
            ShowsOnlyPictures: !isDamaged && string.IsNullOrWhiteSpace(text) && DrawsSomething(page),
            IsDamaged: isDamaged);
        Entries.AddOrUpdate(page, new Entry(generation, fresh));
        return fresh;
    }

    private static bool DrawsSomething(PdfPage page) =>
        !page.TryGetContentStreamBytes(out var content, out _) ||
        content.Any(b => b != 0 && !char.IsWhiteSpace((char)b));
}
