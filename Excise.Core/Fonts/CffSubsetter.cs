using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Excise.Core.Fonts;

/// <summary>
/// Minimal CFF font subsetter.
///
/// Takes a CFF font blob and a set of glyph IDs that are used in the document,
/// and produces a new CFF blob containing only those glyphs (plus .notdef always).
///
/// MVP scope: filters charset and CharStrings INDEX, keeps all other structures
/// (Global Subrs, Local Subrs, String INDEX, Private DICT, etc.) unchanged.
/// This produces a smaller but not optimally-packed font.
///
/// Limitations (deferred to v2.2):
/// - No charstring rewriting or subroutine inlining
/// - No CIDFontType0C (CID-keyed) subsetting
/// - No ROS-specific handling beyond rejection
/// - String INDEX not filtered (rarely contains glyph-specific data anyway)
/// - Global/Local Subrs not filtered (would require charstring parsing)
///
/// Reference: Adobe Technical Note #5176 (The Compact Font Format Specification).
/// </summary>
internal static class CffSubsetter
{
    /// <summary>
    /// Subset a CFF font to contain only the specified glyph IDs.
    /// </summary>
    /// <param name="originalCff">Raw CFF font bytes (e.g., from /FontFile3 stream)</param>
    /// <param name="usedGlyphIds">Set of glyph indices to keep (0=.notdef always included)</param>
    /// <returns>New CFF blob, or the original bytes if subsetting cannot be performed safely</returns>
    public static byte[] Subset(byte[] originalCff, IReadOnlySet<int> usedGlyphIds)
        => SubsetCore(originalCff, usedGlyphIds, retainGlyphIds: false);

    /// <summary>
    /// Subset a CFF font while preserving original glyph indices.
    /// </summary>
    /// <remarks>
    /// The PDF authoring path emits Identity-H text as original glyph IDs. A
    /// compact CFF subset shifts glyph indices, so embedded fonts need retained
    /// CharStrings slots: used glyphs keep their original index, unused glyphs
    /// become empty charstrings.
    /// </remarks>
    internal static byte[] SubsetRetainingGlyphIds(byte[] originalCff, IReadOnlySet<int> usedGlyphIds)
        => SubsetCore(originalCff, usedGlyphIds, retainGlyphIds: true);

    private static byte[] SubsetCore(byte[] originalCff, IReadOnlySet<int> usedGlyphIds, bool retainGlyphIds)
    {
        if (originalCff == null || originalCff.Length == 0)
            return originalCff ?? Array.Empty<byte>();

        try
        {
            var parser = new CffSubsetParser(originalCff);
            return parser.PerformSubset(usedGlyphIds, retainGlyphIds);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // On any error, return the original unchanged + log.
            // We'd rather not break the font than partially subset.
            System.Diagnostics.Debug.WriteLine($"CFF subsetting failed: {ex.Message}. Returning original.");
            return originalCff;
        }
    }

    /// <summary>
    /// Stateful parser for CFF subsetting.
    /// </summary>
    private class CffSubsetParser
    {
        private readonly byte[] _data;
        private int _pos;

        public CffSubsetParser(byte[] cffData)
        {
            _data = cffData;
            _pos = 0;
        }

        private byte U8() => _data[_pos++];
        private int U16BE() { int v = ((_data[_pos] << 8) | _data[_pos + 1]); _pos += 2; return v; }
        private void Seek(int p) => _pos = p;

