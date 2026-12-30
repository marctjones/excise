using System.Buffers;
using System.IO.Compression;
using Excise.Objects.Parsing;

namespace Excise.Objects.Filters;

internal sealed class FlateFilterDecoder : AliasedFilterDecoder
{
    public FlateFilterDecoder()
        : base("FlateDecode", "Fl")
    {
    }

    public override byte[] Decode(byte[] data, PdfFilterDecodeContext context)
    {
        var hint = ClampHint(context.Stream?.ExpectedDecodedLength ?? 0, data.LongLength, context.MaxDecodedBytes);
        var decoded = DecodeFlateData(data, context.MaxDecodedBytes, hint);
        return PdfPredictor.ApplyIfNeeded(decoded, context.DecodeParms);
    }

    /// <summary>
    /// The most a resolve-time size hint may make the first chunk. The hint comes
    /// from UNTRUSTED dictionary values, so a /Width /Height claiming 40 GB over a
    /// 20-byte stream must allocate 1,280 bytes, not 40 GB: Flate cannot expand
    /// more than ~1032:1 in theory and real images sit far below 64:1, so a claim
    /// past that ratio is either hostile or a flat image that will simply fall
    /// back to chunked growth. Also bounded by the decode ceiling itself.
    /// </summary>
    internal const long MaxHintToEncodedRatio = 64;

    internal static long ClampHint(long hint, long encodedLength, long maxDecodedBytes)
    {
        if (hint <= 0 || encodedLength <= 0)
            return 0;
        var cap = Math.Min(maxDecodedBytes, checked(encodedLength * MaxHintToEncodedRatio));
        var clamped = Math.Min(hint, cap);
        return clamped > int.MaxValue - 64 ? 0 : clamped;
    }

    /// <summary>
    /// Exposed with an explicit cap for <see cref="StreamDecodeLimits"/>'s own
    /// tests: a production-sized (512 MiB) bomb is real memory and CPU work to
    /// generate and decode, so the resource-guard test passes a small cap here
    /// instead of waiting for the production ceiling.
    /// </summary>
    /// <param name="expectedDecodedBytes">
    /// Size hint for the decoded output (0 = none). Already clamped by
    /// <see cref="ClampHint"/> when it comes through <see cref="Decode"/>;
    /// a direct caller passes what it likes and pays at most one extra copy.
    /// </param>
    internal static byte[] DecodeFlateData(byte[] data, long maxDecodedBytes, long expectedDecodedBytes = 0)
    {
        if (TryDecodeWithSystemZlib(data, maxDecodedBytes, expectedDecodedBytes) is { } fast)
            return fast;

        var attempts = GetAttemptOrder(data, maxDecodedBytes, expectedDecodedBytes);
        Exception? firstError = null;

        foreach (var attempt in attempts)
        {
            try
            {
                return attempt(data);
            }
            // A resource-guard trip (StreamDecodeLimits) is deliberately NOT
            // caught here: it must propagate, not be treated as "try the next
            // decode strategy" and retried against an equally hostile input.
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                firstError ??= ex;
            }
        }

