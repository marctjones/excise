using Excise.Formats.DjVu.Coding;

namespace Excise.Formats.DjVu.Mask;

/// <summary>A shape on a page. Left and Top are the pixel column and row of its top left corner, from the top left of the page.</summary>
public readonly record struct PlacedShape(Bitmap Shape, int Left, int Top);

/// <summary>
/// A decoded JB2 chunk (appendix 2 of the DjVu 3 reference): a page's mask as shapes in their places, or, for a
/// shared dictionary, only a library of shapes.
/// </summary>
public sealed class ShapeImage
{
    private ShapeImage(int width, int height, IReadOnlyList<Bitmap> library, IReadOnlyList<PlacedShape> placed)
    {
        Width = width;
        Height = height;
        Library = library;
        Placed = placed;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The shapes that other shapes, here or on other pages, may refer to.</summary>
    internal IReadOnlyList<Bitmap> Library { get; }

    /// <summary>The shapes on the page in the order they are painted.</summary>
    public IReadOnlyList<PlacedShape> Placed { get; }

    /// <summary>The whole mask.</summary>
    public Bitmap Draw()
    {
        var mask = new Bitmap(Width, Height);
        foreach (var (shape, left, top) in Placed)
            mask.Place(shape, left, top);
        return mask;
    }

    /// <param name="data">The contents of an Sjbz or Djbz chunk.</param>
    /// <param name="shared">Gives the shared dictionary, or null when the page has none.</param>
    internal static ShapeImage Decode(ReadOnlyMemory<byte> data, Func<ShapeImage?> shared) => new Reader(data, shared).Read();

    private enum Record
    {
        Start = 0,
        NewShape = 1,
        NewShapeForLibrary = 2,
        NewShapeForPage = 3,
        RefinedShape = 4,
        RefinedShapeForLibrary = 5,
        RefinedShapeForPage = 6,
        Copy = 7,
        NonSymbol = 8,
        DictionaryOrReset = 9,
        Comment = 10,
        End = 11,
    }

    private sealed class Reader
    {
        private const int LargestNumber = 262142;
        private const int SmallestNumber = -262143;

        /// <summary>No page is near this wide, and sums of offsets stay well inside an int.</summary>
        private const int LargestPosition = 1 << 24;

        private readonly Func<ShapeImage?> _shared;
        private readonly ZpDecoder _zp;
        private readonly ShapeDecoder _shapes;

        // Table 7, in its order.
        private readonly NumberContext _record = new();
        private readonly NumberContext _imageSize = new();
        private readonly NumberContext _match = new();
        private readonly NumberContext _width = new();
        private readonly NumberContext _height = new();
        private readonly NumberContext _widthDifference = new();
        private readonly NumberContext _heightDifference = new();
        private readonly NumberContext _column = new();
        private readonly NumberContext _row = new();
        private readonly NumberContext _sameLineColumn = new();
        private readonly NumberContext _sameLineRow = new();
        private readonly NumberContext _newLineColumn = new();
        private readonly NumberContext _newLineRow = new();
        private readonly NumberContext _commentLength = new();
        private readonly NumberContext _commentByte = new();
        private readonly NumberContext _dictionarySize = new();
        private byte _refinementFlag;
        private byte _offsetType;

        private readonly List<Bitmap> _library = [];
        private readonly List<PlacedShape> _placed = [];
        private long _placedBytes;
        private int _pageWidth;
        private int _pageHeight;

        // The text line being laid out. Positions count from 1 at the bottom left, as in the reference.
        private int _lineLeft;
        private int _lineBottom;
        private int _previousRight;
        private readonly int[] _bottoms = new int[3];

        public Reader(ReadOnlyMemory<byte> data, Func<ShapeImage?> shared)
        {
            _shared = shared;
            _zp = new ZpDecoder(data);
            _shapes = new ShapeDecoder(_zp);
        }

        public ShapeImage Read()
        {
            var record = ReadRecord();
            if (record == Record.DictionaryOrReset)
            {
                LoadShared();
                record = ReadRecord();
            }
            if (record != Record.Start)
                throw Damaged();
            ReadStart();

            while (ReadRecord() is var next && next != Record.End)
            {
                if (_zp.RanOut)
                    throw Damaged();
                ReadShapeOrComment(next);
            }
            return new ShapeImage(_pageWidth, _pageHeight, _library, _placed);
        }

        private Record ReadRecord() => (Record)_record.Decode(_zp, 0, (int)Record.End);

        private void LoadShared()
        {
            var size = _dictionarySize.Decode(_zp, 0, LargestNumber);
            if (size == 0)
                return;
            var library = _shared()?.Library
                ?? throw new DjVuFormatException("The shared shapes that this DjVu page needs are missing.");
            if (library.Count < size)
                throw new DjVuFormatException("The shared shapes of this DjVu page are incomplete.");
            for (var i = 0; i < size; i++)
                _library.Add(library[i]);
        }

        private void ReadStart()
        {
            _pageWidth = _imageSize.Decode(_zp, 0, LargestNumber);
            _pageHeight = _imageSize.Decode(_zp, 0, LargestNumber);
            if ((long)_pageWidth * _pageHeight > DjVuLimits.MaskPixels)
                throw new DjVuFormatException("This DjVu page has too many pixels.");
            _zp.Decode(ref _refinementFlag);
            // The first shape is placed as if the page's top left pixel were the bottom of a line's first shape.
            _lineLeft = 0;
            _lineBottom = _pageHeight;
        }

        private void ReadShapeOrComment(Record record)
        {
            switch (record)
            {
                case Record.NewShape:
                case Record.NewShapeForLibrary:
                case Record.NewShapeForPage:
                    var width = _width.Decode(_zp, 0, LargestNumber);
                    var shape = _shapes.Decode(width, _height.Decode(_zp, 0, LargestNumber));
                    Use(shape, onPage: record != Record.NewShapeForLibrary, inLibrary: record != Record.NewShapeForPage);
                    break;
                case Record.RefinedShape:
                case Record.RefinedShapeForLibrary:
                case Record.RefinedShapeForPage:
                    Use(ReadRefined(), onPage: record != Record.RefinedShapeForLibrary,
                        inLibrary: record != Record.RefinedShapeForPage);
                    break;
                case Record.Copy:
                    Use(ReadMatch(), onPage: true, inLibrary: false);
                    break;
                case Record.NonSymbol:
                    ReadNonSymbol();
                    break;
                case Record.DictionaryOrReset:
                    ResetNumbers();
                    break;
                case Record.Comment:
                    for (var left = _commentLength.Decode(_zp, 0, LargestNumber); left > 0 && !_zp.RanOut; left--)
                        _commentByte.Decode(_zp, 0, 255);
                    break;
                default:
                    throw Damaged();
            }
        }

        private Bitmap ReadMatch()
        {
            if (_library.Count == 0)
                throw Damaged();
            return _library[_match.Decode(_zp, 0, _library.Count - 1)];
        }

        private Bitmap ReadRefined()
        {
            var match = ReadMatch();
            var width = match.Width + _widthDifference.Decode(_zp, SmallestNumber, LargestNumber);
            var height = match.Height + _heightDifference.Decode(_zp, SmallestNumber, LargestNumber);
            if (width is < 0 or > LargestNumber || height is < 0 or > LargestNumber)
                throw Damaged();
            return _shapes.Refine(match, width, height);
        }

        private void Use(Bitmap shape, bool onPage, bool inLibrary)
        {
            if (onPage)
                PlaceOnLine(shape);
            if (!inLibrary)
                return;
            if (_library.Count >= DjVuLimits.ShapesPerDictionary)
                throw new DjVuFormatException("This DjVu page has too many shapes.");
            _library.Add(shape.Trim());
        }

        private void PlaceOnLine(Bitmap shape)
        {
            int left, bottom;
            if (_zp.Decode(ref _offsetType) != 0)
            {
                left = _lineLeft + _newLineColumn.Decode(_zp, SmallestNumber, LargestNumber);
                var top = _lineBottom + _newLineRow.Decode(_zp, SmallestNumber, LargestNumber);
                bottom = top - shape.Height + 1;
                _lineLeft = left;
                _lineBottom = bottom;
                Array.Fill(_bottoms, bottom);
            }
            else
            {
                left = _previousRight + _sameLineColumn.Decode(_zp, SmallestNumber, LargestNumber);
                bottom = Median(_bottoms) + _sameLineRow.Decode(_zp, SmallestNumber, LargestNumber);
                (_bottoms[0], _bottoms[1], _bottoms[2]) = (_bottoms[1], _bottoms[2], bottom);
            }
            if (Math.Abs(left) > LargestPosition || Math.Abs(bottom) > LargestPosition)
                throw Damaged();
            _previousRight = left + shape.Width - 1;
            Place(shape, left, bottom + shape.Height - 1);
        }

        private void ReadNonSymbol()
        {
            var width = _width.Decode(_zp, 0, LargestNumber);
            var shape = _shapes.Decode(width, _height.Decode(_zp, 0, LargestNumber));
            var left = _column.Decode(_zp, 1, _pageWidth);
            Place(shape, left, _row.Decode(_zp, 1, _pageHeight));
        }

        /// <param name="shape">The shape to place.</param>
        /// <param name="left">Its left column, the page's first being 1.</param>
        /// <param name="top">Its top row, the page's lowest being 1.</param>
        private void Place(Bitmap shape, int left, int top)
        {
            _placedBytes += shape.Bits.Length;
            if (_placed.Count >= DjVuLimits.PlacedShapes || _placedBytes > DjVuLimits.PlacedBytes)
                throw new DjVuFormatException("This DjVu page has too many shapes.");
            _placed.Add(new PlacedShape(shape, left - 1, _pageHeight - top));
        }

        private void ResetNumbers()
        {
            foreach (var context in (ReadOnlySpan<NumberContext>)
                [
                    _record, _imageSize, _match, _width, _height, _widthDifference, _heightDifference, _column, _row,
                    _sameLineColumn, _sameLineRow, _newLineColumn, _newLineRow, _commentLength, _commentByte,
                    _dictionarySize,
                ])
            {
                context.Reset();
            }
        }

        private static int Median(int[] of) =>
            Math.Max(Math.Min(of[0], of[1]), Math.Min(Math.Max(of[0], of[1]), of[2]));

        private static DjVuFormatException Damaged() => new("The black and white layer of this DjVu page is damaged.");
    }
}
