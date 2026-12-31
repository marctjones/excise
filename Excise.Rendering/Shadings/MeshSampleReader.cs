using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Resources;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>
/// Reads the packed flags, points and colours of a mesh shading's stream (types 4 to 7), as its /Decode,
/// /ColorSpace and /Function say.
/// </summary>
internal sealed class MeshSampleReader
{
    private readonly PdfDocument _document;
    private readonly MeshBitReader _bits;
    private readonly PdfArray? _decode;
    private readonly PdfObject? _function;
    private readonly PdfColorSpace _colorSpace;
    private readonly int _bitsPerFlag;
    private readonly int _bitsPerCoordinate;
    private readonly int _bitsPerComponent;
    private readonly int _componentCount;

    internal MeshSampleReader(
        PdfStream stream, PdfDocument document, ShadingEntries entries, ShadingColorSpaces colorSpaces)
    {
        _document = document;
        _decode = entries.Array(stream, "Decode");
        _bitsPerCoordinate = stream.ResolveInt(document, "BitsPerCoordinate", 16);
        _bitsPerComponent = stream.ResolveInt(document, "BitsPerComponent", 8);
        _bitsPerFlag = stream.ResolveInt(document, "BitsPerFlag", 2);
        var function = stream.GetOptional("Function");
        _function = function != null ? document.Resolve(function) : null;
        _colorSpace = colorSpaces.Resolve(stream);
        _componentCount = CountComponents();
        _bits = new MeshBitReader(stream.DecodedDataOrEmpty);
    }

    /// <summary>The next vertex, or false when the data ends. Type 5 vertices have no flag.</summary>
    internal bool TryReadVertex(bool hasFlag, out MeshVertex vertex)
    {
        vertex = default;
        var size = (hasFlag ? _bitsPerFlag : 0) + (2 * _bitsPerCoordinate) + (_componentCount * _bitsPerComponent);
        if (_bits.RemainingBits < size)
            return false;

        try
        {
            var flag = hasFlag ? ReadFlag() : 0;
            var point = ReadPoint();
            vertex = new MeshVertex(flag, point, ReadColor());
            return true;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// The next patch as the stream holds it, or false when the data ends. A patch with a flag other than 0
    /// shares an edge with the one before it and leaves out that edge's points and colours.
    /// </summary>
    internal bool TryReadPatch(bool tensorPatch, out int flag, out List<SKPoint> points, out List<SKColor> colors)
    {
        flag = 0;
        points = [];
        colors = [];
        if (_bits.RemainingBits < _bitsPerFlag + (8 * _bitsPerCoordinate))
            return false;

        try
        {
            flag = ReadFlag();
            var pointCount = (tensorPatch ? 16 : 12) - (flag == 0 ? 0 : 4);
            for (var i = 0; i < pointCount; i++)
                points.Add(ReadPoint());

            var colorCount = flag == 0 ? 4 : 2;
            for (var i = 0; i < colorCount; i++)
                colors.Add(ReadColor());
            return true;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return false;
        }
    }

    private int ReadFlag() => (int)(_bits.Read(_bitsPerFlag) & 0x3);

    private SKPoint ReadPoint()
    {
        var x = ReadValue(_bitsPerCoordinate, 0);
        var y = ReadValue(_bitsPerCoordinate, 1);
        return new SKPoint((float)x, (float)y);
    }

    private SKColor ReadColor()
    {
        var components = new double[_componentCount];
        for (var i = 0; i < components.Length; i++)
            components[i] = ReadValue(_bitsPerComponent, 2 + i);

        if (_function != null)
            components = PdfFunctions.Evaluate(_function, components[0], _document) ?? [components[0]];
        return ShadingColorSpaces.ToColor(components, _colorSpace);
    }

    // /Decode holds a minimum and a maximum for x, for y and for each colour component, in that order.
    private double ReadValue(int bits, int decodePair)
    {
        var encoded = _bits.Read(bits);
        var (min, max) = _decode?.Count >= (2 * decodePair) + 2
            ? (_decode.NumberAt(2 * decodePair, _document), _decode.NumberAt((2 * decodePair) + 1, _document))
            : (0, 1);
        var denominator = Math.Pow(2, bits) - 1;
        return min + encoded * ((max - min) / denominator);
    }

    private int CountComponents()
    {
        if (_function != null)
            return 1;

        return _decode is { Count: > 4 }
            ? Math.Max(1, (_decode.Count - 4) / 2)
            : Math.Max(1, _colorSpace.Components);
    }

    private sealed class MeshBitReader
    {
        private readonly byte[] _data;
        private int _bitOffset;

        public MeshBitReader(byte[] data)
        {
            _data = data;
        }

        public int RemainingBits => (_data.Length * 8) - _bitOffset;

        public uint Read(int bitCount)
        {
            uint value = 0;
            for (var i = 0; i < bitCount; i++)
            {
                if (_bitOffset >= _data.Length * 8)
                    throw new InvalidOperationException("Mesh stream ended mid-field.");

                var b = _data[_bitOffset / 8];
                var shift = 7 - (_bitOffset % 8);
                value = (value << 1) | (uint)((b >> shift) & 1);
                _bitOffset++;
            }

            return value;
        }
    }
}
