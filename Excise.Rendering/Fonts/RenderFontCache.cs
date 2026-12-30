using System.Runtime.CompilerServices;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Rendering.Fonts;

/// <summary>
/// Resolved fonts kept across the page renders of a document (#2519). A
/// document's pages share one set of fonts, and resolving one (encoding maps,
/// widths, the CFF/Type 1 wrap, <c>SKTypeface.FromData</c>, the glyph maps) cost
/// every page render, and every <c>Tf</c> within it, the same work again.
/// </summary>
/// <remarks>
/// <para><b>Lifetime.</b> Keyed weakly by the font dictionary, so an entry lives
/// as long as its document holds the font: closing the document lets the entry,
/// and with it the typeface, be collected. A typeface in an entry is shared by
/// every render that uses the font, on any thread, and is never disposed by a
/// render; Skia typefaces are immutable and their native face access is locked.</para>
///
/// <para><b>Never stale.</b> An entry holds only while every object it was built
/// from is unchanged: the font dictionary and everything it reaches (descriptor,
/// font program, <c>/ToUnicode</c>, <c>/Widths</c>, <c>/Encoding</c>, the
/// descendant CIDFont and its maps), compared by <see cref="PdfDictionary.MutationCount"/>,
/// <see cref="PdfArray.MutationCount"/> and by what each indirect reference
/// resolves to. A redaction that rewrites a font program, its widths or its
/// <c>/ToUnicode</c> (<c>FontGlyphScrubber</c>) makes the next render resolve the
/// font again.</para>
///
/// <para>Type 3 fonts are not kept: their glyphs are content streams with their
/// own resources, drawn per render.</para>
/// </remarks>
internal static class RenderFontCache
{
    private static readonly ConditionalWeakTable<PdfDictionary, Entry> Entries = new();

    /// <summary>A kept font and the font-local notes its resolution reported.</summary>
    internal sealed class Entry
    {
        internal Entry(PdfDocument document, ResolvedRenderFont font, IReadOnlyList<string> reported, FontDependencies dependencies)
        {
            Document = document;
            Font = font;
            Reported = reported;
            Dependencies = dependencies;
        }

        internal PdfDocument Document { get; }

        internal ResolvedRenderFont Font { get; }

        /// <summary>The notes a render reports for this font, as the first resolution did (#1937).</summary>
        internal IReadOnlyList<string> Reported { get; }

        internal FontDependencies Dependencies { get; }
    }

    /// <summary>The kept entry for <paramref name="fontDict"/> when it still holds, else null.</summary>
    internal static Entry? TryGet(PdfDocument document, PdfDictionary fontDict)
    {
        if (!Entries.TryGetValue(fontDict, out var entry))
            return null;
        return ReferenceEquals(entry.Document, document) && entry.Dependencies.StillHold(document)
            ? entry
            : null;
    }

    /// <summary>
    /// Keeps <paramref name="font"/> for <paramref name="fontDict"/>. Returns the
    /// entry renders now share: the one given, or one another render kept first
    /// for the same objects. Null when the font is not kept (Type 3, or a font
    /// whose object graph is too large to check cheaply).
    /// </summary>
    internal static Entry? Keep(PdfDocument document, PdfDictionary fontDict, ResolvedRenderFont font, IReadOnlyList<string> reported)
    {
        if (string.Equals(fontDict.ResolveName(document, "Subtype"), "Type3", StringComparison.Ordinal))
            return null;
        var dependencies = FontDependencies.Capture(document, fontDict);
        if (dependencies == null)
            return null;

        var entry = new Entry(document, font, reported, dependencies);
        lock (Entries)
        {
            if (Entries.TryGetValue(fontDict, out var existing)
                && ReferenceEquals(existing.Document, document)
                && existing.Dependencies.StillHold(document))
                return existing;
            Entries.AddOrUpdate(fontDict, entry);
        }

        return entry;
    }
}

/// <summary>
/// The objects a resolved font was built from, and the state each was in (#2519).
/// </summary>
internal sealed class FontDependencies
{
    /// <summary>Above this many objects a font is not kept: checking it would cost more than it saves.</summary>
    internal const int MaximumObjects = 4096;

    // Keys that lead away from the font's own description. /Resources and
    // /CharProcs belong to Type 3 glyphs (never kept); /Parent never appears in
    // a font but would reach the page tree if it did.
    private static readonly HashSet<string> SkippedKeys = new(StringComparer.Ordinal) { "Resources", "CharProcs", "Parent" };

    private readonly List<(PdfDictionary Dictionary, int MutationCount)> _dictionaries = [];
    private readonly List<(PdfArray Array, int MutationCount)> _arrays = [];
    private readonly List<(PdfReference Reference, PdfObject Target)> _references = [];

    private FontDependencies()
    {
    }

    /// <summary>Records what <paramref name="fontDict"/> reaches, or null past <see cref="MaximumObjects"/>.</summary>
    internal static FontDependencies? Capture(PdfDocument document, PdfDictionary fontDict)
    {
        var dependencies = new FontDependencies();
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        pending.Push(fontDict);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is PdfReference reference)
            {
                var target = document.Resolve(reference);
                dependencies._references.Add((reference, target));
                pending.Push(target);
                continue;
            }

            if (current is not (PdfDictionary or PdfArray) || !seen.Add(current))
                continue;
            if (seen.Count > MaximumObjects)
                return null;

            if (current is PdfDictionary dictionary)
            {
                dependencies._dictionaries.Add((dictionary, dictionary.MutationCount));
                foreach (var (key, value) in dictionary)
                {
                    if (!SkippedKeys.Contains(key.Value))
                        pending.Push(value);
                }
            }
            else
            {
                var array = (PdfArray)current;
                dependencies._arrays.Add((array, array.MutationCount));
                foreach (var item in array)
                    pending.Push(item);
            }
        }

        return dependencies;
    }

    /// <summary>True while every recorded object is unwritten and every reference resolves as it did.</summary>
    internal bool StillHold(PdfDocument document)
    {
        foreach (var (dictionary, count) in _dictionaries)
        {
            if (dictionary.MutationCount != count)
                return false;
        }

        foreach (var (array, count) in _arrays)
        {
            if (array.MutationCount != count)
                return false;
        }

        foreach (var (reference, target) in _references)
        {
            if (!ReferenceEquals(document.Resolve(reference), target))
                return false;
        }

        return true;
    }
}
