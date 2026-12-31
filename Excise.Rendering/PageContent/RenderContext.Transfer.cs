using Excise.Objects.Primitives;
using Excise.Rendering.Resources;
using SkiaSharp;

namespace Excise.Rendering.PageContent;

// ISO 32000-1 §10.4: a transfer function changes each colour component after its conversion to the device's
// colours, which are red, green and blue here.
internal partial class RenderContext
{
    /// <summary>What a transfer function makes of each red, green and blue value.</summary>
    private sealed record TransferTables(byte[] Red, byte[] Green, byte[] Blue)
    {
        internal SKColor Apply(SKColor color)
            => new(Red[color.Red], Green[color.Green], Blue[color.Blue], color.Alpha);
    }

    private readonly Dictionary<PdfObject, TransferTables?> _transferTables = new(ReferenceEqualityComparer.Instance);
    private (DerivedColor From, TransferTables Tables, DerivedColor To) _lastTransferred;

    private TransferTables? CurrentTransfer
    {
        get
        {
            if (_walker?.TransferFunction is not { } function)
                return null;
            if (!_transferTables.TryGetValue(function, out var tables))
                _transferTables[function] = tables = ReadTransfer(function);
            return tables;
        }
    }

    private DerivedColor Transferred(DerivedColor color)
    {
        if (CurrentTransfer is not { } tables)
            return color;
        var last = _lastTransferred;
        if (ReferenceEquals(last.From, color) && ReferenceEquals(last.Tables, tables))
            return last.To;
        // The inks and operands state the colour before the function, so neither may be drawn instead.
        var changed = color with { Color = tables.Apply(color.Color), Cmyk = null, Source = null };
        _lastTransferred = (color, tables, changed);
        return changed;
    }

    /// <summary>
    /// The picture as the transfer function changes it, or null when there is nothing to change. A stencil's
    /// colour is the fill's, which has been changed already.
    /// </summary>
    private SKBitmap? TransferredPicture(SKBitmap picture, bool isStencil)
    {
        if (isStencil || CurrentTransfer is not { } tables || picture.Copy(SKColorType.Rgba8888) is not { } copy)
            return null;

        var pixels = copy.GetPixelSpan();
        var isPremultiplied = copy.AlphaType == SKAlphaType.Premul;
        for (var y = 0; y < copy.Height; y++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var row = pixels.Slice(y * copy.RowBytes, copy.Width * 4);
            for (var x = 0; x < row.Length; x += 4)
            {
                var alpha = isPremultiplied ? row[x + 3] : (byte)255;
                if (alpha == 0)
                    continue;
                row[x] = Through(tables.Red, row[x], alpha);
                row[x + 1] = Through(tables.Green, row[x + 1], alpha);
                row[x + 2] = Through(tables.Blue, row[x + 2], alpha);
            }
        }
        return copy;

        static byte Through(byte[] table, byte value, byte alpha) => alpha == 255
            ? table[value]
            : (byte)((table[Math.Min(255, value * 255 / alpha)] * alpha + 127) / 255);
    }

    // One function serves every component; an array has one each for red, green, blue and gray.
    private TransferTables? ReadTransfer(PdfObject function)
    {
        if (function is not PdfArray { Count: >= 3 } functions)
            return function is PdfDictionary && Table(function) is { } all ? new(all, all, all) : null;
        var (red, green, blue) = (Table(functions[0]), Table(functions[1]), Table(functions[2]));
        return red == null || green == null || blue == null ? null : new(red, green, blue);
    }

    private byte[]? Table(PdfObject function)
    {
        var table = new byte[256];
        if (_page.Document.Resolve(function) is PdfName)
        {
            // Identity, or the Default of a screen, which is the same.
            for (var i = 0; i < table.Length; i++)
                table[i] = (byte)i;
            return table;
        }

        var prepared = PdfFunctions.Prepare(function, _page.Document);
        for (var i = 0; i < table.Length; i++)
        {
            if (prepared.Evaluate([i / 255.0]) is not { Length: >= 1 } result || double.IsNaN(result[0]))
                return null;
            table[i] = (byte)Math.Round(Math.Clamp(result[0], 0, 1) * 255);
        }
        return table;
    }
}