        throw new PdfParseException("Could not decode Flate stream", firstError!);
    }

    /// <summary>
    /// #2345: the first attempt through the OS zlib where it is the faster
    /// inflater (<see cref="SystemZlibInflateStream"/>), with the same first
    /// strategy the managed order picks. Managed ZLibStream/DeflateStream end a
    /// truncated stream (a missing Adler-32 included) without an error, so the
    /// managed order would stop at that first attempt too; the native stream
    /// ends it the same way with the same bytes. Any error returns null and runs
    /// the managed attempts below exactly as before, so every retry with another
    /// strategy is still the managed one. A resource-guard trip propagates, as
    /// it does from the managed attempts.
    /// </summary>
    private static byte[]? TryDecodeWithSystemZlib(byte[] data, long maxDecodedBytes, long expected)
    {
        if (!SystemZlibInflateStream.IsAvailable || IsGzip(data))
            return null;
        try
        {
            using var inflate = new SystemZlibInflateStream(data, 0, data.Length,
                LooksLikeZlibHeader(data) ? SystemZlibInflateStream.ZlibWindowBits : SystemZlibInflateStream.RawDeflateWindowBits);
            return CopyToArray(inflate, maxDecodedBytes, expected);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// #2574: what a damaged Flate stream holds before the damage, at most
    /// <paramref name="maxBytes"/>. Read a byte at a time: a read that meets the
    /// damage gives back nothing of what it had inflated.
    /// </summary>
    internal static byte[] DecodeUntilDamage(byte[] data, int maxBytes)
    {
        var output = new MemoryStream();
        try
        {
            using var inflate = OpenDecodeStream(data);
            for (int b; output.Length < maxBytes && (b = inflate.ReadByte()) >= 0;)
                output.WriteByte((byte)b);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            // The damage: keep what came before it.
        }
        return output.ToArray();
    }

    private static bool IsGzip(byte[] data) => data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B;

    private static IReadOnlyList<Func<byte[], byte[]>> GetAttemptOrder(byte[] data, long maxDecodedBytes, long expected)
    {
        byte[] Zlib(byte[] d) => DecodeZlib(d, maxDecodedBytes, expected);
        byte[] RawDeflate(byte[] d) => DecodeRawDeflate(d, maxDecodedBytes, expected);
        byte[] Gzip(byte[] d) => DecodeGzip(d, maxDecodedBytes, expected);

        var looksLikeGzip = data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B;
        var looksLikeZlib = LooksLikeZlibHeader(data);

        if (looksLikeGzip)
            return new Func<byte[], byte[]>[] { Gzip, RawDeflate, Zlib };

        if (looksLikeZlib)
            return new Func<byte[], byte[]>[] { Zlib, RawDeflate, Gzip };

        return new Func<byte[], byte[]>[] { RawDeflate, Zlib, Gzip };
    }

    /// <summary>
    /// F2 (#1207/#1677): the Flate data as a forward-only <see cref="Stream"/>, for a
    /// reader that consumes rows and never wants the whole inflated array. Chooses the
    /// SAME first attempt <see cref="GetAttemptOrder"/> would: gzip magic → gzip, zlib
    /// header → zlib, else raw deflate with the header skip. A stream cannot retry a
    /// different strategy after a partial read, so a caller that hits
    /// <see cref="InvalidDataException"/> mid-way must fall back to the materialised
    /// path, which still has all three attempts.
    /// </summary>
    internal static Stream OpenDecodeStream(byte[] data)
    {
        if (IsGzip(data))
            return new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        // #2345: same first strategy, same endings (an error throws, a truncated
        // stream just ends), through the faster OS inflater where there is one.
        if (SystemZlibInflateStream.IsAvailable)
            return new SystemZlibInflateStream(data, 0, data.Length,
                LooksLikeZlibHeader(data) ? SystemZlibInflateStream.ZlibWindowBits : SystemZlibInflateStream.RawDeflateWindowBits);
        if (LooksLikeZlibHeader(data))
            return new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        // No header skip here: DecodeRawDeflate only skips a zlib header when the zlib
        // attempt has already FAILED — a retry this forward-only path does not get.
        return new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
    }

    /// <summary>
    /// Whether zlib data doesn't match its own checksum or can't be read to its end. <see cref="Decode"/> lets
    /// that pass, because many files have a wrong checksum and right data.
    /// </summary>
    internal static bool FailsItsChecksum(byte[] data)
    {
        if (!LooksLikeZlibHeader(data))
            return false;
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
            zlib.CopyTo(Stream.Null);
            return false;
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }

    internal static bool LooksLikeZlibHeader(byte[] data)
    {
        if (data.Length < 2)
            return false;

        int cmf = data[0];
        int flg = data[1];
        return (cmf & 0x0F) == 8 && ((cmf << 8) + flg) % 31 == 0;
    }

    private static byte[] DecodeZlib(byte[] data, long maxDecodedBytes, long expected)
    {
        using var input = new MemoryStream(data);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        return CopyToArray(zlib, maxDecodedBytes, expected);
    }

    private static byte[] DecodeRawDeflate(byte[] data, long maxDecodedBytes, long expected)
    {
        int offset = 0;
        if (LooksLikeZlibHeader(data))
        {
            offset = 2;
            if ((data[1] & 0x20) != 0)
                offset += 4;
        }

        using var input = new MemoryStream(data, offset, data.Length - offset);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        return CopyToArray(deflate, maxDecodedBytes, expected);
    }

    private static byte[] DecodeGzip(byte[] data, long maxDecodedBytes, long expected)
    {
        using var input = new MemoryStream(data);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        return CopyToArray(gzip, maxDecodedBytes, expected);
    }

    /// <summary>First chunk size: below the 85 KB large-object-heap threshold,
    /// so a small content stream never touches the LOH until its final array.</summary>
    internal const int InitialChunkBytes = 81920;

    /// <summary>Chunks double up to this size, then stay at it.</summary>
    internal const int MaxChunkBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Reads in bounded chunks rather than <c>stream.CopyTo</c>, checking the
    /// running total against <paramref name="maxDecodedBytes"/> on every
    /// chunk (#1408) -- a tiny compressed stream can expand to gigabytes via
    /// Flate, and a single unbounded <c>CopyTo</c> would allocate every one
    /// of them before this method ever got a chance to say no.
    /// </summary>
    /// <remarks>
    /// #1207/#1482: the decompressor fills a list of geometrically growing
    /// chunks directly, and the result is copied ONCE into an exact-size
    /// array. This replaced a <see cref="MemoryStream"/> whose doubling
    /// capacity plus the final <c>ToArray</c> copy allocated ~4x the decoded
    /// size and held up to 3x live at the end: on the Altona technical2 x4
    /// page that was 2.2 GiB of large-object-heap churn for ~526 MiB of
    /// images. Now the total allocation is ~2x the decoded size and at most
    /// 2x is live. The output bytes are the same bytes in the same order.
    ///
    /// Each new chunk is clamped to the remaining ceiling plus one byte, so a
    /// pre-allocated chunk can never outrun the #1408 guard: the read that
    /// crosses the ceiling is the next one, not an allocation past it.
    /// <para>#1626: without a hint the first chunk is only ever scratch (its
    /// bytes are always copied into the exact-size result), so it is rented
    /// from the shared pool, as <c>Stream.CopyTo</c>'s buffer was before
    /// #1408, and cleared on return. A fresh 80 KB array per decode cost every
    /// small stream (a font dictionary's stream, a short content stream) 80 KB
    /// of garbage: +193 MB on save-roundtrip over the smoke corpus. Only the
    /// first <c>capacity</c> bytes of the rented array are ever written or
    /// read, so the bytes and the guard are exactly as before.</para>
    /// </remarks>
    private static byte[] CopyToArray(Stream stream, long maxDecodedBytes, long expected = 0)
    {
        List<byte[]>? full = null;   // every entry is full to its own Length
        long total = 0;
        // F1 (#1207): with a hint the FIRST chunk is the whole expected output,
        // so a correct hint never grows and never copies. ⚠️ The naive shape —
        // "allocate a hint-sized chunk and otherwise leave the loop alone" —
        // saves NOTHING: the loop below allocates the next chunk the moment the
        // current one is full, before the read that would discover EOF, so an
        // exact hint would fill its chunk, allocate a follow-on, read 0, and
        // take the copy path anyway with hint + chunk + result live. Hence the
        // one-byte EOF probe below, taken only on the hinted first chunk.
        var hintedFirst = expected > 0;
        var capacity = NextChunkSize(hintedFirst ? expected : InitialChunkBytes, total, maxDecodedBytes);
        var rented = hintedFirst ? null : ArrayPool<byte>.Shared.Rent(capacity);
        var current = rented ?? new byte[capacity];
        var used = 0;
        var rentedUsed = 0;   // how much of the rented chunk holds output, once it is full or final

        try
        {
            while (true)
            {
                if (used == capacity)
                {
                    if (hintedFirst && full is null)
                    {
                        hintedFirst = false;
                        var probe = stream.ReadByte();
                        if (probe < 0)
                            return current; // the hint was exact: the chunk IS the result, no copy

                        full = new List<byte[]> { current };
                        capacity = NextChunkSize(Math.Min((long)capacity * 2, MaxChunkBytes), total, maxDecodedBytes);
                        current = new byte[capacity];
                        current[0] = (byte)probe;
                        used = 1;
                        total += 1;
                        StreamDecodeLimits.ThrowIfExceeded(total, maxDecodedBytes);
                        continue;
                    }

                    if (ReferenceEquals(current, rented))
                        rentedUsed = used;   // the rented chunk is copied from rentedUsed, not its Length
                    else
                        (full ??= new List<byte[]>()).Add(current);
                    capacity = NextChunkSize(Math.Min((long)capacity * 2, MaxChunkBytes), total, maxDecodedBytes);
                    current = new byte[capacity];
                    used = 0;
                }

                var read = stream.Read(current, used, capacity - used);
                if (read <= 0)
                    break;

                total += read;
                StreamDecodeLimits.ThrowIfExceeded(total, maxDecodedBytes);
                used += read;
            }

            var result = GC.AllocateUninitializedArray<byte>(checked((int)total));
            var offset = 0;
            if (rented is not null && !ReferenceEquals(current, rented))
            {
                // The rented chunk filled and was followed by fresh ones.
                Buffer.BlockCopy(rented, 0, result, offset, rentedUsed);
                offset += rentedUsed;
            }
            if (full is not null)
            {
                foreach (var chunk in full)
                {
                    Buffer.BlockCopy(chunk, 0, result, offset, chunk.Length);
                    offset += chunk.Length;
                }
            }

            Buffer.BlockCopy(current, 0, result, offset, used);
            return result;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static int NextChunkSize(long preferred, long decodedSoFar, long maxDecodedBytes)
    {
        var remainingPlusOne = maxDecodedBytes - decodedSoFar + 1;
        return (int)Math.Max(1, Math.Min(preferred, remainingPlusOne));
    }
}
