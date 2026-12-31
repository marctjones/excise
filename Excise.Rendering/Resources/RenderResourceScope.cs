using Excise.Content;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;
using SkiaSharp;

namespace Excise.Rendering.Resources;

/// <summary>
/// Owns reusable native resources for one top-level page render. Nested render
/// contexts borrow this scope; the public renderer remains its sole lifetime
/// owner, so tearing down a form, mask, or pattern context cannot invalidate a
/// sibling context.
/// </summary>
internal sealed class RenderResourceScope : IDisposable
{
    private readonly Dictionary<(int ObjectNumber, int Generation, ImageBitmapCacheKey Key), SKBitmap?>
        _imageBitmapsByReference = new();
    private readonly Dictionary<PdfStream, Dictionary<ImageBitmapCacheKey, SKBitmap?>>
        _imageBitmapsByStream = new(ReferenceEqualityComparer.Instance);
    private readonly List<SKBitmap> _ownedImageBitmaps = new();
    private readonly Dictionary<byte[], ContentStream> _parsedContentByBytes =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(SKTypeface Typeface, int SizeBits, string Text), SKPath?>
        _glyphOutlines = new(GlyphOutlineKeyComparer.Instance);
    private readonly Dictionary<(SKTypeface Typeface, int SizeBits, ushort Gid), SKPath?>
        _glyphOutlinesById = new(GlyphIdOutlineKeyComparer.Instance);
    private readonly Dictionary<(int ObjectNumber, int Generation, int TargetWidth, int TargetHeight), SoftMaskAlpha?>
        _softMasksByReference = new();
    private readonly Dictionary<PdfStream, Dictionary<(int TargetWidth, int TargetHeight), SoftMaskAlpha?>>
        _softMasksByStream = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(PdfDictionary Shading, PdfObject? ColorSpaceSource), GradientColors>
        _gradientColors = new(GradientColorsKeyComparer.Instance);

    /// <summary>Limits forms that draw each other many times, across every nested context of the page.</summary>
    internal Excise.Content.FormRunBudget FormRuns { get; } = new();

    internal bool ToldOfFormRuns { get; set; }

    /// <summary>How many soft masks are being drawn, each for the content of the one around it.</summary>
    internal int SoftMaskDepth { get; set; }

