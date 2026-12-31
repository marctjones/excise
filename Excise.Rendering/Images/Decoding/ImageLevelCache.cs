using Excise.Objects.Primitives;

namespace Excise.Rendering.Images.Decoding;

/// <summary>
/// The shrunk copies (<see cref="ImageLevels"/>) of the images a render that keeps
/// samples (the viewer) has drawn reduced, kept on the image stream (#2354). Once an
/// image has level 1 its full-size samples are released: every draw at about 2:1 or
/// smaller reads a level, and only a draw past that inflates the samples again.
/// </summary>
/// <remarks>
/// <para><b>Lifetime.</b> Keyed weakly by the stream, as the JPX codec output is
/// (#2348). The viewer forgets a page's levels with its samples, in
/// <c>DecodedImageSampleRetention.ReleaseAllExcept</c>, so they are bounded by the
/// same realized-page set and memory-pressure trims the samples were. They are also
/// counted against <see cref="Budget"/> (#2422): past it, the levels of the image
/// drawn least recently go first, so a page of many large images cannot hold them all.</para>
///
/// <para><b>Never stale.</b> An entry holds only while the stream's bytes are the
/// ones it was built from (<see cref="PdfStream.StillReads"/>): a redaction that
/// rewrites an image's samples, or any other write, makes every later draw build
/// again from the new bytes. The image dictionary entries the pixels depend on are
/// compared too.</para>
/// </remarks>
internal static class ImageLevelCache
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfStream, Slot> Slots = new();

    /// <summary>Default <see cref="Budget"/>: 256 MiB of kept levels across every open document.</summary>
    internal const long DefaultByteBudget = 256L * 1024 * 1024;

    /// <summary>The byte budget every kept entry is charged to (#2422).</summary>
    internal static ImageLevelBudget Budget { get; } = new(DefaultByteBudget);

    /// <summary>One stream's entry, and the lock its build runs under.</summary>
    internal sealed class Slot
    {
        internal Entry? Entry { get; set; }

        /// <summary>This slot's place in <see cref="ImageLevelBudget"/>'s draw order. Guarded by the budget.</summary>
        internal ImageLevelBudget.Charge? Charge { get; set; }
    }

    internal sealed record Entry(
        WeakReference<byte[]> Encoded,
        WeakReference<byte[]> Decoded,
        bool ByDeferral,
        LevelKey Key,
        ImageLevels Levels);

    /// <summary>What the levels' pixels depend on besides the bytes.</summary>
    internal sealed record LevelKey(
        int Width,
        int Height,
        int BitsPerComponent,
        int Components,
        object ColorSpace,
        string Decode,
        string ColorKey)
    {
        public bool Matches(LevelKey other)
            => Width == other.Width && Height == other.Height &&
               BitsPerComponent == other.BitsPerComponent && Components == other.Components &&
               ReferenceEquals(ColorSpace, other.ColorSpace) &&
               Decode == other.Decode && ColorKey == other.ColorKey;
    }

    /// <summary>
    /// The key for <paramref name="stream"/>'s draw described by
    /// <paramref name="request"/>, or null when its colour space is a resource name
    /// another page could bind differently (then nothing is kept).
    /// </summary>
    internal static LevelKey? KeyFor(PdfStream stream, RawSampleImageDecodeRequest request, string fallbackColorSpace)
    {
        object colorSpace;
        switch (stream.GetOptional("ColorSpace"))
        {
            case null:
                colorSpace = string.Intern(fallbackColorSpace);
                break;
            case PdfName name when name.Value is "DeviceGray" or "DeviceRGB" or "DeviceCMYK" or "G" or "RGB" or "CMYK":
                colorSpace = string.Intern(name.Value);
                break;
            case PdfName:
                return null;
            case var other:
                colorSpace = other;
                break;
        }

        return new LevelKey(
            request.Width,
            request.Height,
            request.BitsPerComponent,
            request.ComponentsPerPixel,
            colorSpace,
            request.DecodeArray == null ? "" : string.Join(',', request.DecodeArray),
            request.ColorKeyMask == null ? "" : string.Join(',', request.ColorKeyMask));
    }

    internal static Slot SlotFor(PdfStream stream) => Slots.GetValue(stream, static _ => new Slot());

    /// <summary>The levels kept for <paramref name="stream"/>, when they still describe it. Caller holds the slot.</summary>
    internal static ImageLevels? TryGet(PdfStream stream, Slot slot, LevelKey key)
    {
        if (slot.Entry is not { } entry)
            return null;
        if (!entry.Key.Matches(key) || !stream.StillReads(entry.Encoded, entry.Decoded, entry.ByDeferral))
        {
            slot.Entry = null;
            Budget.Release(slot);
            return null;
        }

        Budget.Touch(slot);
        return entry.Levels;
    }

    /// <summary>Keeps <paramref name="levels"/>, built from <paramref name="decoded"/>. Caller holds the slot.</summary>
    internal static void Store(PdfStream stream, Slot slot, LevelKey key, byte[] decoded, ImageLevels levels)
    {
        slot.Entry = new Entry(
            new WeakReference<byte[]>(stream.EncodedData),
            new WeakReference<byte[]>(decoded),
            stream.IsDecodedByDeferral(decoded),
            key,
            levels);
        Budget.Keep(slot, levels.Bytes);
    }

    /// <summary>
    /// Drops <paramref name="stream"/>'s levels. Returns the bytes they held, 0 when
    /// there were none, and null without waiting when a build for the stream is
    /// running (the caller tries again later, as for busy samples).
    /// </summary>
    public static long? Forget(PdfStream stream)
    {
        if (!Slots.TryGetValue(stream, out var slot))
            return 0;
        if (!Monitor.TryEnter(slot))
            return null;
        try
        {
            var bytes = slot.Entry?.Levels.Bytes ?? 0;
            slot.Entry = null;
            Budget.Release(slot);
            return bytes;
        }
        finally
        {
            Monitor.Exit(slot);
        }
    }

    /// <summary>The bytes kept for <paramref name="stream"/> (tests and diagnostics).</summary>
    internal static long BytesOf(PdfStream stream)
        => Slots.TryGetValue(stream, out var slot) && slot.Entry is { } entry ? entry.Levels.Bytes : 0;
}
