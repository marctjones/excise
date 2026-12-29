using System.Buffers.Binary;
using System.Text;

namespace Excise.Formats.DjVu;

/// <summary>Reads the big-endian fields of a chunk. Reading past the end means the file is damaged.</summary>
internal ref struct ByteReader(ReadOnlySpan<byte> data)
{
    private ReadOnlySpan<byte> _rest = data;

    public readonly bool AtEnd => _rest.IsEmpty;

    public byte Byte() => Bytes(1)[0];

    public int UInt16() => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));

    public int UInt24() => (UInt16() << 8) | Byte();

    public uint UInt32() => BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));

    public string Text(int length) => Encoding.UTF8.GetString(Bytes(length));

    public string ZeroTerminatedText()
    {
        var length = _rest.IndexOf((byte)0);
        if (length < 0)
            length = _rest.Length;
        var text = Text(length);
        if (!AtEnd)
            Byte();
        return text;
    }

    public ReadOnlySpan<byte> Bytes(int length)
    {
        if (length > _rest.Length)
            throw new DjVuFormatException("The DjVu file is damaged or cut off.");
        var bytes = _rest[..length];
        _rest = _rest[length..];
        return bytes;
    }
}
