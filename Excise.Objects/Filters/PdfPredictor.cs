using System.Numerics;
using System.Runtime.CompilerServices;
using Excise.Objects.Primitives;

namespace Excise.Objects.Filters;

internal static class PdfPredictor
{
    /// <param name="filterName">The filter whose /DecodeParms these are, for the refusal message.</param>
    public static byte[] ApplyIfNeeded(byte[] data, PdfDictionary? parms, string filterName = "FlateDecode")
    {
        if (parms == null || !parms.ContainsKey("Predictor"))
            return data;

        var geometry = ReadGeometry(parms, out var refusal);
        if (refusal != null)
            throw new PdfFilterDecodeException(filterName, PdfFilterDecodeFailureKind.CorruptInput, refusal);
        if (geometry is not { } g)
            return data;

        // #2104: the row buffers are sized from /Columns, which is untrusted.
        // The width is computed in long and refused past the decode ceiling
        // before anything is allocated.
        StreamDecodeLimits.ThrowIfExceeded(g.RowBytes, StreamDecodeLimits.MaxDecompressedBytes);
        // Below the ceiling the width fits an int (512 MiB < int.MaxValue).
        var rowBytes = (int)g.RowBytes;
        return g.Kind == PredictorKind.Png
            ? ApplyPngPredictor(data, rowBytes, g.BytesPerPixel)
            : ApplyTiffPredictor(data, rowBytes, g.Colors, g.BitsPerComponent, g.SamplesPerRow);
    }

    private enum PredictorKind { Png, Tiff }

    private readonly record struct Geometry(
        PredictorKind Kind, int Colors, int BitsPerComponent, long SamplesPerRow, long RowBytes, int BytesPerPixel);

    /// <summary>
    /// The predictor's row geometry, read as MuPDF reads it (<c>fz_open_predict</c>,
    /// #2186): <c>/Columns</c> and <c>/Colors</c> below 1 become 1 and
    /// <c>/BitsPerComponent</c> below 1 becomes 8; any other depth than 1, 2, 4, 8
    /// or 16 (ISO 32000-2 Table 8) is refused through <paramref name="refusal"/>.
    /// Null, with no refusal, when the predictor is none, 1 or an unknown value:
    /// the data passes through unchanged, as MuPDF passes it ("invalid predictor").
    /// </summary>
    private static Geometry? ReadGeometry(PdfDictionary parms, out string? refusal)
    {
        refusal = null;
        int predictor = parms.GetDirectInt("Predictor", 1);
        PredictorKind kind;
        if (predictor == 2)
            kind = PredictorKind.Tiff;
        else if (predictor is >= 10 and <= 15)
            kind = PredictorKind.Png;
        else
            return null;

        int colors = Math.Max(1, parms.GetDirectInt("Colors", 1));
        int bitsPerComponent = parms.GetDirectInt("BitsPerComponent", 8);
        if (bitsPerComponent < 1)
            bitsPerComponent = 8;
        int columns = Math.Max(1, parms.GetDirectInt("Columns", 1));
        if (bitsPerComponent is not (1 or 2 or 4 or 8 or 16))
        {
            refusal = $"/DecodeParms /BitsPerComponent {bitsPerComponent} is not 1, 2, 4, 8 or 16, " +
                      $"so /Predictor {predictor} cannot be undone";
            return null;
        }

        long samplesPerRow = (long)colors * columns;
        long rowBytes = (samplesPerRow * bitsPerComponent + 7) / 8;
        int bytesPerPixel = (int)Math.Min(int.MaxValue, ((long)colors * bitsPerComponent + 7) / 8);
        return new Geometry(kind, colors, bitsPerComponent, samplesPerRow, rowBytes, bytesPerPixel);
    }