    /// <summary>
    /// The forms and tiling patterns being drawn now, innermost included. One set
    /// for the whole render: a group, soft mask or pattern cell drawn in its own context must see
    /// what its parents are drawing, or content that invokes itself recurses until the process dies.
    /// </summary>
    internal HashSet<PdfStream> ActiveContent { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Font-derived state for the content-stream walker that positions page text (#2386):
    /// one decoder per font per render, however many walkers this render starts.
    /// </summary>
    internal Excise.Content.ContentStreamWalker.FontCache WalkerFonts { get; } = new();

    // Image and mask streams whose samples THIS render caused to decode, when
    // RenderOptions.ReleaseDecodedImageSamples asked for them to be let go
    // (#1468). Null when it did not, so an unflagged render records nothing.
    // An early release removes the stream, so the set never outlives its use
    // of a stream (#1678).
    private readonly HashSet<PdfStream>? _decodedImageSampleStreams;

    // Every image and mask stream whose samples this render read, decoded or
    // not, when RenderOptions.ImageSampleStreamSink asked for them (#1492).
    // Handed to the sink once, at Dispose. Null when nothing asked.
    private readonly HashSet<PdfStream>? _readImageSampleStreams;

    // Every image and mask stream this render has noted and not yet let go,
    // with the stream's read epoch as this render left it (#2344). Counted in
    // SampleReaders so that a releasing render can tell whether another render
    // (the viewer's band render, a thumbnail) has read the stream meanwhile.
    private readonly Dictionary<PdfStream, long> _notedSampleStreams =
        new(ReferenceEqualityComparer.Instance);

    // Process-wide, per stream: how many renders are reading it now and how
    // many first reads it has had. Keyed weakly, so it never roots a stream.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfStream, SampleReaders>
        s_sampleReaders = new();

    private sealed class SampleReaders
    {
        public int Active;
        public long Epoch;
    }
    private readonly ICollection<PdfStream>? _imageSampleStreamSink;
    private bool _disposed;

    // #2349: the renders of a page that keep its samples (they hand them to an
    // image-sample sink, as the viewer's band renders do), in flight now, keyed
    // weakly by the page dictionary. A releasing render of the same page (its
    // thumbnail) hands such a render the samples it decoded instead of letting
    // them go: the thumbnail is faster per image, runs ahead of the band render,
    // and otherwise released every image just before the band render read it,
    // so the page's images were inflated twice at every open.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, List<RenderResourceScope>>
        s_pageKeepers = new();
    private readonly List<RenderResourceScope>? _pageKeepers;
    private readonly object _sinkLock = new();
    private bool _sinkClosed;
    // Streams handed over by a releasing render of this page (#2349). Pinned
    // only if this render also reads them; one its band never reached (#2343)
    // is released at its end instead, as the releasing render would have.
    private HashSet<PdfStream>? _adoptedSampleStreams;

    // #2355: codec runs for the page's JPX images, started together at the
    // render's start; a draw waits for its own image's run. The slots bound the
    // codec runs all renders hold at once (each holds a whole decoded image).
    private static readonly SemaphoreSlim s_jpxPrefetchSlots =
        new(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));
    private Dictionary<PdfStream, Task>? _jpxPrefetches;

    /// <summary>Starts the codec for <paramref name="stream"/> in the background (#2355).</summary>
    public void StartJpxPrefetch(PdfStream stream, JpxImageDecodeRequest request)
    {
        lock (_sinkLock)
        {
            _jpxPrefetches ??= new Dictionary<PdfStream, Task>(ReferenceEqualityComparer.Instance);
            if (_jpxPrefetches.ContainsKey(stream))
                return;
            _jpxPrefetches[stream] = Task.Run(async () =>
            {
                await s_jpxPrefetchSlots.WaitAsync().ConfigureAwait(false);
                try
                {
                    JpxImageDecoder.Prefetch(request);
                }
                finally
                {
                    s_jpxPrefetchSlots.Release();
                }
            });
        }
    }

    /// <summary>Waits for <paramref name="stream"/>'s background codec run, if one was started (#2355).</summary>
    public void WaitForJpxPrefetch(PdfStream stream, CancellationToken cancellationToken)
    {
        Task? prefetch;
        lock (_sinkLock)
        {
            if (_jpxPrefetches == null || !_jpxPrefetches.TryGetValue(stream, out prefetch))
                return;
        }

        try
        {
            prefetch.Wait(cancellationToken);
        }
        catch (AggregateException)
        {
            // The draw decodes the image itself.
        }
    }

    public RenderResourceScope(
        bool releaseDecodedImageSamples = false,
        ICollection<PdfStream>? imageSampleStreamSink = null,
        object? pageKey = null)
    {
        if (releaseDecodedImageSamples)
            _decodedImageSampleStreams = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        if (imageSampleStreamSink != null)
        {
            _imageSampleStreamSink = imageSampleStreamSink;
            _readImageSampleStreams = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        }

        if (pageKey != null)
        {
            _pageKeepers = s_pageKeepers.GetValue(pageKey, static _ => new List<RenderResourceScope>());
            if (_readImageSampleStreams != null && !releaseDecodedImageSamples)
            {
                lock (_pageKeepers)
                    _pageKeepers.Add(this);
            }
        }
    }

    /// <summary>
    /// True while another render of this page keeps its samples (#2349); the
    /// page's decoded content streams are then left for it too.
    /// </summary>
    public bool AnotherRenderKeepsPage()
    {
        if (_pageKeepers == null)
            return false;
        lock (_pageKeepers)
            return _pageKeepers.Exists(keeper => !ReferenceEquals(keeper, this));
    }

    /// <summary>
    /// Gives <paramref name="stream"/> to a render of the same page that keeps
    /// its samples and has not handed its sink yet (#2349), so it is pinned with
    /// the page instead of released. False when there is none.
    /// </summary>
    private bool HandToPageKeeper(PdfStream stream)
    {
        if (_pageKeepers == null)
            return false;
        lock (_pageKeepers)
        {
            foreach (var keeper in _pageKeepers)
            {
                if (!ReferenceEquals(keeper, this) && keeper.TryAdoptSampleStream(stream))
                    return true;
            }
        }

        return false;
    }

    private bool TryAdoptSampleStream(PdfStream stream)
    {
        lock (_sinkLock)
        {
            if (_sinkClosed || _readImageSampleStreams == null)
                return false;
            (_adoptedSampleStreams ??= new HashSet<PdfStream>(ReferenceEqualityComparer.Instance)).Add(stream);
            return true;
        }
    }

    /// <summary>
    /// Call before reading an image or mask stream's samples (#1468). When the
    /// render releases decoded samples, a stream that is not decoded yet is
    /// recorded as this render's to release; one that is already decoded was
    /// decoded by someone else (a viewer band render, an earlier caller) and is
    /// left alone, so this render never makes another renderer decode again.
    /// </summary>
    /// <remarks>
    /// The check is a snapshot: a concurrent renderer can decode the stream
    /// between it and this render's read, and this render will then release
    /// bytes the other one decoded. That costs the other renderer one
    /// re-decode, never a wrong byte — a reader holding the array keeps it,
    /// and a later reader decodes again under the stream's lock.
    /// <para>Independently of that, when the render has an image-sample sink
    /// (#1492) the stream is recorded there WHETHER OR NOT it is decoded: the
    /// sink answers "which samples does this page use", and a stream another
    /// page already decoded is still one this page needs pinned.</para>
    /// <para>#2344: the snapshot alone let a thumbnail render that noted a
    /// stream first release the samples the viewer's band render decoded
    /// meanwhile, and evict the object the viewer still held, so the viewer's
    /// next render inflated the page's images again (465 MB on the Altona
    /// stress page at the first zoom). So a stream is also this render's only
    /// when no other render was reading it at the note, and it is released or
    /// evicted only while no other render has read it since
    /// (<see cref="IsSoleReader"/>).</para>
    /// </remarks>
    public void NoteImageSampleRead(PdfStream stream)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_readImageSampleStreams != null)
        {
            lock (_sinkLock)
                _readImageSampleStreams.Add(stream);
        }
        if (_notedSampleStreams.ContainsKey(stream))
            return;

