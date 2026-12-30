using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>A rectangle of pixels, the top row first. The right and bottom edges are outside.</summary>
internal readonly record struct PixelArea(int Left, int Top, int Right, int Bottom)
{
    public PixelArea Moved((int X, int Y) by) => new(Left + by.X, Top + by.Y, Right + by.X, Bottom + by.Y);

    /// <summary>Without the upper and lower quarter, where a word leaves the box that covers its letters.</summary>
    public PixelArea MiddleOfHeight() => this with { Top = Top + (Bottom - Top) / 4, Bottom = Bottom - (Bottom - Top) / 4 };

    public PixelArea MiddleOfWidth() => this with { Left = Left + (Right - Left) / 4, Right = Right - (Right - Left) / 4 };
}

/// <summary>The dark parts of a page's picture: which of them are solid areas, and which are ink such as letters.</summary>
internal sealed class ScanPixels
{
    /// <summary>From this gray on a pixel is not dark: 0.45 of white, as for a drawn box.</summary>
    private const byte NotDark = 115;

    /// <summary>Points. How far the searchable text may lie beside its picture.</summary>
    private const double Reach = 8;

    /// <summary>The text is moved only where that puts this much more ink under its words.</summary>
    private const double ClearlyMoreInk = 1.1;

    /// <summary>Fewer words than this don't tell where the text belongs.</summary>
    private const int EnoughWords = 20;

    private readonly ScanPicture _picture;
    private readonly int _width;
    private readonly int _height;
    private readonly bool[] _solid;
    private readonly PixelSums _solidSums;
    private readonly PixelSums _inkSums;
    private readonly Dictionary<int, PdfRectangle> _areas = [];
    private readonly int[] _areaOf; // 0: not yet known

    public ScanPixels(ScanPicture picture, double solidSide, double solidShare)
    {
        _picture = picture;
        (_width, _height) = (picture.Width, picture.Height);
        var dark = Array.ConvertAll(picture.Gray, gray => gray < NotDark);
        _solid = SolidAreas(new PixelSums(dark, _width, _height), Math.Max(3, (int)Math.Round(solidSide * picture.PixelsPerUnit)), solidShare);
        HasSolidArea = Array.IndexOf(_solid, true) >= 0;
        if (!HasSolidArea)
        {
            _solidSums = _inkSums = new PixelSums([], 0, 0);
            _areaOf = [];
            return;
        }
        _solidSums = new PixelSums(_solid, _width, _height);
        // The ragged edge of a box is no ink either.
        for (var i = 0; i < dark.Length; i++)
            dark[i] = dark[i] && _solidSums.In(new(i % _width - 2, i / _width - 2, i % _width + 3, i / _width + 3)) == 0;
        _inkSums = new PixelSums(dark, _width, _height);
        _areaOf = new int[_solid.Length];
    }

    public bool HasSolidArea { get; }

    /// <summary>Every pixel of every square of the given side that is dark enough.</summary>
    private bool[] SolidAreas(PixelSums dark, int side, double share)
    {
        var solid = new bool[_width * _height];
        var enough = (int)Math.Ceiling(side * side * share);
        for (var y = 0; y + side <= _height; y++)
        {
            var filledTo = 0;
            for (var x = 0; x + side <= _width; x++)
            {
                if (dark.In(new(x, y, x + side, y + side)) < enough)
                    continue;
                var from = Math.Max(x, filledTo);
                filledTo = x + side;
                for (var row = y; row < y + side; row++)
                    solid.AsSpan(row * _width + from, filledTo - from).Fill(true);
            }
        }
        return solid;
    }

    /// <summary>The pixels of a place on the page.</summary>
    public PixelArea At(PdfRectangle place)
    {
        return new(X(place.Left), Y(place.Top), X(place.Right), Y(place.Bottom));

        int X(double x) => (int)Math.Round((x - _picture.Area.Left) * _picture.PixelsPerUnit);
        int Y(double y) => (int)Math.Round((_picture.Area.Top - y) * _picture.PixelsPerUnit);
    }

    /// <summary>
    /// How far all the words have to move to lie on the letters of the picture. The solid areas don't count as
    /// letters: they would pull the text towards them.
    /// </summary>
    public (int X, int Y) ShiftOf(IReadOnlyList<ScanWord> words)
    {
        if (words.Count < EnoughWords)
            return default;
        var areas = words.Select(word => At(word.Area)).ToList();
        var reach = (int)Math.Round(Reach * _picture.PixelsPerUnit);
        (int X, int Y) best = default;
        var most = InkUnder(areas, best) * ClearlyMoreInk;
        for (var y = -reach; y <= reach; y++)
            for (var x = -reach; x <= reach; x++)
            {
                var ink = InkUnder(areas, (x, y));
                if (ink > most)
                    (most, best) = (ink, (x, y));
            }
        return best;
    }

