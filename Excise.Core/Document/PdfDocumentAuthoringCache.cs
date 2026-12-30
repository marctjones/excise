using System.Linq;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Fonts, drawn images and authored widget appearances this session built
/// into one document. Open, page access and lifetime stay on
/// <see cref="PdfDocument"/>; these caches are authoring state, not the
/// object graph.
/// </summary>
internal sealed class PdfDocumentAuthoringCache(PdfDocument document)
{
    private readonly PdfDocument _document = document;

    // #1445: embedded font objects already built into this document, keyed by
    // PdfFont.FontProgramIdentity (reference equality). A font is a document-wide
    // resource; building it per page wrote one FontFile2 per page.
    private readonly Dictionary<object, AuthoringResourceCacheEntry> _embeddedFontObjects =
        new(ReferenceEqualityComparer.Instance);

    // #1918: image XObjects PdfGraphics.DrawImage built in this document, keyed by
    // PdfImage.Identity: a logo drawn on N pages is stored once, not N times.
    private readonly Dictionary<string, AuthoringResourceCacheEntry> _drawnImages = new();

    // #1444: widgets AcroFormAuthoring wrote an /AP for in this session, with the
    // font that encodes their value, so PdfField.SetValue can redraw the
    // appearance instead of setting NeedAppearances. Keyed by the widget
    // dictionary instance (reference equality); empty for a document opened from
    // bytes, which therefore keeps the NeedAppearances fallback.
    private readonly Dictionary<PdfDictionary, AuthoredWidgetAppearance> _authoredWidgetAppearances =
        new(ReferenceEqualityComparer.Instance);

