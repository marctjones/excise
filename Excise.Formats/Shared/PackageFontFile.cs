using System.Buffers.Binary;
using System.Globalization;
using Excise.Fonts;

namespace Excise.Formats.Shared;

/// <summary>A font part: made readable when it is obfuscated, taken out of its collection, and measured.</summary>
internal sealed class PackageFontFile
{
    private readonly TrueTypeFontFile _font;
    private readonly byte[]? _glyf, _loca, _vmtx, _vorg;
    private readonly bool _longLoca;
    private readonly int _verticalMetrics;
    private readonly double _ascender, _descender;

    private PackageFontFile(byte[] data)
    {
        _font = TrueTypeFontFile.Parse(data);
        var tables = SfntTables.Read(data);
        _glyf = tables.Copy("glyf");
        _loca = tables.Copy("loca");
        _vmtx = tables.Copy("vmtx");
        _vorg = tables.Copy("VORG");
        _longLoca = tables.Copy("head") is { Length: >= 52 } head && I16(head, 50) != 0;
        _verticalMetrics = tables.Copy("vhea") is { Length: >= 36 } vhea ? U16(vhea, 34) : 0;
        (_ascender, _descender) = tables.Copy("OS/2") is { Length: >= 78 } os2
            ? (I16(os2, 68), Math.Abs(I16(os2, 70)))
            : (_font.Ascent, Math.Abs(_font.Descent));
        if (_font.IsCff && tables.Copy("CFF ") is { } cff && CffParser.Parse(cff) is { IsCidKeyed: true, CidToGlyph: { } cids })
            CidToGlyph = cids;
    }

    public TrueTypeFontFile Font => _font;

    /// <summary>The glyph for each character number of a font that numbers its characters itself; null for other fonts.</summary>
    public IReadOnlyDictionary<int, int>? CidToGlyph { get; }

    /// <exception cref="InvalidDataException">The part is not a font Excise can read.</exception>
    public static PackageFontFile Read(byte[] data, string part, int faceIndex)
    {
        try
        {
            // An obfuscated font does not start as one. The name is checked rather than the content type,
            // because both kinds of package use the same scheme and some producers mislabel the part.
            if (!LooksLikeFont(data))
                Deobfuscate(data, part);
            return new PackageFontFile(SfntWriter.IsCollection(data)
                ? SfntWriter.FromCollection(data, faceIndex) ?? throw new NotSupportedException("The font collection has no such face.")
                : data);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException($"The font {part} can't be read.", ex);
        }
    }

    private static bool LooksLikeFont(ReadOnlySpan<byte> data) =>
        SfntTables.IsFont(data) || SfntWriter.IsCollection(data);

    /// <summary>
    /// The first 32 bytes are combined, by XOR, with the GUID that is the part's name, its bytes in
    /// reverse order of how they are written.
    /// </summary>
    private static void Deobfuscate(byte[] data, string part)
    {
        var name = part[(part.LastIndexOf('/') + 1)..];
        var dot = name.IndexOf('.');
        var digits = string.Concat((dot < 0 ? name : name[..dot]).Where(char.IsAsciiHexDigit));
        if (digits.Length != 32 || data.Length < 32)
            throw new NotSupportedException("The font is neither readable nor named by a GUID.");
        var key = Convert.FromHexString(digits);
        for (var i = 0; i < 32; i++)
            data[i] ^= key[15 - i % 16];
    }

    public double AdvanceEm(int glyph) => (double)_font.AdvanceWidth(glyph) / _font.UnitsPerEm;

    /// <summary>
    /// For sideways text, how far above the baseline the glyph's top centre is, and how far the text moves
    /// on after it, in em. The order of the tables is the one Microsoft gives for XPS.
    /// </summary>
    public (double Top, double Advance) SidewaysEm(int glyph)
    {
        double top = VerticalOrigin(glyph) ?? _ascender;
        return (top / _font.UnitsPerEm, (top + _descender) / _font.UnitsPerEm);
    }

    private int? VerticalOrigin(int glyph)
    {
        if (_font.IsCff)
        {
            if (_vorg is not { Length: >= 8 })
                return null;
            for (var at = 8; at + 4 <= _vorg.Length; at += 4)
            {
                if (U16(_vorg, at) == glyph)
                    return I16(_vorg, at + 2);
            }
            return I16(_vorg, 4);
        }

        if (_glyf == null || _loca == null || _vmtx == null || _verticalMetrics == 0)
            return null;
        var size = _longLoca ? 4 : 2;
        if (glyph < 0 || (glyph + 1) * size > _loca.Length)
            return null;
        var outline = _longLoca ? BinaryPrimitives.ReadUInt32BigEndian(_loca.AsSpan(glyph * 4)) : U16(_loca, glyph * 2) * 2L;
        var bearing = glyph < _verticalMetrics ? glyph * 4 + 2 : _verticalMetrics * 4 + (glyph - _verticalMetrics) * 2;
        return outline + 10 <= _glyf.Length && bearing + 2 <= _vmtx.Length
            ? I16(_glyf, (int)outline + 8) + I16(_vmtx, bearing)
            : null;
    }

    private static int U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
    private static int I16(byte[] data, int at) => BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(at));

    /// <summary>The face a font reference names: "font.ttc#1" is the second.</summary>
    public static int FaceIndex(string uri)
    {
        var fragment = uri.IndexOf('#');
        return fragment >= 0 && int.TryParse(uri.AsSpan(fragment + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0;
    }
}