    /// <summary>The ink of the letters under all the words. More than half dark is a photo or a colored band.</summary>
    private double InkUnder(List<PixelArea> words, (int X, int Y) shift)
    {
        double sum = 0;
        foreach (var word in words)
        {
            var ink = _inkSums.In(word.Moved(shift));
            if (ink * 2 < (word.Right - word.Left) * (word.Bottom - word.Top))
                sum += ink;
        }
        return sum;
    }

    /// <summary>How much of a place is part of a solid dark area, from 0 to 1.</summary>
    public double SolidShareOf(PixelArea area)
    {
        var size = (area.Right - area.Left) * (area.Bottom - area.Top);
        return size <= 0 ? 0 : _solidSums.In(area) / (double)size;
    }

    /// <summary>How many shades of gray the lightest tenth of a place is away from its middle, within the solid area.</summary>
    public int ShadesIn(PixelArea area)
    {
        var grays = new List<byte>();
        for (var y = Math.Max(area.Top, 0); y < Math.Min(area.Bottom, _height); y++)
        {
            int left = Math.Max(area.Left, 0), right = Math.Min(area.Right, _width) - 1;
            while (left < right && !_solid[y * _width + left])
                left++;
            while (right > left && !_solid[y * _width + right])
                right--;
            for (var x = left; x <= right; x++)
                grays.Add(_picture.Gray[y * _width + x]);
        }
        if (grays.Count == 0)
            return 255;
        grays.Sort();
        return grays[grays.Count * 9 / 10] - grays[grays.Count / 2];
    }

    /// <summary>The whole solid area that a place touches, on the page; null when it touches none.</summary>
    public PdfRectangle? SolidAreaAt(PixelArea place)
    {
        for (var y = Math.Max(place.Top, 0); y < Math.Min(place.Bottom, _height); y++)
            for (var x = Math.Max(place.Left, 0); x < Math.Min(place.Right, _width); x++)
                if (_solid[y * _width + x])
                    return AreaOf(y * _width + x);
        return null;
    }

    private PdfRectangle AreaOf(int start)
    {
        if (_areaOf[start] != 0)
            return _areas[_areaOf[start]];
        var number = _areas.Count + 1;
        int left = _width, right = 0, top = _height, bottom = 0;
        var waiting = new Stack<int>();
        Visit(start);
        while (waiting.TryPop(out var i))
        {
            int x = i % _width, y = i / _width;
            (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x + 1), Math.Min(top, y), Math.Max(bottom, y + 1));
            if (x > 0)
                Visit(i - 1);
            if (x < _width - 1)
                Visit(i + 1);
            if (y > 0)
                Visit(i - _width);
            if (y < _height - 1)
                Visit(i + _width);
        }
        var scale = _picture.PixelsPerUnit;
        return _areas[number] = new PdfRectangle(
            _picture.Area.Left + left / scale, _picture.Area.Top - bottom / scale,
            _picture.Area.Left + right / scale, _picture.Area.Top - top / scale);

        void Visit(int i)
        {
            if (!_solid[i] || _areaOf[i] != 0)
                return;
            _areaOf[i] = number;
            waiting.Push(i);
        }
    }

    /// <summary>How many pixels of a kind lie in a rectangle, from running sums.</summary>
    private sealed class PixelSums
    {
        private readonly int _width;
        private readonly int _height;
        private readonly int[] _sums;

        public PixelSums(bool[] pixels, int width, int height)
        {
            (_width, _height) = (width, height);
            _sums = new int[(width + 1) * (height + 1)];
            for (var y = 0; y < height; y++)
            {
                var row = 0;
                for (var x = 0; x < width; x++)
                {
                    if (pixels[y * width + x])
                        row++;
                    _sums[(y + 1) * (width + 1) + x + 1] = _sums[y * (width + 1) + x + 1] + row;
                }
            }
        }

        public int In(PixelArea area)
        {
            int left = Math.Clamp(area.Left, 0, _width), right = Math.Clamp(area.Right, left, _width);
            int top = Math.Clamp(area.Top, 0, _height), bottom = Math.Clamp(area.Bottom, top, _height);
            var row = _width + 1;
            return _sums[bottom * row + right] - _sums[top * row + right] - _sums[bottom * row + left] + _sums[top * row + left];
        }
    }
}
