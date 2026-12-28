using System.Buffers.Binary;
using System.Globalization;
using Excise.Core.Fonts;

namespace Excise.Xps;

/// <summary>A font part: made readable when it is obfuscated, taken out of its collection, and measured.</summary>
internal sealed class XpsFontFile
{
    private readonly TrueTypeFontFile _font;
    private readonly byte[]? _glyf, _loca, _vmtx, _vorg;
    private readonly bool _longLoca;
    private readonly int _verticalMetrics;
    private readonly double _ascender, _descender;

    private XpsFontFile(byte[] data)
    {
        _font = TrueTypeFontFile.Parse(data);
        _glyf = SfntTableReader.ExtractTable(data, "glyf");
        _loca = SfntTableReader.ExtractTable(data, "loca");
        _vmtx = SfntTableReader.ExtractTable(data, "vmtx");
        _vorg = SfntTableReader.ExtractTable(data, "VORG");
        _longLoca = SfntTableReader.ExtractTable(data, "head") is { Length: >= 52 } head && I16(head, 50) != 0;
        _verticalMetrics = SfntTableReader.ExtractTable(data, "vhea") is { Length: >= 36 } vhea ? U16(vhea, 34) : 0;
        (_ascender, _descender) = SfntTableReader.ExtractTable(data, "OS/2") is { Length: >= 72 } os2
            ? (I16(os2, 68), Math.Abs(I16(os2, 70)))
            : (_font.Ascent, Math.Abs(_font.Descent));
    }

    public TrueTypeFontFile Font => _font;

    /// <exception cref="InvalidDataException">The part is not a font Excise can read.</exception>
    public static XpsFontFile Read(byte[] data, string part, int faceIndex)
    {
        try
        {
            // An obfuscated font does not start as one. The name is checked rather than the content type,
            // because both kinds of package use the same scheme and some producers mislabel the part.
            if (!LooksLikeFont(data))
                Deobfuscate(data, part);
            return new XpsFontFile(data.AsSpan().StartsWith("ttcf"u8) ? Face(data, faceIndex) : data);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException($"The font {part} can't be read.", ex);
        }
    }

    private static bool LooksLikeFont(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0, 1, 0, 0]) || data.StartsWith("OTTO"u8) || data.StartsWith("true"u8) || data.StartsWith("ttcf"u8);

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

    /// <summary>One face of a TrueType collection as a font file of its own.</summary>
    private static byte[] Face(byte[] data, int index)
    {
        var count = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
        if (index < 0 || index >= count)
            throw new NotSupportedException("The font collection has no such face.");
        var at = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12 + index * 4)));
        var tables = U16(data, at + 4);
        var header = 12 + tables * 16;
        using var face = new MemoryStream();
        face.Write(data, at, header);
        var records = data.AsSpan(at, header).ToArray();
        for (var i = 0; i < tables; i++)
        {
            var record = records.AsSpan(12 + i * 16, 16);
            var offset = checked((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]));
            var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]));
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)face.Length);
            face.Write(data.AsSpan(offset, length));
            while (face.Length % 4 != 0)
                face.WriteByte(0);
        }
        var result = face.ToArray();
        records.CopyTo(result, 0);
        return result;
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
