using Excise.Formats.DjVu.Coding;

namespace Excise.Formats.DjVu;

internal enum ComponentKind
{
    Shared = 0,
    Page = 1,
    Thumbnails = 2,
}

/// <summary>One of the files that make up a document. Offset is where it starts in a bundled file, and 0 otherwise.</summary>
internal sealed record DjVuComponent(string Id, string Name, string Title, ComponentKind Kind, long Offset);

/// <summary>The list of a multipage document's components, from its DIRM chunk (8.3.2).</summary>
internal sealed record DjVuDirectory(bool IsBundled, IReadOnlyList<DjVuComponent> Components)
{
    public static DjVuDirectory Read(ReadOnlyMemory<byte> data)
    {
        var plain = new ByteReader(data.Span);
        var bundled = (plain.Byte() & 0x80) != 0;
        var count = plain.UInt16();
        if (count > DjVuLimits.Components)
            throw new DjVuFormatException("The DjVu file has too many parts.");
        var offsets = new uint[count];
        if (bundled)
        {
            for (var i = 0; i < count; i++)
                offsets[i] = plain.UInt32();
        }

        var packed = new ByteReader(BzzDecoder.Decode(data[(3 + (bundled ? 4 * count : 0))..]));
        packed.Bytes(3 * count); // sizes, which the components state themselves
        var flags = packed.Bytes(count);
        var components = new DjVuComponent[count];
        for (var i = 0; i < count; i++)
        {
            var id = packed.ZeroTerminatedText();
            var name = (flags[i] & 0x80) != 0 ? packed.ZeroTerminatedText() : id;
            var title = (flags[i] & 0x40) != 0 ? packed.ZeroTerminatedText() : id;
            components[i] = new DjVuComponent(id, name, title, (ComponentKind)(flags[i] & 0x3F), offsets[i]);
        }
        return new DjVuDirectory(bundled, components);
    }
}