    /// <summary>
    /// PNG predictors over whole rows of <c>rowBytes + 1</c> bytes, then a short
    /// last row if the data ends inside one. The short row is unfiltered over the
    /// bytes that are there, as MuPDF's <c>next_predict</c> and Poppler do; it
    /// used to be dropped, and a /Columns wider than the whole stream decoded to
    /// nothing at all (#2186).
    /// </summary>
    private static byte[] ApplyPngPredictor(byte[] data, int rowBytes, int bytesPerPixel)
    {
        int rowStride = rowBytes + 1;
        int fullRows = data.Length / rowStride;
        int tailBytes = Math.Max(0, data.Length - fullRows * rowStride - 1);
        var output = new byte[fullRows * rowBytes + tailBytes];
        // No row is wider than the data, so no buffer is sized from /Columns alone (#2104).
        var prevRow = new byte[Math.Min(rowBytes, Math.Max(0, data.Length - 1))];

        int rows = fullRows + (tailBytes > 0 ? 1 : 0);
        for (int row = 0; row < rows; row++)
        {
            int srcOffset = row * rowStride;
            int length = row < fullRows ? rowBytes : tailBytes;
            var currentRow = output.AsSpan(row * rowBytes, length);
            UnfilterPngRow(data[srcOffset], data.AsSpan(srcOffset + 1, length), currentRow, prevRow.AsSpan(0, length), bytesPerPixel);
            currentRow.CopyTo(prevRow);
        }

        return output;
    }

