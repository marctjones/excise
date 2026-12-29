using System.Buffers.Binary;

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>Reads bits, highest first, from one stretch of a JPEG XR file.</summary>
internal sealed class JpegXrBitReader
{
    /// <summary>Zero bytes that must follow the data, so that a look ahead at its end needs no check.</summary>
    public const int Padding = 16;

    private readonly byte[] _data;
    private readonly long _end;
    private long _position;

    /// <param name="data">The file, followed by <see cref="Padding"/> zero bytes.</param>
    /// <param name="start">Where to begin, in bytes.</param>
    public JpegXrBitReader(byte[] data, long start)
    {
        _data = data;
        _end = (data.LongLength - Padding) * 8;
        if (start < 0 || start * 8 >= _end)
            throw new InvalidDataException("A part of the JPEG XR picture lies outside its file.");
        _position = start * 8;
    }

    /// <summary>The first whole byte not read yet.</summary>
    public long BytePosition => (_position + 7) >> 3;

    /// <summary>The next bits, up to 32, without passing them.</summary>
    public uint Peek(int count)
    {
        if (count == 0)
            return 0;
        var next = BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan((int)(_position >> 3)));
        return (uint)((next << (int)(_position & 7)) >> (64 - count));
    }

    public void Skip(int count)
    {
        _position += count;
        if (_position > _end)
            throw new InvalidDataException("The JPEG XR picture ends too early.");
    }

    public int Read(int count)
    {
        var bits = Peek(count);
        Skip(count);
        return (int)bits;
    }

    public bool ReadFlag() => Read(1) != 0;

    /// <summary>A size bit by bit: zero, or a value followed by its sign.</summary>
    public int ReadSigned(int count)
    {
        var value = Read(count);
        return value != 0 && ReadFlag() ? -value : value;
    }

    public void AlignToByte() => _position = BytePosition * 8;
}
