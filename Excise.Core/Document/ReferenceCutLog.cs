using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// What <see cref="RemovedPageReferenceScrubber"/> replaced while it cut references for one write.
/// </summary>
/// <remarks>
/// The cut is for the file, not for the open document: undoing the removal puts the page or the
/// annotation back, and its bookmarks, tags and form fields must still point at it then (#2617).
/// So the cuts are put back as soon as the file is written; the next write cuts again.
/// </remarks>
internal sealed class ReferenceCutLog
{
    private readonly List<(PdfDictionary Dictionary, string Key, PdfObject? Value)> _entries = [];
    private readonly Dictionary<PdfArray, PdfObject[]> _arrays = new(ReferenceEqualityComparer.Instance);

    /// <summary>Call before an entry of <paramref name="dictionary"/> is set or removed.</summary>
    internal void BeforeSetting(PdfDictionary dictionary, string key) =>
        _entries.Add((dictionary, key, dictionary.GetOptional(key)));

    /// <summary>Call before an item of <paramref name="array"/> is set or removed.</summary>
    internal void BeforeChanging(PdfArray array)
    {
        if (!_arrays.ContainsKey(array))
            _arrays.Add(array, [.. array]);
    }

    /// <summary>Put everything back as it was, once.</summary>
    internal void Restore()
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var (dictionary, key, value) = _entries[i];
            if (value == null)
                dictionary.Remove(key);
            else
                dictionary[key] = value;
        }
        foreach (var (array, items) in _arrays)
        {
            array.Clear();
            foreach (var item in items)
                array.Add(item);
        }
        _entries.Clear();
        _arrays.Clear();
    }
}
