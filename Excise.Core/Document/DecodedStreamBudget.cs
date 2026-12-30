using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Holds the decoded bytes one document keeps to a total (#2743). Each stream has its own limit
/// (<see cref="Excise.Objects.Filters.StreamDecodeLimits"/>), but a small file can hold any number of them. Over the total,
/// the streams decoded longest ago drop their decoded bytes, and decode again when they are next read.
/// </summary>
/// <remarks>
/// Images are not counted: whoever draws one releases it. Lock order: a caller may hold the parse lock or a
/// stream's lock, so nothing here waits for either.
/// </remarks>
internal sealed class DecodedStreamBudget(long maxBytes)
{
    private readonly object _gate = new();
    private readonly Queue<(WeakReference<PdfStream> Stream, long Bytes)> _decoded = new();
    private readonly HashSet<PdfStream> _kept = new(ReferenceEqualityComparer.Instance);
    private long _bytes;

    /// <summary>Never drop the bytes of <paramref name="stream"/>: its reader cannot decode it again.</summary>
    public void Keep(PdfStream stream)
    {
        lock (_gate)
            _kept.Add(stream);
    }

    /// <summary>Count a stream that was just decoded to <paramref name="bytes"/> bytes.</summary>
    public void Add(PdfStream stream, long bytes)
    {
        List<PdfStream>? release = null;
        lock (_gate)
        {
            _decoded.Enqueue((new WeakReference<PdfStream>(stream), bytes));
            _bytes += bytes;
            while (_bytes > maxBytes && _decoded.Count > 1)
            {
                var (oldest, size) = _decoded.Dequeue();
                _bytes -= size;
                if (oldest.TryGetTarget(out var target) && !ReferenceEquals(target, stream) && !_kept.Contains(target))
                    (release ??= []).Add(target);
            }
        }

        // An edited stream keeps its bytes: they may be the only copy, and its /Filter may have changed.
        foreach (var old in release ?? [])
        {
            if (old.IsPristine)
                old.TryReleaseDecodedWithoutWaiting(out _);
        }
    }
}