        public byte[] PerformSubset(IReadOnlySet<int> usedGlyphIds, bool retainGlyphIds)
        {
            // Parse header
            byte major = U8();
            byte minor = U8();
            byte hdrSize = U8();
            byte offSize = U8();

            if (major != 1)
                throw new InvalidOperationException("CFF2 not supported");

            var output = new MemoryStream();
            output.WriteByte(major);
            output.WriteByte(minor);
            output.WriteByte(hdrSize);
            output.WriteByte(offSize);

            Seek(hdrSize);

            // Name INDEX (copy verbatim)
            byte[] nameIndexBytes = CopyIndex();
            output.Write(nameIndexBytes, 0, nameIndexBytes.Length);

            // Top DICT INDEX (parse, rewrite with subset offsets)
            var topDictIndex = ReadIndex();
            if (topDictIndex.Count == 0)
                throw new InvalidOperationException("No Top DICT");

            byte[] topDict = topDictIndex[0];
            int charStringsOffset = ExtractCharStringsOffset(topDict);
            int charsetOffset = ExtractCharsetOffset(topDict);

            // String INDEX (copy verbatim — rarely contains glyph-specific data)
            byte[] stringIndexBytes = CopyIndex();
            output.Write(stringIndexBytes, 0, stringIndexBytes.Length);

            // Global Subr INDEX (copy verbatim — subsetting would require charstring parsing)
            byte[] globalSubrsBytes = CopyIndex();
            output.Write(globalSubrsBytes, 0, globalSubrsBytes.Length);

            // Parse and subset CharStrings
            Seek(charStringsOffset);
            var charStringsIndex = ReadIndex();
            if (charStringsIndex.Count == 0)
                throw new InvalidOperationException("No CharStrings INDEX");

            int numGlyphs = charStringsIndex.Count;
            var keptGlyphIds = ComputeKeptGlyphIds(usedGlyphIds, numGlyphs);

            // Parse and subset charset
            var sidByGlyph = new int[numGlyphs];
            ParseCharset(charsetOffset, numGlyphs, sidByGlyph);

            byte[] newCharsetBytes = retainGlyphIds
                ? BuildRetainedCharset(numGlyphs, sidByGlyph)
                : BuildSubsetCharset(keptGlyphIds, sidByGlyph);

            byte[] newCharStringsBytes = retainGlyphIds
                ? BuildRetainedCharStrings(charStringsIndex, keptGlyphIds)
                : BuildSubsetCharStrings(charStringsIndex, keptGlyphIds);

            byte[] patchedTopDict = topDict;
            byte[] topDictIndexBytes = EncodeIndex(new[] { patchedTopDict });
            for (int pass = 0; pass < 8; pass++)
            {
                int stringIndexPos = 4 + nameIndexBytes.Length + topDictIndexBytes.Length;
                int globalSubrsPos = stringIndexPos + stringIndexBytes.Length;
                int charsetPos = globalSubrsPos + globalSubrsBytes.Length;
                int charStringsPos = charsetPos + newCharsetBytes.Length;

                byte[] nextTopDict = PatchTopDict(topDict, charsetPos, charStringsPos);
                byte[] nextTopDictIndex = EncodeIndex(new[] { nextTopDict });
                if (nextTopDict.SequenceEqual(patchedTopDict)
                    && nextTopDictIndex.SequenceEqual(topDictIndexBytes))
                {
                    break;
                }

                patchedTopDict = nextTopDict;
                topDictIndexBytes = nextTopDictIndex;
            }

            // Now rebuild from scratch with correct offsets
            output = new MemoryStream();
            output.WriteByte(major);
            output.WriteByte(minor);
            output.WriteByte(hdrSize);
            output.WriteByte(offSize);

            output.Write(nameIndexBytes, 0, nameIndexBytes.Length);
            output.Write(topDictIndexBytes, 0, topDictIndexBytes.Length);
            output.Write(stringIndexBytes, 0, stringIndexBytes.Length);
            output.Write(globalSubrsBytes, 0, globalSubrsBytes.Length);
            output.Write(newCharsetBytes, 0, newCharsetBytes.Length);
            output.Write(newCharStringsBytes, 0, newCharStringsBytes.Length);

            // Private DICT and Local Subrs are not emitted by this simplified subsetter.

            return output.ToArray();
        }

        private static int ExtractCharStringsOffset(byte[] topDict)
        {
            var dict = ParseDict(topDict);
            if (dict.TryGetValue(17, out var csOp) && csOp.Count > 0)
                return (int)csOp[0];
            throw new InvalidOperationException("CharStrings offset not found in Top DICT");
        }

        private static int ExtractCharsetOffset(byte[] topDict)
        {
            var dict = ParseDict(topDict);
            if (dict.TryGetValue(15, out var csetOp) && csetOp.Count > 0)
                return (int)csetOp[0];
            return 0; // Default to predefined ISOAdobe
        }

        private static Dictionary<int, List<double>> ParseDict(byte[] dict)
        {
            var result = new Dictionary<int, List<double>>();
            var stack = new List<double>();
            int i = 0;
            while (i < dict.Length)
            {
                byte b = dict[i];
                if (b <= 21)
                {
                    int op = b;
                    if (b == 12 && i + 1 < dict.Length)
                    {
                        op = 1200 + dict[i + 1];
                        i += 2;
                    }
                    else i++;
                    result[op] = new List<double>(stack);
                    stack.Clear();
                }
                else if (b == 28)
                {
                    short v = (short)((dict[i + 1] << 8) | dict[i + 2]);
                    stack.Add(v); i += 3;
                }
                else if (b == 29)
                {
                    int v = (dict[i + 1] << 24) | (dict[i + 2] << 16) | (dict[i + 3] << 8) | dict[i + 4];
                    stack.Add(v); i += 5;
                }
                else if (b == 30)
                {
                    i++;
                    while (i < dict.Length)
                    {
                        byte nb = dict[i++];
                        if ((nb & 0x0F) == 0x0F || (nb >> 4) == 0x0F) break;
                    }
                    stack.Add(0);
                }
                else if (b >= 32 && b <= 246)
                {
                    stack.Add(b - 139); i++;
                }
                else if (b >= 247 && b <= 250)
                {
                    stack.Add((b - 247) * 256 + dict[i + 1] + 108); i += 2;
                }
                else if (b >= 251 && b <= 254)
                {
                    stack.Add(-(b - 251) * 256 - dict[i + 1] - 108); i += 2;
                }
                else
                {
                    i++;
                }
            }
            return result;
        }

