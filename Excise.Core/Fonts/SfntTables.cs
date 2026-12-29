using System.Buffers.Binary;
using System.Text;

namespace Excise.Core.Fonts;

/// <summary>
/// The table list of a TrueType or OpenType file.
/// </summary>
/// <remarks>
/// A table that starts outside the file is not there, and one that runs past the end stops at the end, so that the
/// text of a cut-off font can still be read. The first of two tables with the same name counts, as in FreeType.
/// Code that writes a font asks <see cref="IsDamaged"/> first and leaves such a font as it is.
/// </remarks>
internal sealed class SfntTables
{
    /// <summary>The version of an OpenType font with CFF outlines, "OTTO".</summary>
    public const uint OpenTypeCff = 0x4F54544F;

    /// <summary>The version in Apple's TrueType fonts, "true".</summary>
    private const uint AppleTrueType = 0x74727565;

    private readonly byte[] _file;

    private SfntTables(byte[] file, uint version, List<Table> all, bool isDamaged)
    {
        _file = file;
        Version = version;
        All = all;
        IsDamaged = isDamaged;
    }

    /// <param name="Tag">One character for each of the four bytes.</param>
    /// <param name="IsCut">The table should be longer: the file ends in it. Font backends ignore such a table.</param>
    public readonly record struct Table(string Tag, int Offset, int Length, bool IsCut = false);

    public uint Version { get; }

    /// <summary>
    /// A file starts as one TrueType or OpenType font. A collection of fonts, which <see cref="SfntWriter.IsCollection"/>
    /// tells, does not; nor does bare CFF or Type 1.
    /// </summary>
    public static bool IsFont(ReadOnlySpan<byte> file) =>
        BinaryPrimitives.TryReadUInt32BigEndian(file, out var version) && (version == OpenTypeCff || IsTrueType(version));

    /// <summary>The version of a font with TrueType outlines.</summary>
    public static bool IsTrueType(uint version) => version is SfntWriter.TrueType or AppleTrueType;

    /// <summary>In the order of the file.</summary>
    public IReadOnlyList<Table> All { get; }

    /// <summary>The list, or a table in it, does not fit in the file.</summary>
    public bool IsDamaged { get; }

    /// <param name="start">Where the list is, in a collection of fonts. The tables count from the start of the file.</param>
    public static SfntTables Read(byte[] file, int start = 0)
    {
        ArgumentNullException.ThrowIfNull(file);
        var tables = new List<Table>();
        if (start < 0 || start > file.Length - 12)
            return new SfntTables(file, 0, tables, isDamaged: true);

        var header = file.AsSpan(start);
        int count = BinaryPrimitives.ReadUInt16BigEndian(header[4..]);
        var isDamaged = false;
        for (var i = 0; i < count; i++)
        {
            var at = 12 + 16 * i;
            if (at + 16 > header.Length)
            {
                isDamaged = true;
                break;
            }
            var tag = Encoding.Latin1.GetString(header.Slice(at, 4));
            var offset = BinaryPrimitives.ReadUInt32BigEndian(header[(at + 8)..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(header[(at + 12)..]);
            var isCut = offset > (uint)file.Length || length > (uint)file.Length - offset;
            if (isCut)
            {
                isDamaged = true;
                if (offset >= (uint)file.Length) continue;
                length = (uint)file.Length - offset;
            }
            if (!tables.Exists(t => t.Tag == tag))
                tables.Add(new Table(tag, (int)offset, (int)length, isCut));
        }
        return new SfntTables(file, BinaryPrimitives.ReadUInt32BigEndian(header), tables, isDamaged);
    }

    public bool Contains(string tag) => Find(tag) != null;

    public Table? Find(string tag)
    {
        foreach (var table in All)
            if (table.Tag == tag) return table;
        return null;
    }

    public ReadOnlySpan<byte> Bytes(Table table) => _file.AsSpan(table.Offset, table.Length);

    /// <summary>A copy of the table, or null when it is not there or is empty.</summary>
    public byte[]? Copy(string tag) => Find(tag) is { Length: > 0 } table ? Bytes(table).ToArray() : null;
}
