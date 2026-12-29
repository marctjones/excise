using System.Text;

namespace Excise.Formats.DjVu;

public enum DjVuZoneKind
{
    Page = 1,
    Column = 2,
    Region = 3,
    Paragraph = 4,
    Line = 5,
    Word = 6,
    Character = 7,
}

/// <summary>
/// An area of a page and its text. Left and Bottom count pixels from the bottom left of the page as it is stored,
/// before it is turned.
/// </summary>
public sealed record DjVuTextZone(
    DjVuZoneKind Kind, int Left, int Bottom, int Width, int Height, string Text, IReadOnlyList<DjVuTextZone> Children);

/// <summary>The hidden text of a page, from a TXTa or TXTz chunk (8.3.5).</summary>
/// <param name="Text">All of it.</param>
/// <param name="Page">Where it is, or null when the file does not say.</param>
public sealed record DjVuText(string Text, DjVuTextZone? Page)
{
    internal static DjVuText Read(ReadOnlySpan<byte> data)
    {
        var reader = new ByteReader(data);
        var utf8 = reader.Bytes(reader.UInt24());
        var text = Encoding.UTF8.GetString(utf8);
        if (reader.AtEnd || reader.Byte() != 1 || reader.AtEnd)
            return new DjVuText(text, null);
        var zones = new ZoneReader { Reader = reader, Text = utf8 };
        return new DjVuText(text, zones.Read(null, null, 0));
    }

    private ref struct ZoneReader
    {
        private const int Bias = 0x8000;

        public ByteReader Reader;
        public ReadOnlySpan<byte> Text;
        private int _count;
        private int _position;

        /// <param name="parent">The zone around this one, if any.</param>
        /// <param name="previous">The zone before it in the same parent, if any.</param>
        /// <param name="depth">How many zones are around it.</param>
        public DjVuTextZone Read((int Left, int Top)? parent, DjVuTextZone? previous, int depth)
        {
            if (++_count > DjVuLimits.TextZones || depth > DjVuLimits.Depth)
                throw new DjVuFormatException("The text of this DjVu page has too many parts.");
            var kind = (DjVuZoneKind)Reader.Byte();
            if (kind is < DjVuZoneKind.Page or > DjVuZoneKind.Character)
                throw new DjVuFormatException("The text of this DjVu page is damaged.");
            var x = Reader.UInt16() - Bias;
            var y = Reader.UInt16() - Bias;
            var width = Reader.UInt16() - Bias;
            var height = Reader.UInt16() - Bias;
            Reader.UInt16(); // not used
            var length = Reader.UInt24();
            var childCount = Reader.UInt24();

            // Zones that stack are measured down from the one before, zones side by side along its bottom.
            var (left, bottom) = (parent, previous, kind) switch
            {
                (null, null, _) => (x, y),
                (_, { } before, DjVuZoneKind.Page or DjVuZoneKind.Paragraph or DjVuZoneKind.Line) =>
                    (before.Left + x, before.Bottom - y - height),
                (_, { } before, _) => (before.Left + before.Width + x, before.Bottom + y),
                ({ } around, _, _) => (around.Left + x, around.Top - y - height),
            };

            var start = Math.Min(_position, Text.Length);
            var bytes = Text.Slice(start, Math.Min(length, Text.Length - start));
            var children = new List<DjVuTextZone>();
            for (var i = 0; i < childCount; i++)
                children.Add(Read((left, bottom + height), children.LastOrDefault(), depth + 1));
            _position = start + bytes.Length;
            return new DjVuTextZone(kind, left, bottom, width, height, Encoding.UTF8.GetString(bytes), children);
        }
    }
}
