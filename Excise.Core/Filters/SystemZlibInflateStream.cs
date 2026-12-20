using System.Runtime.InteropServices;

namespace Excise.Core.Filters;

/// <summary>
/// Inflate through the operating system's zlib (<c>/usr/lib/libz.1.dylib</c>) on
/// macOS arm64 (#2345). The zlib-ng that .NET links into the runtime and into
/// every NativeAOT binary is built for osx-arm64 with only its portable C kernels
/// (<c>inflate_fast_c</c>, <c>adler32_c</c>, <c>chunkmemset_c</c>; no NEON), and
/// inflate was ~55% of the CPU on image-heavy pages. Apple's libz decodes the
/// same streams in about two thirds of the time, byte for byte the same.
/// </summary>
/// <remarks>
/// Inflate only. Every deflate stays on <see cref="System.IO.Compression"/>, so
/// the bytes excise writes do not change. Gzip stays managed too (multi-member
/// handling). The stream mirrors <see cref="System.IO.Compression.ZLibStream"/>'s
/// default (non-strict) behaviour: a data error throws
/// <see cref="InvalidDataException"/>, input that ends before the end of the
/// Flate stream ends the read without an error, and bytes after the end are
/// ignored. <c>SystemZlibInflateTests</c> pins each ending, and a truncation
/// at every cut point, against System.IO.Compression.
/// </remarks>
internal sealed unsafe partial class SystemZlibInflateStream : Stream
{
    private const string LibZ = "/usr/lib/libz.1.dylib";

    internal const int ZlibWindowBits = 15;
    internal const int RawDeflateWindowBits = -15;

    private const int Z_OK = 0;
    private const int Z_STREAM_END = 1;
    private const int Z_NEED_DICT = 2;
    private const int Z_BUF_ERROR = -5;
    private const int Z_NO_FLUSH = 0;

    private static readonly Lazy<bool> s_available = new(Probe);

    /// <summary>
    /// True on macOS arm64 when the system libz loads and is not zlib-ng. Only
    /// arm64 has been measured: on x64, .NET's zlib-ng has its SSE/AVX kernels.
    /// </summary>
    internal static bool IsAvailable => s_available.Value;

    /// <summary>What the bound library reports, for the guard test; null when unavailable.</summary>
    internal static string? LoadedVersion => IsAvailable ? Marshal.PtrToStringUTF8(ZlibVersion()) : null;

    private readonly byte[] _input;
    private readonly int _end;
    private int _position;
    private ZStream* _z;
    private bool _finished;

    internal SystemZlibInflateStream(byte[] input, int offset, int count, int windowBits)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, input.Length - offset);
        _input = input;
        _position = offset;
        _end = offset + count;

        // zlib keeps a back-pointer to the z_stream in its state and checks it on
        // every call, so the struct lives in native memory where it cannot move.
        _z = (ZStream*)NativeMemory.AllocZeroed((nuint)sizeof(ZStream));
        fixed (byte* version = "1.2.12\0"u8)
        {
            var rc = InflateInit2(_z, windowBits, version, sizeof(ZStream));
            if (rc != Z_OK)
            {
                NativeMemory.Free(_z);
                _z = null;
                // #2363 (CA2201): native zlib out of memory surfaces as the managed OutOfMemoryException,
                // which no broad catch may swallow (#1679).
                #pragma warning disable CA2201
                throw rc == -4 ? new OutOfMemoryException("zlib inflateInit2 failed") : new InvalidDataException($"zlib inflateInit2 returned {rc}");
                #pragma warning restore CA2201
            }
        }
    }

    ~SystemZlibInflateStream() => Release();

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_z == null, this);
        if (_finished || buffer.IsEmpty)
            return 0;

        fixed (byte* outp = buffer)
        fixed (byte* inp = _input)
        {
            while (true)
            {
                var availIn = (uint)(_end - _position);
                _z->NextIn = inp + _position;
                _z->AvailIn = availIn;
                _z->NextOut = outp;
                _z->AvailOut = (uint)buffer.Length;

                var rc = Inflate(_z, Z_NO_FLUSH);

                _position += (int)(availIn - _z->AvailIn);
                var produced = buffer.Length - (int)_z->AvailOut;

                switch (rc)
                {
                    case Z_STREAM_END:
                        _finished = true;
                        return produced;
                    case Z_OK:
                        if (produced > 0)
                            return produced;
                        if (_position == _end)
                            return 0; // input ended before the Flate stream did
                        continue;
                    case Z_BUF_ERROR:
                        // No progress possible: the input is exhausted mid-stream.
                        return produced;
                    case Z_NEED_DICT:
                        throw new InvalidDataException("Flate stream needs a preset dictionary");
                    case -4:
                        // #2363 (CA2201): native zlib out of memory surfaces as the managed OutOfMemoryException,
                        // which no broad catch may swallow (#1679).
                        #pragma warning disable CA2201
                        throw new OutOfMemoryException("zlib inflate ran out of memory");
                        #pragma warning restore CA2201
                    default:
                        throw new InvalidDataException($"Flate data is invalid (zlib {rc})");
                }
            }
        }
    }

    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 1 ? one[0] : -1;
    }

    protected override void Dispose(bool disposing)
    {
        Release(); // Stream.Dispose() already suppresses the finalizer
        base.Dispose(disposing);
    }

    private void Release()
    {
        if (_z == null)
            return;
        _ = InflateEnd(_z);
        NativeMemory.Free(_z);
        _z = null;
    }

    public override bool CanRead => _z != null;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private static bool Probe()
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            return false;
        try
        {
            // The NativeAOT binary carries zlib-ng's own `inflate`; an import that
            // bound to it would be the slow path this class exists to avoid.
            var version = Marshal.PtrToStringUTF8(ZlibVersion());
            return version is not null && version.StartsWith('1') && !version.Contains("ng", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    // z_stream on LP64 (zlib.h): uInt is 32-bit, uLong 64-bit.
    [StructLayout(LayoutKind.Sequential)]
    private struct ZStream
    {
        public byte* NextIn;
        public uint AvailIn;
        public nuint TotalIn;
        public byte* NextOut;
        public uint AvailOut;
        public nuint TotalOut;
        public nint Msg;
        public nint State;
        public nint ZAlloc;
        public nint ZFree;
        public nint Opaque;
        public int DataType;
        public nuint Adler;
        public nuint Reserved;
    }

    [LibraryImport(LibZ, EntryPoint = "zlibVersion")]
    private static partial nint ZlibVersion();

    [LibraryImport(LibZ, EntryPoint = "inflateInit2_")]
    private static partial int InflateInit2(ZStream* strm, int windowBits, byte* version, int streamSize);

    [LibraryImport(LibZ, EntryPoint = "inflate")]
    private static partial int Inflate(ZStream* strm, int flush);

    [LibraryImport(LibZ, EntryPoint = "inflateEnd")]
    private static partial int InflateEnd(ZStream* strm);
}
