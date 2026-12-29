using System.Buffers.Binary;
using System.Text;

namespace Excise.Formats.DjVu;

/// <summary>A chunk of the IFF 85 container (8.2). The data of a FORM starts with its secondary id.</summary>
internal readonly record struct DjVuChunk(string Id, ReadOnlyMemory<byte> Data)
{
    private const int HeaderLength = 8;

    /// <summary>For a FORM its secondary id, such as DJVU; otherwise empty.</summary>
    public string FormType => Id == "FORM" && Data.Length >= 4 ? IdAt(Data.Span) : "";

    /// <summary>The chunks in a FORM.</summary>
    public IEnumerable<DjVuChunk> Children()
    {
        for (var at = 4; Read(Data, at) is { } chunk; at += HeaderLength + chunk.Data.Length)
        {
            yield return chunk;
            // Chunks start at even offsets from the start of the file, and so of any FORM's data.
            at += chunk.Data.Length & 1;
        }
    }

    /// <summary>The chunk at an offset, cut to what is there when the file ends early; null when there is none.</summary>
    public static DjVuChunk? Read(ReadOnlyMemory<byte> data, long offset)
    {
        if (offset < 0 || offset + HeaderLength > data.Length)
            return null;
        var rest = data[(int)offset..];
        var length = BinaryPrimitives.ReadUInt32BigEndian(rest.Span[4..]);
        var available = rest.Length - HeaderLength;
        return new DjVuChunk(IdAt(rest.Span), rest.Slice(HeaderLength, (int)Math.Min(length, available)));
    }

    private static string IdAt(ReadOnlySpan<byte> data) => Encoding.ASCII.GetString(data[..4]);
}
