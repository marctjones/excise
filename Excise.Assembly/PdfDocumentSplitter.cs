using Excise.Core.Document;
using Excise.Objects;

namespace Excise.Assembly;

/// <summary>
/// Splits a single document into multiple output documents by one of
/// several page-grouping policies (#628).
/// </summary>
/// <remarks>
/// Reuses <see cref="PdfDocumentMerger.ClonePagesInto"/> (phases 1-2 of the
/// merge pipeline: reserve, then fill) for each output fragment — so a
/// link between two pages that land in the <em>same</em> fragment resolves
/// correctly, a free correctness improvement over the old single-page
/// clone path. Deliberately does not splice outlines or AcroForm fields
/// (#628's split scope does not ask for it, and a bookmark tree or field
/// list built for the whole source document is not meaningfully
/// splittable per-fragment without inventing behavior nobody asked for).
/// </remarks>
public static class PdfDocumentSplitter
{
    /// <summary>
    /// Extract a single subset in caller-provided order. Indices are 0-based.
    /// Catalog identity follows the same allowlist as split: page-independent
    /// /Metadata and /OutputIntents are conserved; page-dependent structures
    /// such as /PageLabels and /StructTreeRoot require remapping and are omitted.
    /// Descriptive XMP is copied verbatim and may describe the original document.
    /// See issue #1948 and <see cref="PdfDocumentMerger.CatalogEntriesNotConserved"/>.
    /// </summary>
    public static PdfDocument ExtractPages(PdfDocument source, IReadOnlyList<int> pageIndices)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pageIndices);
        if (pageIndices.Count == 0)
            throw new ArgumentException("At least one page is required.", nameof(pageIndices));
        if (pageIndices.Any(index => index < 0 || index >= source.PageCount))
            throw new ArgumentOutOfRangeException(nameof(pageIndices));

        return BuildFragments(source, [pageIndices])[0];
    }

    /// <summary>Split into fixed-size chunks of <paramref name="pagesPerChunk"/> pages each; the last chunk may be smaller.</summary>
    public static IReadOnlyList<PdfDocument> SplitEveryNPages(PdfDocument source, int pagesPerChunk) =>
        Split(source, new SplitDocumentSpecification(SplitDocumentMode.Every, pagesPerChunk));

    /// <summary>
    /// Split at explicit 0-based page boundaries: each entry in
    /// <paramref name="startIndices"/> begins a new fragment that runs up
    /// to (but not including) the next start index, or the end of the
    /// document for the last one. <c>[0]</c> is implied if the first
    /// entry isn't 0.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An entry is not a page of the document.</exception>
    public static IReadOnlyList<PdfDocument> SplitAtPageBoundaries(PdfDocument source, IReadOnlyList<int> startIndices) =>
        Split(source, new SplitDocumentSpecification(SplitDocumentMode.Boundaries, Boundaries: startIndices));

    /// <summary>Burst into one single-page document per page, in order.</summary>
    public static IReadOnlyList<PdfDocument> SplitToSinglePages(PdfDocument source) =>
        Split(source, new SplitDocumentSpecification(SplitDocumentMode.Single));

    /// <summary>
    /// Split at each root-level outline (bookmark) entry: every top-level
    /// bookmark's destination page starts a new fragment. Pages before the
    /// first bookmark (if any) form a leading fragment. Falls back to a
    /// single fragment containing the whole document if the source has no
    /// resolvable root-level outline destinations.
    /// </summary>
    public static IReadOnlyList<PdfDocument> SplitAtBookmarks(PdfDocument source) =>
        Split(source, new SplitDocumentSpecification(SplitDocumentMode.Bookmarks));

    internal static IReadOnlyList<PdfDocument> Split(PdfDocument source, SplitDocumentSpecification specification) =>
        BuildFragments(source, PageGroups(source, specification));

    /// <summary>The 0-based pages of each file a split makes, without making them.</summary>
    internal static IReadOnlyList<IReadOnlyList<int>> PageGroups(PdfDocument source, SplitDocumentSpecification specification)
    {
        ArgumentNullException.ThrowIfNull(source);
        switch (specification.Mode)
        {
            case SplitDocumentMode.Every:
                ArgumentOutOfRangeException.ThrowIfLessThan(specification.PagesPerChunk, 1, "pagesPerChunk");
                return Chunks(source, specification.PagesPerChunk);
            case SplitDocumentMode.Single:
                return Chunks(source, 1);
            case SplitDocumentMode.Bookmarks:
                return GroupsAt(source, PdfOutlineParser.Parse(source)
                    .Where(item => item.PageNumber is > 0)
                    .Select(item => item.PageNumber!.Value - 1));
            case SplitDocumentMode.Boundaries:
                if (specification.Boundaries is not { Count: > 0 } startIndices)
                    throw new ArgumentException("At least one boundary is required.", nameof(specification));
                foreach (var index in startIndices)
                {
                    if (index < 0 || index >= source.PageCount)
                        throw new ArgumentOutOfRangeException(
                            nameof(specification), index, $"A boundary is a 0-based page of the document, 0 to {source.PageCount - 1}.");
                }
                return GroupsAt(source, startIndices);
            default:
                throw new ArgumentOutOfRangeException(nameof(specification));
        }
    }

    private static List<IReadOnlyList<int>> Chunks(PdfDocument source, int size) =>
        Enumerable.Range(0, source.PageCount).Chunk(size).ToList<IReadOnlyList<int>>();

    private static List<IReadOnlyList<int>> GroupsAt(PdfDocument source, IEnumerable<int> startIndices)
    {
        var starts = startIndices.Where(i => i > 0 && i < source.PageCount).Append(0).Distinct().Order().ToList();
        return starts
            .Select((start, i) => (IReadOnlyList<int>)Enumerable
                .Range(start, (i + 1 < starts.Count ? starts[i + 1] : source.PageCount) - start).ToList())
            .ToList();
    }

    private static IReadOnlyList<PdfDocument> BuildFragments(PdfDocument source, IReadOnlyList<IReadOnlyList<int>> pageGroups)
    {
        var fragments = new List<PdfDocument>();
        try
        {
            foreach (var indices in pageGroups)
            {
                if (indices.Count == 0) continue;
                // Carry the source PDF version forward (PDF/A-4 needs %PDF-2.n).
                var target = PdfDocument.CreateNew(source.Version);
                // Owned by the list from here, so the catch below disposes it if the clone throws.
                fragments.Add(target);
                var (cloner, clonedRefsBySource) =
                    PdfDocumentMerger.ClonePagesInto(target, [(source, indices)]);
                LayerSettings.Copy(target, source, cloner, clonedRefsBySource[source]);
                // #1059: conserve the source's page-independent identity
                // (/Metadata, /OutputIntents, …) into each subset — otherwise a
                // valid PDF/A input splits into outputs conforming to nothing.
                PdfDocumentMerger.ConserveCatalogIdentity(
                    target, source, cloner, clonedRefsBySource[source]);
                AssembledFileClaims.Settle(target, [source]);
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            foreach (var fragment in fragments) fragment.Dispose();
            throw;
        }
        return fragments;
    }
}
