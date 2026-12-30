using System.IO.Compression;
using System.Runtime.InteropServices;
using AwesomeAssertions;
using Excise.Objects.Filters;
using Xunit;

namespace Excise.Objects.Tests.Filters;

/// <summary>
/// #2345: on macOS arm64 Flate inflates through the OS zlib, because the zlib-ng
/// .NET links in has no NEON kernels there. These pin that the fast path is the
/// one actually bound, and that it ends every kind of stream (complete,
/// truncated, corrupt, trailing bytes) the way <see cref="ZLibStream"/> and
/// <see cref="DeflateStream"/> do. The oracle is System.IO.Compression, not
/// excise.
/// </summary>
public class SystemZlibInflateTests
{
    private static readonly bool FastPathExpected =
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    [Fact]
    public void OnMacArm64_TheSystemZlibIsBound_AndItIsNotZlibNg()
    {
        // The guard against silently falling back to the slow inflater: a
        // probe that stops loading /usr/lib/libz, or an import that binds to
        // the zlib-ng compiled into a NativeAOT binary, turns this red.
        SystemZlibInflateStream.IsAvailable.Should().Be(FastPathExpected);
        if (FastPathExpected)
            SystemZlibInflateStream.LoadedVersion.Should().StartWith("1.").And.NotContainEquivalentOf("ng");
    }

    public static TheoryData<string> Cases => new()
    {
        "zlib", "raw", "zlib-truncated", "raw-truncated", "zlib-bad-adler", "zlib-trailing-bytes",
        "zlib-corrupt-middle", "zlib-header-only", "zlib-fdict",
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheForwardOnlyStream_EndsLikeSystemIoCompression(string name)
    {
        var (data, zlib) = Build(name);
        var expected = ReadAll(() => zlib
            ? new ZLibStream(new MemoryStream(data), CompressionMode.Decompress)
            : new DeflateStream(new MemoryStream(data), CompressionMode.Decompress));

        var actual = ReadAll(() => FlateFilterDecoder.OpenDecodeStream(data));

        // ZLibException is an IOException; every caller catches both alike.
        (actual.Error is null).Should().Be(expected.Error is null, name);
        if (expected.Error is null)
            actual.Bytes.Should().Equal(expected.Bytes, name);
    }

    [Theory]
    [InlineData("zlib")]
    [InlineData("raw")]
    [InlineData("zlib-trailing-bytes")]
    [InlineData("zlib-truncated")]
    public void TheMaterialisedDecode_MatchesSystemIoCompression(string name)
    {
        var (data, zlib) = Build(name);
        var expected = ReadAll(() => zlib
            ? new ZLibStream(new MemoryStream(data), CompressionMode.Decompress)
            : new DeflateStream(new MemoryStream(data), CompressionMode.Decompress));

        FlateFilterDecoder.DecodeFlateData(data, StreamDecodeLimits.MaxDecompressedBytes)
            .Should().Equal(expected.Bytes!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATruncationAtEveryCutPoint_DecodesToTheSameBytesAsSystemIoCompression(bool raw)
    {
        // A cut stream (a missing Adler-32 is the common real case) is not an
        // error to ZLibStream/DeflateStream: they return what they decoded. The
        // fast path must return exactly those bytes, through both entry points.
        var whole = Compress(Payload(), raw);
        for (var cut = 0; cut <= whole.Length; cut += cut < 64 ? 1 : 97)
        {
            var data = whole[..cut];
            var expected = ReadAll(() => raw
                ? new DeflateStream(new MemoryStream(data), CompressionMode.Decompress)
                : new ZLibStream(new MemoryStream(data), CompressionMode.Decompress));
            if (expected.Error is not null)
                continue; // an error runs the managed attempts unchanged; nothing to compare

            ReadAll(() => FlateFilterDecoder.OpenDecodeStream(data)).Bytes.Should().Equal(expected.Bytes!, $"stream, cut at {cut}");
            if (raw || cut >= 2) // the materialised order reads a 0/1-byte input as raw deflate
                FlateFilterDecoder.DecodeFlateData(data, StreamDecodeLimits.MaxDecompressedBytes)
                    .Should().Equal(expected.Bytes!, $"materialised, cut at {cut}");
        }
    }

    private static (byte[] Data, bool Zlib) Build(string name)
    {
        var plain = Payload();
        var zlib = Compress(plain, raw: false);
        var raw = Compress(plain, raw: true);
        return name switch
        {
            "zlib" => (zlib, true),
            "raw" => (raw, false),
            "zlib-truncated" => (zlib[..(zlib.Length / 2)], true),
            "raw-truncated" => (raw[..(raw.Length / 2)], false),
            "zlib-bad-adler" => (WithLastByteFlipped(zlib), true),
            "zlib-trailing-bytes" => ([.. zlib, .. "\r\nendstream garbage"u8], true),
            "zlib-corrupt-middle" => (WithCorruptMiddle(zlib), true),
            "zlib-header-only" => (zlib[..2], true),
            // FDICT set (0x78 0xBB is a valid header with the dictionary bit) and a dictionary id.
            "zlib-fdict" => ([0x78, 0xBB, 0x01, 0x02, 0x03, 0x04, .. zlib[2..]], true),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    private static byte[] Payload()
    {
        // Compressible but not trivial: repeated rows with noise, like image samples.
        var rng = new Random(2345);
        var bytes = new byte[600_000];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)((i % 251) ^ (rng.Next(8) == 0 ? rng.Next(256) : 0));
        return bytes;
    }

    private static byte[] Compress(byte[] plain, bool raw)
    {
        var ms = new MemoryStream();
        using (Stream z = raw ? new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true) : new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(plain);
        return ms.ToArray();
    }

    private static byte[] WithLastByteFlipped(byte[] data)
    {
        var copy = (byte[])data.Clone();
        copy[^1] ^= 0xFF;
        return copy;
    }

    private static byte[] WithCorruptMiddle(byte[] data)
    {
        var copy = (byte[])data.Clone();
        for (var i = copy.Length / 2; i < copy.Length / 2 + 64; i++)
            copy[i] = 0xFF;
        return copy;
    }

    private static (byte[]? Bytes, Type? Error) ReadAll(Func<Stream> open)
    {
        try
        {
            using var stream = open();
            var output = new MemoryStream();
            stream.CopyTo(output, 7919); // an odd buffer size, so reads end mid-block
            return (output.ToArray(), null);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return (null, ex.GetType());
        }
    }
}