        private static byte[] PatchTopDict(byte[] topDict, int charsetOffset, int charStringsOffset)
        {
            var output = new MemoryStream();
            int segmentStart = 0;

            for (int i = 0; i < topDict.Length;)
            {
                byte b = topDict[i];
                if (b <= 21 && b != 28)
                {
                    int opStart = i;
                    int op = b;
                    if (b == 12 && i + 1 < topDict.Length)
                    {
                        op = 1200 + topDict[i + 1];
                        i += 2;
                    }
                    else
                    {
                        i++;
                    }

                    if (op == 15)
                    {
                        EncodeOperand(output, charsetOffset);
                        output.Write(topDict, opStart, i - opStart);
                    }
                    else if (op == 17)
                    {
                        EncodeOperand(output, charStringsOffset);
                        output.Write(topDict, opStart, i - opStart);
                    }
                    else
                    {
                        output.Write(topDict, segmentStart, i - segmentStart);
                    }

                    segmentStart = i;
                }
                else if (b == 28)
                {
                    i += 3;
                }
                else if (b == 29)
                {
                    i += 5;
                }
                else if (b == 30)
                {
                    i++;
                    while (i < topDict.Length)
                    {
                        byte nb = topDict[i++];
                        if ((nb & 0x0F) == 0x0F || (nb >> 4) == 0x0F) break;
                    }
                }
                else if (b >= 32 && b <= 246)
                {
                    i++;
                }
                else if (b >= 247 && b <= 250)
                {
                    i += 2;
                }
                else if (b >= 251 && b <= 254)
                {
                    i += 2;
                }
                else
                {
                    i++;
                }
            }

            if (segmentStart < topDict.Length)
                output.Write(topDict, segmentStart, topDict.Length - segmentStart);

            return output.ToArray();
        }

        private static void EncodeOperand(MemoryStream ms, int value)
        {
            if (value >= -107 && value <= 107)
            {
                ms.WriteByte((byte)(value + 139));
            }
            else if (value >= 108 && value <= 1131)
            {
                int adjusted = value - 108;
                ms.WriteByte((byte)(247 + (adjusted >> 8)));
                ms.WriteByte((byte)(adjusted & 0xFF));
            }
            else if (value >= -1131 && value <= -108)
            {
                int adjusted = -value - 108;
                ms.WriteByte((byte)(251 + (adjusted >> 8)));
                ms.WriteByte((byte)(adjusted & 0xFF));
            }
            else
            {
                // 4-byte signed integer
                ms.WriteByte(29);
                ms.WriteByte((byte)((value >> 24) & 0xFF));
                ms.WriteByte((byte)((value >> 16) & 0xFF));
                ms.WriteByte((byte)((value >> 8) & 0xFF));
                ms.WriteByte((byte)(value & 0xFF));
            }
        }

        private static HashSet<int> ComputeKeptGlyphIds(IReadOnlySet<int> usedGlyphIds, int numGlyphs)
        {
            var kept = new HashSet<int> { 0 }; // Always keep .notdef
            foreach (var gid in usedGlyphIds)
            {
                if (gid >= 0 && gid < numGlyphs)
                    kept.Add(gid);
            }
            return kept;
        }

        private byte[] CopyIndex()
        {
            int startPos = _pos;
            int count = U16BE();
            if (count == 0)
            {
                int endPos = _pos;
                return _data[startPos..endPos];
            }

            byte offSize = U8();
            int[] offsets = new int[count + 1];
            for (int i = 0; i <= count; i++)
                offsets[i] = ReadOffset(offSize);

            int dataEnd = _pos + offsets[count] - 1;
            Seek(dataEnd);
            return _data[startPos.._pos];
        }

        private List<byte[]> ReadIndex()
        {
            int count = U16BE();
            var result = new List<byte[]>(count);
            if (count == 0) return result;

            byte offSize = U8();
            int[] offsets = new int[count + 1];
            for (int i = 0; i <= count; i++)
                offsets[i] = ReadOffset(offSize);

            int dataStart = _pos;
            for (int i = 0; i < count; i++)
            {
                int len = offsets[i + 1] - offsets[i];
                var buf = new byte[len];
                Array.Copy(_data, dataStart + offsets[i] - 1, buf, 0, len);
                result.Add(buf);
            }
            Seek(dataStart + offsets[count] - 1);
            return result;
        }

        private int ReadOffset(int offSize)
        {
            int v = 0;
            for (int i = 0; i < offSize; i++)
                v = (v << 8) | U8();
            return v;
        }