    /// <summary>
    /// One PNG-predicted row (ISO 32000-2 §7.4.4.4, PNG filter types 0-4; any other
    /// filter byte passes the row through raw). Shared by the array path and
    /// <see cref="PredictorDecodeStream"/> so both run the same arithmetic (#1677).
    /// <paramref name="current"/> must not overlap <paramref name="raw"/> or <paramref name="prev"/>.
    /// AggressiveOptimization: the stream path calls this once per row, thousands of short
    /// calls, which under tiered JIT would run at tier 0 for most of a page render.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void UnfilterPngRow(int filter, ReadOnlySpan<byte> raw, Span<byte> current, ReadOnlySpan<byte> prev, int bytesPerPixel)
    {
        // The first pixel has nothing to its left.
        int first = Math.Min(bytesPerPixel, raw.Length);
        current = current[..raw.Length];
        prev = prev[..raw.Length];
        switch (filter)
        {
            case 1:
                raw[..first].CopyTo(current);
                for (int i = first; i < raw.Length; i++)
                    current[i] = (byte)(raw[i] + current[i - bytesPerPixel]);
                break;
            case 2:
                {
                    int i = 0;
                    for (; i <= raw.Length - Vector<byte>.Count; i += Vector<byte>.Count)
                        (new Vector<byte>(raw[i..]) + new Vector<byte>(prev[i..])).CopyTo(current[i..]);
                    for (; i < raw.Length; i++)
                        current[i] = (byte)(raw[i] + prev[i]);
                    break;
                }
            case 3:
                for (int i = 0; i < first; i++)
                    current[i] = (byte)(raw[i] + prev[i] / 2);
                for (int i = first; i < raw.Length; i++)
                    current[i] = (byte)(raw[i] + (current[i - bytesPerPixel] + prev[i]) / 2);
                break;
            case 4:
                for (int i = 0; i < first; i++)
                    current[i] = (byte)(raw[i] + prev[i]);
                for (int i = first; i < raw.Length; i++)
                    current[i] = (byte)(raw[i] + PaethPredictor(current[i - bytesPerPixel], prev[i], prev[i - bytesPerPixel]));
                break;
            default:
                raw.CopyTo(current);
                break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte PaethPredictor(byte a, byte b, byte c)
    {
        int pa = Math.Abs(b - c);
        int pb = Math.Abs(a - c);
        int pc = Math.Abs(a + b - 2 * c);

        // Which one is nearest can't be foreseen, so there is no branch on it.
        int nearest = pb <= pc ? b : c;
        return (byte)(pa <= Math.Min(pb, pc) ? a : nearest);
    }

    /// <summary>
    /// TIFF predictor 2 at every depth MuPDF undoes, row by row; a short last row
    /// is undone over the samples it holds (#2186: it used to be zeroed at 8 bpc,
    /// and 1, 2 and 4 bpc passed through raw).
    /// </summary>
    private static byte[] ApplyTiffPredictor(byte[] data, int rowBytes, int colors, int bitsPerComponent, long samplesPerRow)
    {
        var output = (byte[])data.Clone();
        for (long start = 0; start < data.Length; start += rowBytes)
        {
            int length = (int)Math.Min(rowBytes, data.Length - start);
            UnfilterTiffRow(output.AsSpan((int)start, length), colors, bitsPerComponent, samplesPerRow);
        }

        return output;
    }

    /// <summary>
    /// One TIFF-predicted row, in place: each sample adds the same component of the
    /// pixel to its left, modulo 2^bpc. <paramref name="row"/> may be shorter than a
    /// whole row; only the samples it holds are undone, and at 16 bpc a trailing
    /// high byte without its low byte is undone as if the low byte were 0. Padding
    /// bits past the row's last sample are left as they are.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UnfilterTiffRow(Span<byte> row, int colors, int bitsPerComponent, long samplesPerRow)
    {
        switch (bitsPerComponent)
        {
            case 8:
                for (int i = colors; i < row.Length; i++)
                    row[i] = (byte)(row[i] + row[i - colors]);
                break;

            case 16:
                {
                    int samples = row.Length / 2;
                    for (int s = colors; s < samples; s++)
                    {
                        int idx = s * 2;
                        int prevIdx = (s - colors) * 2;
                        int value = (((row[idx] << 8) | row[idx + 1]) + ((row[prevIdx] << 8) | row[prevIdx + 1])) & 0xFFFF;
                        row[idx] = (byte)(value >> 8);
                        row[idx + 1] = (byte)value;
                    }

                    if ((row.Length & 1) != 0 && samples >= colors)
                    {
                        int idx = samples * 2;
                        int prevIdx = (samples - colors) * 2;
                        int value = (row[idx] << 8) + ((row[prevIdx] << 8) | row[prevIdx + 1]);
                        row[idx] = (byte)(value >> 8);
                    }

                    break;
                }

            default: // 1, 2, 4: ReadGeometry admits no other depth
                {
                    int mask = (1 << bitsPerComponent) - 1;
                    long samples = Math.Min(samplesPerRow, row.Length * 8L / bitsPerComponent);
                    for (long s = colors; s < samples; s++)
                    {
                        int value = (GetSample(row, s, bitsPerComponent) + GetSample(row, s - colors, bitsPerComponent)) & mask;
                        PutSample(row, s, bitsPerComponent, value);
                    }

                    break;
                }
        }
    }

    private static int GetSample(ReadOnlySpan<byte> row, long sample, int bitsPerComponent)
    {
        long bit = sample * bitsPerComponent;
        int shift = 8 - bitsPerComponent - (int)(bit & 7);
        return (row[(int)(bit >> 3)] >> shift) & ((1 << bitsPerComponent) - 1);
    }

    private static void PutSample(Span<byte> row, long sample, int bitsPerComponent, int value)
    {
        long bit = sample * bitsPerComponent;
        int shift = 8 - bitsPerComponent - (int)(bit & 7);
        int index = (int)(bit >> 3);
        int mask = ((1 << bitsPerComponent) - 1) << shift;
        row[index] = (byte)((row[index] & ~mask) | (value << shift));
    }

    /// <summary>
    /// #1677: a forward-only view of <paramref name="inflated"/> with the predictor in
    /// <paramref name="parms"/> undone row by row, so a reader that wants a few rows
    /// of a large predicted image never holds the whole unfiltered array — only the
    /// previous row, which is all PNG Up/Average/Paeth need. Emits exactly the bytes
    /// <see cref="ApplyIfNeeded"/> would, short last row included (#2186).
    /// Returns <paramref name="inflated"/> itself when the predictor is a no-op there
    /// (none, 1, an unknown value), and null when the parameters are ones this view
    /// does not take on (a depth <see cref="ApplyIfNeeded"/> refuses, or a row wider
    /// than <see cref="MaxStreamRowBytes"/>) — the caller then uses the array path.
    /// </summary>
    internal static Stream? TryOpenDecodeStream(Stream inflated, PdfDictionary? parms)
    {
        if (parms == null || !parms.ContainsKey("Predictor"))
            return inflated;

        var geometry = ReadGeometry(parms, out var refusal);
        if (refusal != null)
            return null;
        if (geometry is not { } g)
            return inflated;
        if (g.RowBytes > MaxStreamRowBytes)
            return null;

        return new PredictorDecodeStream(inflated, g.Kind, g.Colors, g.BitsPerComponent, g.SamplesPerRow,
            (int)g.RowBytes, g.BytesPerPixel);
    }

    /// <summary>A predictor row wider than this is left to the array path (a hostile /Columns).</summary>
    private const int MaxStreamRowBytes = 64 * 1024 * 1024;

    private sealed class PredictorDecodeStream : ReadOnceStream
    {
        private readonly Stream _inner;
        private readonly PredictorKind _kind;
        private readonly int _colors;
        private readonly int _bitsPerComponent;
        private readonly long _samplesPerRow;
        private readonly int _bytesPerPixel;
        private readonly byte[] _encodedRow;
        private byte[] _row;
        private byte[] _prevRow;
        private int _rowLength;
        private int _rowPosition;
        private bool _innerEnded;

        public PredictorDecodeStream(Stream inner, PredictorKind kind, int colors, int bitsPerComponent,
            long samplesPerRow, int rowBytes, int bytesPerPixel)
        {
            _inner = inner;
            _kind = kind;
            _colors = colors;
            _bitsPerComponent = bitsPerComponent;
            _samplesPerRow = samplesPerRow;
            _bytesPerPixel = bytesPerPixel;
            _encodedRow = new byte[kind == PredictorKind.Png ? rowBytes + 1 : rowBytes];
            _row = new byte[rowBytes];
            _prevRow = kind == PredictorKind.Png ? new byte[rowBytes] : Array.Empty<byte>();
        }


        public override int Read(Span<byte> buffer)
        {
            int written = 0;
            while (written < buffer.Length)
            {
                if (_rowPosition >= _rowLength && !NextRow())
                    break;

                int n = Math.Min(buffer.Length - written, _rowLength - _rowPosition);
                _row.AsSpan(_rowPosition, n).CopyTo(buffer.Slice(written));
                _rowPosition += n;
                written += n;
            }

            return written;
        }

        /// <summary>
        /// Decodes the next row, or the short last row the data ends inside
        /// (as <see cref="ApplyIfNeeded"/> does, #2186); false once nothing is left.
        /// </summary>
        private bool NextRow()
        {
            if (_innerEnded)
                return false;

            int got = Fill(_encodedRow);
            if (got < _encodedRow.Length)
                _innerEnded = true;

            int length;
            if (_kind == PredictorKind.Png)
            {
                length = got - 1;
                if (length <= 0)
                    return false;
                (_prevRow, _row) = (_row, _prevRow);
                UnfilterPngRow(_encodedRow[0], _encodedRow.AsSpan(1, length), _row.AsSpan(0, length),
                    _prevRow.AsSpan(0, length), _bytesPerPixel);
            }
            else
            {
                length = got;
                if (length <= 0)
                    return false;
                _encodedRow.AsSpan(0, length).CopyTo(_row);
                UnfilterTiffRow(_row.AsSpan(0, length), _colors, _bitsPerComponent, _samplesPerRow);
            }

            _rowLength = length;
            _rowPosition = 0;
            return true;
        }

        private int Fill(byte[] buffer)
        {
            int filled = 0;
            while (filled < buffer.Length)
            {
                int read = _inner.Read(buffer, filled, buffer.Length - filled);
                if (read <= 0)
                    break;
                filled += read;
            }

            return filled;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }

    }
}
