using Excise.Core.Primitives;
using System;
using System.IO;

namespace Excise.Core.Signatures;

internal sealed class SignatureByteRangeValidationResult
{
    public bool IsValid { get; init; }
    public long[] ByteRange { get; init; } = Array.Empty<long>();
    public string Error { get; init; } = string.Empty;
    public bool CoversWholeDocument { get; init; }
}

internal static class SignatureByteRangeValidator
{
    /// <summary>Far above any real signature with its certificates; the gap is read into memory.</summary>
    private const long MaxGapLength = 64L << 20;

    /// <summary>How far before its value the <c>/Contents</c> key is looked for: the key and white space.</summary>
    private const int MaxNameDistance = 256;

    /// <summary>
    /// Reads only the unsigned gap and the bytes just before it, however large the file is. The stream
    /// stays the caller's.
    /// </summary>
    public static SignatureByteRangeValidationResult Validate(PdfArray byteRangeArray, Stream file)
    {
        if (!TryReadByteRange(byteRangeArray, out var byteRange, out var error) ||
            !TryValidateRanges(file.Length, byteRange, out error) ||
            !TryValidateContentsGap(file, byteRange, out error))
        {
            return new SignatureByteRangeValidationResult { Error = error };
        }

        return new SignatureByteRangeValidationResult
        {
            IsValid = true,
            ByteRange = byteRange,
            CoversWholeDocument = byteRange[0] == 0 &&
                                  byteRange[2] + byteRange[3] == file.Length
        };
    }

    private static bool TryReadByteRange(PdfArray byteRangeArray, out long[] byteRange, out string error)
    {
        byteRange = Array.Empty<long>();
        error = string.Empty;

        if (byteRangeArray.Count != 4)
        {
            error = "expected exactly four numbers";
            return false;
        }

        var values = new long[4];
        for (var i = 0; i < byteRangeArray.Count; i++)
        {
            if (!TryReadInteger(byteRangeArray[i], out values[i]))
            {
                error = $"entry {i} is not an integer";
                return false;
            }
        }

        byteRange = values;
        return true;
    }

    private static bool TryReadInteger(PdfObject value, out long integer)
    {
        switch (value)
        {
            case PdfInteger pdfInteger:
                integer = pdfInteger.Value;
                return true;
            case PdfReal pdfReal when Math.Abs(pdfReal.Value - Math.Round(pdfReal.Value)) < 0.0000001:
                integer = (long)Math.Round(pdfReal.Value);
                return true;
            default:
                integer = 0;
                return false;
        }
    }

    private static bool TryValidateRanges(long fileLength, long[] byteRange, out string error)
    {
        error = string.Empty;

        var start1 = byteRange[0];
        var length1 = byteRange[1];
        var start2 = byteRange[2];
        var length2 = byteRange[3];

        if (start1 < 0 || length1 < 0 || start2 < 0 || length2 < 0)
        {
            error = "offsets and lengths must be non-negative";
            return false;
        }

        if (start1 != 0)
        {
            error = "first range must start at byte 0";
            return false;
        }

        if (!RangeWithinFile(start1, length1, fileLength) ||
            !RangeWithinFile(start2, length2, fileLength))
        {
            error = "range extends beyond end of file";
            return false;
        }

        if (start1 + length1 > start2)
        {
            error = "ranges overlap";
            return false;
        }

        return true;

        static bool RangeWithinFile(long start, long length, long fileLength) =>
            start <= fileLength &&
            length <= fileLength - start;
    }

    /// <summary>
    /// The gap must be the signature's <c>/Contents</c> value and nothing else, or a byte beside it
    /// would be covered by nothing.
    /// </summary>
    private static bool TryValidateContentsGap(Stream file, long[] byteRange, out string error)
    {
        error = string.Empty;

        var gapStart = byteRange[0] + byteRange[1];
        var gapEnd = byteRange[2];
        if (gapEnd - gapStart > MaxGapLength)
        {
            error = "the unsigned ByteRange gap is too large to be a signature";
            return false;
        }

        var before = Read(file, Math.Max(0, gapStart - MaxNameDistance), gapStart);
        var gap = Read(file, gapStart, gapEnd);
        var nameEnd = before.Length;
        while (nameEnd > 0 && IsPdfWhiteSpace(before[nameEnd - 1]))
            nameEnd--;
        if (before.AsSpan(0, nameEnd).EndsWith("/Contents"u8)
            && gap.Length > 0
            && TryReadStringTokenEnd(gap, 0, out var tokenEnd)
            && tokenEnd == gap.Length)
        {
            return true;
        }

        error = "/Contents value does not exactly match the unsigned ByteRange gap";
        return false;
    }

    private static byte[] Read(Stream file, long start, long end)
    {
        var bytes = new byte[end - start];
        file.Position = start;
        file.ReadExactly(bytes);
        return bytes;
    }

    private static bool IsPdfWhiteSpace(byte value) =>
        value is 0x00 or 0x09 or 0x0A or 0x0C or 0x0D or 0x20;

    private static bool TryReadStringTokenEnd(byte[] fileBytes, int valueStart, out long valueEnd)
    {
        valueEnd = 0;
        if (fileBytes[valueStart] == (byte)'<' &&
            valueStart + 1 < fileBytes.Length &&
            fileBytes[valueStart + 1] != (byte)'<')
        {
            for (var i = valueStart + 1; i < fileBytes.Length; i++)
            {
                if (fileBytes[i] == (byte)'>')
                {
                    valueEnd = i + 1L;
                    return true;
                }
            }

            return false;
        }

        if (fileBytes[valueStart] != (byte)'(')
        {
            return false;
        }

        var depth = 1;
        var escaped = false;
        for (var i = valueStart + 1; i < fileBytes.Length; i++)
        {
            var value = fileBytes[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (value == (byte)'\\')
            {
                escaped = true;
                continue;
            }

            if (value == (byte)'(')
            {
                depth++;
            }
            else if (value == (byte)')')
            {
                depth--;
                if (depth == 0)
                {
                    valueEnd = i + 1L;
                    return true;
                }
            }
        }

        return false;
    }
}