        var readers = s_sampleReaders.GetValue(stream, static _ => new SampleReaders());
        bool sole;
        lock (readers)
        {
            readers.Active++;
            readers.Epoch++;
            _notedSampleStreams[stream] = readers.Epoch;
            sole = readers.Active == 1;
        }
        if (_decodedImageSampleStreams != null && sole && !stream.IsDecoded)
            _decodedImageSampleStreams.Add(stream);
    }

    /// <summary>
    /// True while this render is the only one reading <paramref name="stream"/>
    /// and no other render has started reading it since this one did (#2344).
    /// </summary>
    private bool IsSoleReader(PdfStream stream)
    {
        if (!_notedSampleStreams.TryGetValue(stream, out var epoch)
            || !s_sampleReaders.TryGetValue(stream, out var readers))
            return false;
        lock (readers)
            return readers.Active == 1 && readers.Epoch == epoch;
    }

    private static bool IsReadByAnyRender(PdfStream stream)
    {
        if (!s_sampleReaders.TryGetValue(stream, out var readers))
            return false;
        lock (readers)
            return readers.Active > 0;
    }

    private void StopReading(PdfStream stream)
    {
        if (!_notedSampleStreams.Remove(stream)
            || !s_sampleReaders.TryGetValue(stream, out var readers))
            return;
        lock (readers)
            readers.Active--;
    }

    /// <summary>
    /// Releases a recorded stream's decoded samples now rather than at the end
    /// of the render (#1468), for a caller that has just cached what it built
    /// from them. This is what lowers the PEAK of a one-page render: releasing
    /// at dispose only helps a caller that keeps the document open, while
    /// releasing here holds one image's samples at a time instead of every
    /// image on the page. A no-op for a stream this render did not record.
    /// </summary>
    /// <remarks>
    /// The stream also leaves the record here, whether or not there was
    /// anything to release (#1678). Keeping it would root the PdfStream, and
    /// with it the ENCODED bytes, until the render ends: the streamed
    /// subsampled decode (#1677 F2) never writes decoded samples, and the
    /// object store has already forgotten the object (#1207 F3), so this set
    /// was the only thing still holding ~120 MB of encoded image data on a
    /// 75-image page. A later re-read in the same render is re-recorded by
    /// <see cref="NoteImageSampleRead"/>, since a released stream is not
    /// decoded.
    /// </remarks>
    /// <returns>
    /// True when the stream was this render's to let go: recorded as decoded by
    /// it, and read by no other render since (#2344). Only then may the caller
    /// also make the document forget the object.
    /// </returns>
    public bool ReleaseImageSamplesEarly(PdfStream stream)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_decodedImageSampleStreams == null)
            return false;

        var ours = _decodedImageSampleStreams.Remove(stream) && IsSoleReader(stream)
            && !HandToPageKeeper(stream);
        if (ours)
            stream.TryReleaseDecoded();
        StopReading(stream);
        return ours;
    }

    /// <summary>
    /// Memoised <c>ShadingRamps</c> colours (#1404), keyed by the
    /// shading dictionary's REFERENCE identity plus the resource object its
    /// <c>/ColorSpace</c> name resolved through (null when the colour space
    /// does not depend on the resource stack). Reference identity, not
    /// structural equality: two distinct shading objects with identical
    /// content are resolved separately, which is always correct.
    /// </summary>
    public bool TryGetGradientColors(
        PdfDictionary shading,
        PdfObject? colorSpaceSource,
        out GradientColors? colors)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_gradientColors.TryGetValue((shading, colorSpaceSource), out var cached))
        {
            colors = cached;
            return true;
        }

        colors = null;
        return false;
    }

    public void CacheGradientColors(
        PdfDictionary shading,
        PdfObject? colorSpaceSource,
        GradientColors colors)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _gradientColors[(shading, colorSpaceSource)] = colors;
    }

    public bool TryGetDecodedImage(
        PdfStream imageStream,
        ImageBitmapCacheKey key,
        out SKBitmap? bitmap)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (TryGetReferenceKey(imageStream, out var referenceKey))
        {
            return _imageBitmapsByReference.TryGetValue(
                (referenceKey.ObjectNumber, referenceKey.Generation, key),
                out bitmap);
        }

        if (_imageBitmapsByStream.TryGetValue(imageStream, out var streamCache))
            return streamCache.TryGetValue(key, out bitmap);

        bitmap = null;
        return false;
    }

    public void CacheDecodedImage(
        PdfStream imageStream,
        ImageBitmapCacheKey key,
        SKBitmap? bitmap)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (bitmap != null)
            _ownedImageBitmaps.Add(bitmap);

        if (TryGetReferenceKey(imageStream, out var referenceKey))
        {
            _imageBitmapsByReference[(referenceKey.ObjectNumber, referenceKey.Generation, key)] = bitmap;
            return;
        }

        if (!_imageBitmapsByStream.TryGetValue(imageStream, out var streamCache))
        {
            streamCache = new Dictionary<ImageBitmapCacheKey, SKBitmap?>();
            _imageBitmapsByStream[imageStream] = streamCache;
        }

        streamCache[key] = bitmap;
    }

    public bool TryGetParsedContent(byte[] contentBytes, out ContentStream? content)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _parsedContentByBytes.TryGetValue(contentBytes, out content);
    }

    public void CacheParsedContent(byte[] contentBytes, ContentStream content)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _parsedContentByBytes[contentBytes] = content;
    }

    public bool TryGetGlyphOutline(
        SKTypeface typeface,
        int sizeBits,
        string text,
        out SKPath? path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _glyphOutlines.TryGetValue((typeface, sizeBits, text), out path);
    }

    public void CacheGlyphOutline(
        SKTypeface typeface,
        int sizeBits,
        string text,
        SKPath? path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _glyphOutlines[(typeface, sizeBits, text)] = path;
    }

    public bool TryGetGlyphOutlineById(
        SKTypeface typeface,
        int sizeBits,
        ushort glyphId,
        out SKPath? path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _glyphOutlinesById.TryGetValue((typeface, sizeBits, glyphId), out path);
    }

    public void CacheGlyphOutlineById(
        SKTypeface typeface,
        int sizeBits,
        ushort glyphId,
        SKPath? path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _glyphOutlinesById[(typeface, sizeBits, glyphId)] = path;
    }

    public bool TryGetSoftMask(
        PdfObject maskObject,
        PdfStream maskStream,
        int targetWidth,
        int targetHeight,
        out SoftMaskAlpha? mask)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (TryGetSoftMaskReferenceKey(maskObject, maskStream, out var referenceKey))
        {
            return _softMasksByReference.TryGetValue(
                (referenceKey.ObjectNumber, referenceKey.Generation, targetWidth, targetHeight),
                out mask);
        }

        if (_softMasksByStream.TryGetValue(maskStream, out var streamCache))
            return streamCache.TryGetValue((targetWidth, targetHeight), out mask);

        mask = null;
        return false;
    }

    public void CacheSoftMask(
        PdfObject maskObject,
        PdfStream maskStream,
        int targetWidth,
        int targetHeight,
        SoftMaskAlpha? mask)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (TryGetSoftMaskReferenceKey(maskObject, maskStream, out var referenceKey))
        {
            _softMasksByReference[
                (referenceKey.ObjectNumber, referenceKey.Generation, targetWidth, targetHeight)] = mask;
            return;
        }

        if (!_softMasksByStream.TryGetValue(maskStream, out var streamCache))
        {
            streamCache = new Dictionary<(int TargetWidth, int TargetHeight), SoftMaskAlpha?>();
            _softMasksByStream[maskStream] = streamCache;
        }

        streamCache[(targetWidth, targetHeight)] = mask;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        // Before the release below: the sink reports what the render READ,
        // which is independent of whether this render then let it go.
        if (_pageKeepers != null)
        {
            lock (_pageKeepers)
                _pageKeepers.Remove(this);
        }

        if (_readImageSampleStreams != null)
        {
            lock (_sinkLock)
            {
                _sinkClosed = true;
                foreach (var stream in _readImageSampleStreams)
                    _imageSampleStreamSink!.Add(stream);
                if (_adoptedSampleStreams != null)
                {
                    foreach (var stream in _adoptedSampleStreams)
                    {
                        if (!_readImageSampleStreams.Contains(stream) && !IsReadByAnyRender(stream))
                            stream.TryReleaseDecoded();
                    }

                    _adoptedSampleStreams.Clear();
                }

                _readImageSampleStreams.Clear();
            }
        }

        // Catches every recorded stream the early release did not reach (an
        // uncached stencil or explicit-mask read, or a later re-read of one
        // already released). A stream whose bytes were rewritten meanwhile
        // refuses the release by itself (PdfStream.TryReleaseDecoded).
        if (_decodedImageSampleStreams != null)
        {
            foreach (var stream in _decodedImageSampleStreams)
            {
                if (IsSoleReader(stream) && !HandToPageKeeper(stream))
                    stream.TryReleaseDecoded();
            }
            _decodedImageSampleStreams.Clear();
        }

        foreach (var stream in _notedSampleStreams.Keys.ToList())
            StopReading(stream);

        foreach (var path in _glyphOutlines.Values)
            path?.Dispose();
        foreach (var path in _glyphOutlinesById.Values)
            path?.Dispose();
        foreach (var bitmap in _ownedImageBitmaps)
            bitmap.Dispose();

        _glyphOutlines.Clear();
        _glyphOutlinesById.Clear();
        _ownedImageBitmaps.Clear();
        _imageBitmapsByReference.Clear();
        _imageBitmapsByStream.Clear();
        _parsedContentByBytes.Clear();
        _softMasksByReference.Clear();
        _softMasksByStream.Clear();
        _gradientColors.Clear();
    }

    private sealed class GradientColorsKeyComparer
        : IEqualityComparer<(PdfDictionary Shading, PdfObject? ColorSpaceSource)>
    {
        public static readonly GradientColorsKeyComparer Instance = new();

        public bool Equals(
            (PdfDictionary Shading, PdfObject? ColorSpaceSource) x,
            (PdfDictionary Shading, PdfObject? ColorSpaceSource) y)
            => ReferenceEquals(x.Shading, y.Shading)
               && ReferenceEquals(x.ColorSpaceSource, y.ColorSpaceSource);

        public int GetHashCode((PdfDictionary Shading, PdfObject? ColorSpaceSource) key)
            => HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Shading),
                key.ColorSpaceSource is null
                    ? 0
                    : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.ColorSpaceSource));
    }

    private sealed class GlyphOutlineKeyComparer
        : IEqualityComparer<(SKTypeface Typeface, int SizeBits, string Text)>
    {
        public static readonly GlyphOutlineKeyComparer Instance = new();

        public bool Equals(
            (SKTypeface Typeface, int SizeBits, string Text) x,
            (SKTypeface Typeface, int SizeBits, string Text) y)
            => ReferenceEquals(x.Typeface, y.Typeface)
               && x.SizeBits == y.SizeBits
               && string.Equals(x.Text, y.Text, StringComparison.Ordinal);

        public int GetHashCode((SKTypeface Typeface, int SizeBits, string Text) key)
            => HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Typeface),
                key.SizeBits,
                StringComparer.Ordinal.GetHashCode(key.Text));
    }

    private sealed class GlyphIdOutlineKeyComparer
        : IEqualityComparer<(SKTypeface Typeface, int SizeBits, ushort Gid)>
    {
        public static readonly GlyphIdOutlineKeyComparer Instance = new();

        public bool Equals(
            (SKTypeface Typeface, int SizeBits, ushort Gid) x,
            (SKTypeface Typeface, int SizeBits, ushort Gid) y)
            => ReferenceEquals(x.Typeface, y.Typeface)
               && x.SizeBits == y.SizeBits
               && x.Gid == y.Gid;

        public int GetHashCode((SKTypeface Typeface, int SizeBits, ushort Gid) key)
            => HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Typeface),
                key.SizeBits,
                key.Gid);
    }

    private static bool TryGetReferenceKey(
        PdfStream imageStream,
        out (int ObjectNumber, int Generation) key)
    {
        if (imageStream.ObjectNumber.HasValue)
        {
            key = (imageStream.ObjectNumber.Value, imageStream.GenerationNumber ?? 0);
            return true;
        }

        key = default;
        return false;
    }

    private static bool TryGetSoftMaskReferenceKey(
        PdfObject maskObject,
        PdfStream maskStream,
        out (int ObjectNumber, int Generation) key)
    {
        if (maskObject is PdfReference reference)
        {
            key = (reference.ObjectNum, reference.Generation);
            return true;
        }

        return TryGetReferenceKey(maskStream, out key);
    }
}

internal sealed record SoftMaskAlpha(byte[] Data, int Width, int Height);

/// <summary>
/// A resolved axial/radial gradient (#1404). The arrays are shared between
/// every `sh` that hits the memo; callers only hand them to
/// <c>SKShader.Create*</c>, which copies, and must never mutate them.
/// </summary>
internal sealed record GradientColors(
    SKColor Start,
    SKColor End,
    SKColor[]? Stops,
    float[]? Positions);

internal readonly record struct ImageBitmapCacheKey(
    int Width,
    int Height,
    int BitsPerComponent,
    string ColorSpace,
    int TargetWidth,
    int TargetHeight,
    bool ImageMask,
    byte FillRed,
    byte FillGreen,
    byte FillBlue,
    byte FillAlpha,
    int? DctColorTransform,
    // #2352: the target pixels a band render decoded; null for all of them.
    SKRectI? Window = null);
