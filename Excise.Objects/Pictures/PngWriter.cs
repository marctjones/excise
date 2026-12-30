using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;

namespace Excise.Objects.Pictures;

/// <summary>
/// Writes PNG files (ISO/IEC 15948) with 8 bits a sample. Every row is stored as the difference from the pixel to the
/// left, which on drawn pages is about as small as trying each filter and much faster (#1471).
/// </summary>
internal static class PngWriter
{
    /// <summary>Puts row <paramref name="y"/> into <paramref name="row"/>: red, green, blue and, if asked for, opacity.</summary>
    public delegate void RowReader(int y, Span<byte> row);

    public static void Write(Stream output, int width, int height, bool hasAlpha, RowReader readRow)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = (byte)(hasAlpha ? 6 : 2);
        header[10..].Clear();
        WriteChunk(output, "IHDR"u8, header);

        var pixel = hasAlpha ? 4 : 3;
        var length = checked(width * pixel);
        byte[] row = new byte[length], filtered = new byte[length + 1];
        filtered[0] = 1;
        using (var chunks = new DataChunks(output))
        using (var zlib = new ZLibStream(chunks, new ZLibCompressionOptions { CompressionLevel = 6 }))
        {
            for (var y = 0; y < height; y++)
            {
                readRow(y, row);
                SubtractLeft(row, filtered.AsSpan(1), pixel);
                zlib.Write(filtered);
            }
        }
        WriteChunk(output, "IEND"u8, []);
    }

    private static void SubtractLeft(ReadOnlySpan<byte> row, Span<byte> to, int pixel)
    {
        row[..pixel].CopyTo(to);
        var i = pixel;
        for (; i <= row.Length - Vector<byte>.Count; i += Vector<byte>.Count)
            (new Vector<byte>(row[i..]) - new Vector<byte>(row[(i - pixel)..])).CopyTo(to[i..]);
        for (; i < row.Length; i++)
            to[i] = (byte)(row[i] - row[i - pixel]);
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        // The check sum covers the type and the data.
        var chunk = new byte[data.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        type.CopyTo(chunk.AsSpan(4));
        data.CopyTo(chunk.AsSpan(8));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc32.Of(chunk.AsSpan(4, 4 + data.Length)));
        output.Write(chunk);
    }

    /// <summary>Cuts what is written to it into IDAT chunks, so that a large picture is not held whole.</summary>
    private sealed class DataChunks(Stream output) : Stream
    {
        private readonly byte[] _buffer = new byte[1 << 16];
        private int _count;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                var count = Math.Min(buffer.Length, _buffer.Length - _count);
                buffer[..count].CopyTo(_buffer.AsSpan(_count));
                buffer = buffer[count..];
                if ((_count += count) == _buffer.Length)
                    WriteBuffer();
            }
        }

        private void WriteBuffer()
        {
            if (_count > 0)
                WriteChunk(output, "IDAT"u8, _buffer.AsSpan(0, _count));
            _count = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                WriteBuffer();
            base.Dispose(disposing);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