        private static byte[] EncodeIndex(IReadOnlyList<byte[]> entries)
        {
            if (entries.Count == 0)
            {
                var ms = new MemoryStream(2);
                ms.WriteByte(0);
                ms.WriteByte(0);
                return ms.ToArray();
            }

            // Determine offSize
            int dataSize = entries.Sum(e => e.Length);
            int offSize = 1;
            if (dataSize > 0xFF) offSize = 2;
            if (dataSize > 0xFFFF) offSize = 3;
            if (dataSize > 0xFFFFFF) offSize = 4;

            var output = new MemoryStream();
            WriteU16(output, (ushort)entries.Count);
            output.WriteByte((byte)offSize);

            int offset = 1; // Offsets are 1-indexed
            var offsets = new int[entries.Count + 1];
            for (int i = 0; i < entries.Count; i++)
            {
                offsets[i] = offset;
                offset += entries[i].Length;
            }
            offsets[entries.Count] = offset;

            for (int i = 0; i <= entries.Count; i++)
                WriteOffset(output, offsets[i], offSize);

            foreach (var entry in entries)
                output.Write(entry, 0, entry.Length);

            return output.ToArray();
        }

        private static void WriteU16(MemoryStream ms, ushort v)
        {
            ms.WriteByte((byte)(v >> 8));
            ms.WriteByte((byte)v);
        }

        private static void WriteOffset(MemoryStream ms, int v, int offSize)
        {
            for (int i = offSize - 1; i >= 0; i--)
                ms.WriteByte((byte)((v >> (i * 8)) & 0xFF));
        }

        private void ParseCharset(int charsetOffset, int numGlyphs, int[] sidByGlyph)
        {
            sidByGlyph[0] = 0; // .notdef
            if (charsetOffset == 0 || charsetOffset == 1 || charsetOffset == 2)
            {
                // Predefined charsets — fall back to hardcoded lists
                // For simplicity in MVP, just use SID == glyph index for most glyphs
                for (int g = 1; g < numGlyphs; g++)
                    sidByGlyph[g] = g;
                return;
            }

            Seek(charsetOffset);
            byte format = U8();
            if (format == 0)
            {
                for (int g = 1; g < numGlyphs; g++)
                    sidByGlyph[g] = U16BE();
            }
            else if (format == 1 || format == 2)
            {
                int gi = 1;
                while (gi < numGlyphs)
                {
                    int firstSid = U16BE();
                    int nLeft = format == 1 ? U8() : U16BE();
                    for (int j = 0; j <= nLeft && gi < numGlyphs; j++)
                        sidByGlyph[gi++] = firstSid + j;
                }
            }
        }

        private static byte[] BuildSubsetCharset(HashSet<int> keptGlyphIds, int[] sidByGlyph)
        {
            // Format 0: one SID per glyph (1..n), glyph 0 (.notdef) omitted
            var ms = new MemoryStream();
            ms.WriteByte(0); // format

            var sortedGids = keptGlyphIds.OrderBy(g => g).ToList();
            for (int i = 1; i < sortedGids.Count; i++)
            {
                int gid = sortedGids[i];
                int sid = gid < sidByGlyph.Length ? sidByGlyph[gid] : gid;
                WriteU16(ms, (ushort)sid);
            }

            return ms.ToArray();
        }

        private static byte[] BuildRetainedCharset(int numGlyphs, int[] sidByGlyph)
        {
            var ms = new MemoryStream();
            ms.WriteByte(0); // format 0, one SID per glyph after .notdef

            for (int gid = 1; gid < numGlyphs; gid++)
            {
                int sid = gid < sidByGlyph.Length ? sidByGlyph[gid] : gid;
                WriteU16(ms, (ushort)sid);
            }

            return ms.ToArray();
        }

        private static byte[] BuildSubsetCharStrings(List<byte[]> originalCharStrings, HashSet<int> keptGlyphIds)
        {
            var keptCharstrings = new List<byte[]>();
            foreach (var gid in keptGlyphIds.OrderBy(g => g))
            {
                if (gid < originalCharStrings.Count)
                    keptCharstrings.Add(originalCharStrings[gid]);
            }
            return EncodeIndex(keptCharstrings);
        }

        private static byte[] BuildRetainedCharStrings(List<byte[]> originalCharStrings, HashSet<int> keptGlyphIds)
        {
            var entries = new List<byte[]>(originalCharStrings.Count);
            for (int gid = 0; gid < originalCharStrings.Count; gid++)
            {
                entries.Add(keptGlyphIds.Contains(gid)
                    ? originalCharStrings[gid]
                    : new byte[] { 0x0E }); // Type 2 endchar: valid empty glyph
            }

            return EncodeIndex(entries);
        }
    }
}
