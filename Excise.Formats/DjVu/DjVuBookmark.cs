namespace Excise.Formats.DjVu;

/// <summary>An entry of the outline, from the NAVM chunk (8.3.3).</summary>
/// <param name="Title">What it says.</param>
/// <param name="Url">Where it goes: "#" and a component id or page number, a web address, or nothing.</param>
/// <param name="Children">The entries under it.</param>
public sealed record DjVuBookmark(string Title, string Url, IReadOnlyList<DjVuBookmark> Children)
{
    internal static IReadOnlyList<DjVuBookmark> ReadAll(ReadOnlySpan<byte> data)
    {
        var reader = new ByteReader(data);
        var left = reader.UInt16();
        var bookmarks = new List<DjVuBookmark>();
        while (left > 0 && !reader.AtEnd)
            bookmarks.Add(Read(ref reader, ref left, 0));
        return bookmarks;
    }

    private static DjVuBookmark Read(ref ByteReader reader, ref int left, int depth)
    {
        if (depth > DjVuLimits.Depth)
            throw new DjVuFormatException("The bookmarks of the DjVu file are nested too deeply.");
        left--;
        int childCount = reader.Byte();
        var title = reader.Text(reader.UInt24());
        var url = reader.Text(reader.UInt24());
        var children = new List<DjVuBookmark>();
        for (var i = 0; i < childCount && left > 0 && !reader.AtEnd; i++)
            children.Add(Read(ref reader, ref left, depth + 1));
        return new DjVuBookmark(title, url, children);
    }
}