    internal bool TryGetEmbeddedFontObject(
        object fontProgramIdentity,
        [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out PdfReference reference)
    {
        if (_embeddedFontObjects.TryGetValue(fontProgramIdentity, out var entry) && entry.IsValid(_document))
        {
            reference = entry.Reference;
            return true;
        }
        _embeddedFontObjects.Remove(fontProgramIdentity);
        reference = null;
        return false;
    }

    internal void RememberEmbeddedFontObject(object fontProgramIdentity, PdfReference reference)
        => _embeddedFontObjects[fontProgramIdentity] = new(_document, reference);

    // The authoring font legitimately grows its ToUnicode map and finalizes its
    // subset. Refresh only an unedited cache entry around that trusted update;
    // an external edit must not acquire a new accepted snapshot (#1919).
    internal void UpdateEmbeddedFontObject(object fontProgramIdentity, Action update)
    {
        var valid = TryGetEmbeddedFontObject(fontProgramIdentity, out var reference);
        update();
        if (valid)
            RememberEmbeddedFontObject(fontProgramIdentity, reference!);
    }

    internal PdfReference GetOrAddDrawnImage(Excise.Core.Graphics.PdfImage image)
    {
        if (FindDrawnImage(image.Identity) is { } drawn)
            return drawn;
        var reference = image.AddTo(_document);
        _drawnImages[image.Identity] = new(_document, reference);
        return reference;
    }

    /// <summary>The image drawn before with this <see cref="Excise.Core.Graphics.PdfImage.Identity"/>; null when there is none, or it was edited since.</summary>
    internal PdfReference? FindDrawnImage(string identity)
        => _sharedImages?.GetValueOrDefault(identity)
            ?? (_drawnImages.TryGetValue(identity, out var entry) && entry.IsValid(_document) ? entry.Reference : null);

    /// <summary>The images drawn in the document this one is a part of, by <see cref="Excise.Core.Graphics.PdfImage.Identity"/>.</summary>
    private IReadOnlyDictionary<string, PdfReference>? _sharedImages;

    /// <summary>The images drawn before that are as they were, by <see cref="Excise.Core.Graphics.PdfImage.Identity"/>.</summary>
    internal Dictionary<string, PdfReference> DrawnImages() =>
        _drawnImages.Where(i => i.Value.IsValid(_document)).ToDictionary(i => i.Key, i => i.Value.Reference);

    /// <summary>Use another document's images: what is drawn here goes into it (<see cref="TakeDrawnImages"/>).</summary>
    internal void ShareDrawnImages(IReadOnlyDictionary<string, PdfReference> elsewhere) => _sharedImages = elsewhere;

    /// <summary>Remember the images <paramref name="other"/> added; the objects have been moved here.</summary>
    internal void TakeDrawnImages(PdfDocumentAuthoringCache other)
    {
        foreach (var (identity, entry) in other._drawnImages)
            _drawnImages[identity] = new(_document, entry.Reference);
    }

    internal void RememberAuthoredWidgetAppearance(PdfDictionary widget, AuthoredWidgetAppearance appearance)
        => _authoredWidgetAppearances[widget] = appearance;

    internal bool TryGetAuthoredWidgetAppearance(
        PdfDictionary widget,
        [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out AuthoredWidgetAppearance appearance)
        => _authoredWidgetAppearances.TryGetValue(widget, out appearance);

    // Document-wide authoring caches hold indirect references. A mutation can
    // replace or free their target; retaining that reference would make the
    // next equal DrawImage/AddFont point at unrelated or missing content (#1919).
    internal void Forget(int objectNumber)
    {
        foreach (var key in _embeddedFontObjects
                     .Where(pair => pair.Value.Reference.ObjectNum == objectNumber)
                     .Select(pair => pair.Key)
                     .ToArray())
            _embeddedFontObjects.Remove(key);

        foreach (var key in _drawnImages
                     .Where(pair => pair.Value.Reference.ObjectNum == objectNumber)
                     .Select(pair => pair.Key)
                     .ToArray())
            _drawnImages.Remove(key);
    }

    // #1919: removal/replacement hooks cannot see edits through the mutable PDF
    // graph or exposed byte arrays. Keep a snapshot of the authored resource and
    // its dependencies (SMask, FontFile2, ToUnicode, etc.), not just its root.
    // Hash encoded bytes without decoding or copying large image/font buffers.
    private sealed class AuthoringResourceCacheEntry
    {
        internal PdfReference Reference { get; }
        private readonly List<(PdfReference Reference, PdfObject Target)> _references = new();
        private readonly List<(PdfDictionary Dictionary, KeyValuePair<PdfName, PdfObject>[] Entries)> _dictionaries = new();
        private readonly List<(PdfArray Array, PdfObject[] Items)> _arrays = new();
        private readonly List<(PdfStream Stream, byte[] Encoded, byte[]? Decoded)> _streams = new();
        private readonly List<(PdfString String, byte[] Bytes)> _strings = new();
        private readonly Dictionary<byte[], byte[]> _bytes = new(ReferenceEqualityComparer.Instance);

        internal AuthoringResourceCacheEntry(PdfDocument document, PdfReference reference)
        {
            Reference = reference;
            var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<PdfObject>();
            pending.Push(reference);
            while (pending.TryPop(out var obj))
            {
                if (!seen.Add(obj))
                    continue;
                switch (obj)
                {
                    case PdfReference indirect:
                        var target = document.Resolve(indirect);
                        _references.Add((indirect, target));
                        pending.Push(target);
                        break;
                    case PdfDictionary dictionary:
                        _dictionaries.Add((dictionary, dictionary.ToArray()));
                        foreach (var value in dictionary.Values)
                            pending.Push(value);
                        if (dictionary is PdfStream stream)
                        {
                            var decoded = stream.IsDecoded ? stream.DecodedData : null;
                            _streams.Add((stream, stream.EncodedData, decoded));
                            RememberBytes(stream.EncodedData);
                            if (decoded != null)
                                RememberBytes(decoded);
                        }
                        break;
                    case PdfArray array:
                        _arrays.Add((array, array.ToArray()));
                        foreach (var value in array)
                            pending.Push(value);
                        break;
                    case PdfString str:
                        _strings.Add((str, str.Bytes));
                        RememberBytes(str.Bytes);
                        break;
                }
            }
        }

        private void RememberBytes(byte[] bytes)
        {
            if (!_bytes.ContainsKey(bytes))
                _bytes.Add(bytes, System.Security.Cryptography.SHA256.HashData(bytes));
        }

        internal bool IsValid(PdfDocument document)
        {
            foreach (var (reference, target) in _references)
                if (!ReferenceEquals(document.Resolve(reference), target))
                    return false;
            foreach (var (dictionary, entries) in _dictionaries)
            {
                if (dictionary.Count != entries.Length)
                    return false;
                foreach (var entry in entries)
                    if (!Equals(dictionary.GetOptional(entry.Key.Value), entry.Value))
                        return false;
            }
            foreach (var (array, items) in _arrays)
            {
                if (array.Count != items.Length)
                    return false;
                for (var i = 0; i < items.Length; i++)
                    if (!ReferenceEquals(array[i], items[i]))
                        return false;
            }
            foreach (var (stream, encoded, decoded) in _streams)
                if (!ReferenceEquals(stream.EncodedData, encoded)
                    || (decoded == null ? stream.IsDecoded : !ReferenceEquals(stream.DecodedData, decoded)))
                    return false;
            foreach (var (str, bytes) in _strings)
                if (!ReferenceEquals(str.Bytes, bytes))
                    return false;
            foreach (var (bytes, fingerprint) in _bytes)
                if (!System.Security.Cryptography.SHA256.HashData(bytes).AsSpan().SequenceEqual(fingerprint))
                    return false;
            return true;
        }
    }
}
