using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Excise.TestSupport.Fonts;

/// <summary>Writes a small font that numbers its characters itself.</summary>
public static class CidKeyedCff
{
    /// <summary>
    /// A minimal, valid CID-keyed CFF (Adobe TN #5176): 3 glyphs —
    /// glyph 0 = .notdef (empty charstring), glyph 1 = 600x600 square at
    /// (100,100), glyph 2 = 300x900 tall rectangle at (100,50) — with a
    /// format-0 charset mapping glyph 1 → CID 7 and glyph 2 → CID 9.
    /// Top DICT carries /ROS (custom strings "Adobe"/"Identity"), FDArray
    /// with one Font DICT and a shared Private DICT, and FDSelect format 3.
    /// All DICT offsets use the 5-byte (0x1D) integer encoding so section
    /// sizes are computable before offsets are known.
    /// </summary>
    public static byte[] Build(
        int cidForGlyph1 = 7, int cidForGlyph2 = 9, bool halfSize = false)
    {
        // FontMatrix (12 7) [.0005 0 0 .0005 0 0]: 2000 units to the em instead of 1000.
        byte[] scale = { 0x1E, 0xA0, 0x00, 0x5F }, zero = { 0x8B };
        byte[] fontMatrix = halfSize ? Concat(scale, zero, zero, scale, zero, zero, new byte[] { 0x0C, 0x07 }) : [];

        // Charstrings (Type 2). Even-argument rmoveto → no leading width →
        // width = defaultWidthX (700) from the Private DICT.
        byte[] notdef = { 0x0E };                                     // endchar
        byte[] square =
        {
            0xEF, 0xEF, 0x15,       // 100 100 rmoveto
            0xF8, 0xEC, 0x06,       // 600 hlineto
            0xF8, 0xEC, 0x07,       // 600 vlineto
            0xFC, 0xEC, 0x06,       // -600 hlineto
            0x0E,                   // endchar (auto-close)
        };
        byte[] tallRect =
        {
            0xEF, 0xBD, 0x15,       // 100 50 rmoveto
            0xF7, 0xC0, 0x06,       // 300 hlineto
            0xFA, 0x18, 0x07,       // 900 vlineto
            0xFB, 0xC0, 0x06,       // -300 hlineto
            0x0E,                   // endchar
        };

        byte[] header = { 0x01, 0x00, 0x04, 0x04 };
        byte[] nameIndex = BuildIndex(Encoding.ASCII.GetBytes("TestCid"));
        byte[] stringIndex = BuildIndex(
            Encoding.ASCII.GetBytes("Adobe"),      // SID 391
            Encoding.ASCII.GetBytes("Identity"));  // SID 392
        byte[] gsubrIndex = { 0x00, 0x00 };        // empty INDEX

        // charset format 0: glyphs 1..n-1 as big-endian uint16 CIDs.
        byte[] charset =
        {
            0x00,
            (byte)(cidForGlyph1 >> 8), (byte)cidForGlyph1,
            (byte)(cidForGlyph2 >> 8), (byte)cidForGlyph2,
        };

        // FDSelect format 3: one range, all 3 glyphs → FD 0.
        byte[] fdSelect = { 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x03 };

        byte[] charStrings = BuildIndex(notdef, square, tallRect);

        // Private DICT: defaultWidthX 700 (op 20), nominalWidthX 700 (op 21).
        byte[] privateDict = Concat(Int5(700), new byte[] { 0x14 }, Int5(700), new byte[] { 0x15 });

        // Font DICT (inside FDArray): Private [size offset] (op 18).
        // 11 bytes with 5-byte ints; FDArray INDEX adds 5 bytes of framing.
        byte[] FontDict(int privOffset) =>
            Concat(fontMatrix, Int5(privateDict.Length), Int5(privOffset), new byte[] { 0x12 });
        int fdArrayLen = BuildIndex(FontDict(0)).Length;

        // Top DICT (fixed size — every operand is a 5-byte int):
        //   ROS(12 30), FontBBox(5), CIDCount(12 34),
        //   charset(15), CharStrings(17), FDArray(12 36), FDSelect(12 37)
        byte[] TopDict(int charsetOff, int charStringsOff, int fdArrayOff, int fdSelectOff) =>
            Concat(
                Int5(391), Int5(392), Int5(0), new byte[] { 0x0C, 0x1E },   // ROS
                Int5(0), Int5(0), Int5(1000), Int5(1000), new byte[] { 0x05 }, // FontBBox
                Int5(65535), new byte[] { 0x0C, 0x22 },                     // CIDCount
                Int5(charsetOff), new byte[] { 0x0F },                      // charset
                Int5(charStringsOff), new byte[] { 0x11 },                  // CharStrings
                Int5(fdArrayOff), new byte[] { 0x0C, 0x24 },                // FDArray
                Int5(fdSelectOff), new byte[] { 0x0C, 0x25 });              // FDSelect
        int topDictIndexLen = BuildIndex(TopDict(0, 0, 0, 0)).Length;

        // Layout: header, Name INDEX, Top DICT INDEX, String INDEX, GSubr
        // INDEX, charset, FDSelect, CharStrings INDEX, FDArray, Private DICT.
        int charsetOffset = header.Length + nameIndex.Length + topDictIndexLen
            + stringIndex.Length + gsubrIndex.Length;
        int fdSelectOffset = charsetOffset + charset.Length;
        int charStringsOffset = fdSelectOffset + fdSelect.Length;
        int fdArrayOffset = charStringsOffset + charStrings.Length;
        int privateOffset = fdArrayOffset + fdArrayLen;

        var topDictIndex = BuildIndex(
            TopDict(charsetOffset, charStringsOffset, fdArrayOffset, fdSelectOffset));
        var fdArray = BuildIndex(FontDict(privateOffset));

        return Concat(header, nameIndex, topDictIndex, stringIndex, gsubrIndex,
            charset, fdSelect, charStrings, fdArray, privateDict);
    }

    /// <summary>CFF INDEX with offSize 1 (fine for these tiny payloads).</summary>
    private static byte[] BuildIndex(params byte[][] items)
    {
        using var ms = new MemoryStream();
        ms.WriteByte((byte)(items.Length >> 8));
        ms.WriteByte((byte)items.Length);
        ms.WriteByte(0x01); // offSize
        int offset = 1;
        ms.WriteByte((byte)offset);
        foreach (var item in items)
        {
            offset += item.Length;
            ms.WriteByte((byte)offset);
        }
        foreach (var item in items)
            ms.Write(item, 0, item.Length);
        return ms.ToArray();
    }

    /// <summary>5-byte CFF DICT integer (0x1D + int32 big-endian).</summary>
    private static byte[] Int5(int v) => new byte[]
    {
        0x1D, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v,
    };

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        int pos = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, result, pos, part.Length);
            pos += part.Length;
        }
        return result;
    }
}
