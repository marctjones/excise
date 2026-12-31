using Excise.Rendering.Resources;
using SkiaSharp;

namespace Excise.Rendering.Images;

/// <summary>What identifies a soft-mask bitmap request beyond the walker state it ran in.</summary>
internal readonly record struct SoftMaskBitmapKey(
    Excise.Objects.Primitives.PdfObject? SoftMask,
    Excise.Objects.Primitives.PdfStream MaskStream,
    Excise.Objects.Primitives.PdfDictionary? MaskDictionary,
    int Width,
    int Height,
    SKRect Bounds,
    SKMatrix TotalMatrix,
    (SKMatrix DeviceMatrix, SKMatrix? UserTransform)? SoftMaskSpace);

// #2357: a non-isolated group under a blending /BM is drawn twice
// (TryRenderNonIsolatedGroupUnderBlend): once for colour and once for its alpha. The second
// pass runs the same content from the same walker entry, so every soft mask it asks for is the
// one the first pass produced. Producing each again (the mask group's rendering, an image's
// mask composition) was about a quarter of the soft-mask time on the Altona stress page.
internal sealed class SoftMaskReuse
{
    private sealed record SoftMaskRecording(List<(SoftMaskBitmapKey Key, SKBitmap? Bitmap)> Entries);

    // The first passes recording now, innermost last: a nested group's first pass is part of
    // every enclosing first pass, and the enclosing second passes draw it once, as its own.
    private readonly List<SoftMaskRecording> _softMaskRecordings = [];

    // The mask bitmaps the current second pass replays, in the order its first pass asked.
    private Queue<(SoftMaskBitmapKey Key, SKBitmap? Bitmap)>? _softMaskReplay;

    // Image/mask compositions made while any group's two passes run, by their inputs, which
    // are this render's cached bitmap and mask objects and never change during it.
    private Dictionary<(SKBitmap Image, SoftMaskAlpha Mask, (byte R, byte G, byte B)? Matte), SKBitmap?>? _maskedImages;

    // Everything recorded, released when the outermost group's passes end.
    private List<SKBitmap>? _softMaskReuseOwned;
    private int _softMaskReuseDepth;

    /// <summary>
    /// Run a two-pass group: <paramref name="firstPass"/> records the soft masks it produces,
    /// <paramref name="secondPass"/> receives the same bitmaps in the same order.
    /// </summary>
    internal void RunPassesReusingSoftMasks(Action firstPass, Action secondPass)
    {
        var recording = new SoftMaskRecording([]);
        var enclosingReplay = _softMaskReplay;
        if (_softMaskReuseDepth++ == 0)
        {
            _softMaskReuseOwned = [];
            _maskedImages = new(MaskedImageKeyComparer.Instance);
        }

        try
        {
            _softMaskRecordings.Add(recording);
            try
            {
                firstPass();
            }
            finally
            {
                _softMaskRecordings.Remove(recording);
            }

            _softMaskReplay = new Queue<(SoftMaskBitmapKey, SKBitmap?)>(recording.Entries);
            secondPass();
        }
        finally
        {
            _softMaskReplay = enclosingReplay;
            if (--_softMaskReuseDepth == 0)
            {
                foreach (var bitmap in _softMaskReuseOwned!)
                    bitmap.Dispose();
                _softMaskReuseOwned = null;
                _maskedImages = null;
            }
        }
    }

    /// <summary>
    /// The mask bitmap for this request: the first pass's when a second pass replays it,
    /// otherwise <paramref name="decode"/>'s. <paramref name="owned"/> is true when the caller
    /// must dispose it; a recorded bitmap belongs to the passes.
    /// </summary>
    internal SKBitmap? AcquireSoftMaskBitmap(in SoftMaskBitmapKey key, Func<SKBitmap?> decode, out bool owned)
    {
        if (_softMaskReplay is { Count: > 0 } replay)
        {
            var (recordedKey, recorded) = replay.Peek();
            if (recordedKey == key)
            {
                replay.Dequeue();
                owned = false;
                return recorded;
            }

            // The passes diverged: from here on this pass produces its own.
            replay.Clear();
        }

        var bitmap = decode();
        if (_softMaskRecordings.Count == 0)
        {
            owned = true;
            return bitmap;
        }

        foreach (var recording in _softMaskRecordings)
            recording.Entries.Add((key, bitmap));
        if (bitmap != null)
            _softMaskReuseOwned!.Add(bitmap);
        owned = false;
        return bitmap;
    }

    /// <summary>
    /// <see cref="SoftMaskedImage.CreateSoftMaskedImageBitmap"/>, reused across a group's two passes.
    /// <paramref name="owned"/> as for <see cref="AcquireSoftMaskBitmap"/>.
    /// </summary>
    internal SKBitmap? AcquireSoftMaskedImageBitmap(
        SKBitmap image, SoftMaskAlpha mask, (byte R, byte G, byte B)? matte, out bool owned)
    {
        if (_maskedImages == null)
        {
            owned = true;
            return SoftMaskedImage.CreateSoftMaskedImageBitmap(image, mask, matte);
        }

        owned = false;
        if (_maskedImages.TryGetValue((image, mask, matte), out var reused))
            return reused;

        var created = SoftMaskedImage.CreateSoftMaskedImageBitmap(image, mask, matte);
        _maskedImages[(image, mask, matte)] = created;
        if (created != null)
            _softMaskReuseOwned!.Add(created);
        return created;
    }

    private sealed class MaskedImageKeyComparer
        : IEqualityComparer<(SKBitmap Image, SoftMaskAlpha Mask, (byte R, byte G, byte B)? Matte)>
    {
        public static readonly MaskedImageKeyComparer Instance = new();

        public bool Equals(
            (SKBitmap Image, SoftMaskAlpha Mask, (byte R, byte G, byte B)? Matte) x,
            (SKBitmap Image, SoftMaskAlpha Mask, (byte R, byte G, byte B)? Matte) y)
            => ReferenceEquals(x.Image, y.Image) && ReferenceEquals(x.Mask, y.Mask) && x.Matte == y.Matte;

        public int GetHashCode((SKBitmap Image, SoftMaskAlpha Mask, (byte R, byte G, byte B)? Matte) key)
            => HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Image),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Mask),
                key.Matte);
    }
}
