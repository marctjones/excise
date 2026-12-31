using Excise.Content;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Pictures;

/// <summary>What to blank in the pictures under a word of a scan's searchable text.</summary>
/// <param name="Parts">One rectangle, or several along turned text. Together they hold the word's letter boxes.</param>
/// <param name="IsCertain">
/// False when the text doesn't fit what the picture shows there, so parts of the word may still be visible.
/// </param>
internal sealed record ScanWordArea(IReadOnlyList<PdfRectangle> Parts, bool IsCertain);

/// <summary>
/// Finds the ink of a word in a scan from the place of its searchable text. The letter boxes of that text are not
/// enough: they start at the baseline, and text recognition often places them a little beside the ink.
/// </summary>
/// <remarks>
/// <para>The result is always whole rectangles as wide as the word, never the outline of its ink, which would show
/// the letters again.</para>
/// <para>All measures are in ems of the searchable text, in the frame of its line: u along the line, v up from the
/// baseline.</para>
/// </remarks>
internal sealed class ScanWordInk
{
    /// <summary>How far below the baseline is blanked whatever is there: the tails of g, j, p, q and y.</summary>
    private const double Below = 0.25;

    /// <summary>Blanked on every side of the ink found, for its gray edge.</summary>
    private const double Margin = 0.04;

    /// <summary>The farthest blanking follows ink above the letter boxes, below the baseline, and to each side.</summary>
    private const double MostAbove = 0.35, MostBelow = 0.5, MostAside = 8;

    /// <summary>
    /// A straight run of ink longer than this is a line of a table, an underline or an earlier redaction, not a
    /// letter. Letters are at most one em high; an earlier redaction is at least 1.25.
    /// </summary>
    private const double LongestAcross = 2.2, LongestUp = 1.28;

    /// <summary>Text and ink that start and end this close together lie on each other.</summary>
    private const double Fits = 0.2, FitsAlone = 0.35;

    /// <summary>A comma or a dot is smaller than this both ways, and every letter larger one way.</summary>
    private const double Small = 0.3;

    /// <summary>Letters closer than this belong to one word: words are at least 0.17 em apart in print.</summary>
    private const double ClosestWords = 0.1;

    /// <summary>Pixels per em the picture is looked at with, at most. Every pixel still counts.</summary>
    private const double MostPixelsPerEm = 64;

    /// <summary>A long passage is looked at more coarsely than that, not refused.</summary>
    private const int MostPixels = 4_000_000;

    private sealed record Placed(PictureSamples Samples, ContentTransform ToUnit, double PixelsPerPoint);

    /// <summary>Connected ink. Left and Bottom are inclusive, Right and Top exclusive, in pixels of the view.</summary>
    private sealed class Ink
    {
        public int Left = int.MaxValue, Right, Bottom = int.MaxValue, Top;
        public int Width => Right - Left;
        public int Height => Top - Bottom;
        public double MiddleU => (Left + Right) / 2.0;
    }

    // In points, in the line's frame.
    private readonly List<Placed> _pictures;
    private readonly double _angle, _points;    // points per em
    private readonly PdfRectangle _word;        // the letter boxes
    private readonly double _u0, _v0;           // the view's corner

    // In pixels of the view.
    private readonly double _scale, _em;        // pixels per point and per em
    private readonly int _width, _height;
    private readonly double _left, _right, _bottom, _top;                   // the letter boxes
    private readonly double _textLeft, _textRight;                          // with the letters that go on without a space
    private readonly bool _goesOnLeft, _goesOnRight;                        // whether there are such letters
    private readonly List<PdfRectangle> _line;                              // the letter boxes of the line in the view
    private readonly List<(double Left, double Right)> _textWords;          // its words

    /// <param name="full"><paramref name="word"/> without a full stop or a comma at an end.</param>
    private ScanWordInk(List<Placed> pictures, double angle, double em, PdfRectangle word, PdfRectangle full, List<PdfRectangle> line)
    {
        (_pictures, _angle, _points, _word) = (pictures, angle, em, word);
        _u0 = word.Left - (MostAside + 1) * em;
        _v0 = word.Bottom - 1.2 * em;
        var (w, h) = (word.Width + 2 * (MostAside + 1) * em, word.Height + 2.4 * em);
        _scale = Math.Min(pictures.Max(p => p.PixelsPerPoint), MostPixelsPerEm / em);
        _scale = Math.Min(_scale, Math.Sqrt(MostPixels / (w * h)));
        _em = em * _scale;
        _width = Math.Max(1, (int)Math.Ceiling(w * _scale));
        _height = Math.Max(1, (int)Math.Ceiling(h * _scale));

        PdfRectangle InView(PdfRectangle r) =>
            new((r.Left - _u0) * _scale, (r.Bottom - _v0) * _scale, (r.Right - _u0) * _scale, (r.Top - _v0) * _scale);
        var box = InView(word);
        (_left, _right, _bottom, _top) = (box.Left, box.Right, box.Bottom, box.Top);
        full = InView(full);
        _line = line.Select(InView).Where(b => b.Right > _em && b.Left < _width - _em).ToList();
        (_textLeft, _textRight) = WithoutSpace(full, _em, _line);
        _goesOnLeft = full.Left - _textLeft > 0.02 * _em;
        _goesOnRight = _textRight - full.Right > 0.02 * _em;
        _textWords = TextWords(_line, _em);
    }

    /// <summary>
    /// The areas to blank for <paramref name="word"/>, or null when it is not the text of a scan: no picture that
    /// can be edited lies under it.
    /// </summary>
    /// <param name="word">The letters to remove, all on one line.</param>
    /// <param name="letters">All letters of the page.</param>
    public static ScanWordArea? Find(
        PdfPage page, IReadOnlyList<ContentOperator> operations, IReadOnlyList<Letter> word, IReadOnlyList<Letter> letters)
    {
        word = word.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();
        if (word.Count == 0) return null;
        var angle = word[0].IsVerticalWriting ? -Math.PI / 2 : LetterGeometry.IsTurned(word[0]) ? word[0].BaselineAngle : 0;
        var boxes = word.Select(l => Box(l, angle)).ToList();
        var heights = boxes.Select(b => b.Height).Order().ToList();
        var em = heights[heights.Count / 2];
        if (!(em > 0.5)) return null;

        var box = Union(boxes);
        var reach = PageBounds(new PdfRectangle(box.Left, box.Bottom - MostBelow * em, box.Right, box.Top), angle);
        var pictures = Pictures(page, operations, reach);
        if (pictures.Count == 0) return null;

        var middle = (box.Bottom + box.Top) / 2;
        var line = letters.Where(l => !string.IsNullOrWhiteSpace(l.Value) && !IsSmall(l)).Select(l => Box(l, angle))
            .Where(b => Math.Abs((b.Bottom + b.Top) / 2 - middle) < 0.3 * em)
            .OrderBy(b => b.Left).ToList();
        var full = word.Where(l => !IsSmall(l)).Select(l => Box(l, angle)).ToList();
        return new ScanWordInk(pictures, angle, em, box, full.Count == 0 ? box : Union(full), line).Find();
    }

    /// <summary>A mark too small to count as a letter in the picture, so the text is measured without it as well.</summary>
    private static bool IsSmall(Letter letter) => letter.Value is "." or "," or "'" or "\u2019" or "\u2018" or "\u00B7";

    private static List<Placed> Pictures(PdfPage page, IReadOnlyList<ContentOperator> operations, PdfRectangle reach)
    {
        var found = new List<Placed>();
        foreach (var op in operations)
        {
            if (op.GraphicsTransform is not { } placed || !placed.UnitSquareBounds().IntersectsWith(reach)
                || ImageRedactor.ResolveImageStream(op, page) is not { } image
                || !placed.TryInvert(out var toUnit) || PictureSamples.HasMask(image) || PictureSamples.Read(page, image) is not { } samples)
                continue;
            var across = samples.Width / Math.Max(1e-6, Math.Sqrt(placed.A * placed.A + placed.B * placed.B));
            var up = samples.Height / Math.Max(1e-6, Math.Sqrt(placed.C * placed.C + placed.D * placed.D));
            found.Add(new Placed(samples, toUnit, Math.Max(across, up)));
        }
        return found;
    }

    /// <summary>
    /// How far the text goes on to the left and right of <paramref name="word"/> without a space: the rest
    /// of a longer word, or the rest of the line in Chinese.
    /// </summary>
    private static (double Left, double Right) WithoutSpace(PdfRectangle word, double em, List<PdfRectangle> line)
    {
        var (left, right) = (word.Left, word.Right);
        var gap = LetterGeometry.WordGapEmFraction * em;
        foreach (var b in line.OrderByDescending(b => b.Right))
            if (b.Left < left && b.Right > left - gap && b.Right <= word.Left + 0.5 * em) left = b.Left;
        foreach (var b in line)
            if (b.Right > right && b.Left < right + gap && b.Left >= word.Right - 0.5 * em) right = b.Right;
        return (left, right);
    }

    private static List<(double Left, double Right)> TextWords(List<PdfRectangle> line, double em)
    {
        var words = new List<(double Left, double Right)>();
        foreach (var b in line)
            if (words.Count > 0 && b.Left - words[^1].Right <= LetterGeometry.WordGapEmFraction * em)
                words[^1] = (words[^1].Left, Math.Max(words[^1].Right, b.Right));
            else
                words.Add((b.Left, b.Right));
        return words;
    }

    private ScanWordArea Find()
    {
        if (ReadInk() is not { } ink) return Area(_left, _right, _bottom, _top, isCertain: false);
        RemoveLines(ink);
        var marks = Connected(ink);
        var baseline = Baseline(marks);
        var letters = marks.Where(m => IsOnLine(m, baseline) && Math.Max(m.Width, m.Height) >= Small * _em)
            .OrderBy(m => m.Left).ToList();

        if (InkWord(letters) is not var (from, to, isOneWord)) return Area(_left, _right, _bottom, _top, isCertain: false);
        double least = _left - MostAside * _em, most = _right + MostAside * _em;
        var isCertain = isOneWord && from >= least && to <= most;
        (from, to) = (Math.Clamp(from, least, _left), Math.Clamp(to, _right, most));

        var (low, high, isOnLine) = Extent(marks, letters, baseline, from, to);
        // Half the space to the next word at most, so that its letters stay whole.
        var edge = Margin * _em + 1.5;
        return Area(
            from - Math.Min(edge, Math.Max(1, SpaceBefore(letters, from) / 2)),
            to + Math.Min(edge, Math.Max(1, SpaceAfter(letters, to) / 2)),
            low - edge, high + edge, isCertain && isOnLine);
    }

    /// <summary>
    /// Where the ink of the word starts and ends, and whether it is certain that it is this word's; null when the
    /// text touches no letter.
    /// </summary>
    private (double From, double To, bool IsOneWord)? InkWord(List<Ink> letters)
    {
        // A sliver of a letter is no touch.
        var touched = letters.Where(m =>
            Math.Min(m.Right, _right) - Math.Max(m.Left, _left) > Math.Min(0.06 * _em, 0.5 * m.Width)).ToList();
        if (touched.Count == 0) return null;
        double from = touched.Min(m => m.Left), to = touched.Max(m => m.Right);

        var (wordGap, usual) = Spacing(letters);
        var lineFits = LineFits(letters, Math.Max(ClosestWords * _em, Math.Min(wordGap, 0.6 * usual)));
        // First the letters no space can lie before. Only where that doesn't give the word the text has, all up to
        // the next space.
        GrowOver(ClosestWords * _em);
        if (!lineFits || !Fit(Fits) || !_goesOnLeft && SpaceBefore(letters, from) < 0.6 * usual
            || !_goesOnRight && SpaceAfter(letters, to) < 0.6 * usual)
            GrowOver(wordGap);

        if (lineFits && (_goesOnLeft || _goesOnRight ? Fit(Fits) && LettersFit(letters) : Fit(FitsAlone)))
        {
            var (kept, scale) = (from, (to - from) / (_textRight - _textLeft));
            return (_goesOnLeft ? Parted(_left, kept + (_left - _textLeft) * scale, letters).Low : from,
                _goesOnRight ? Parted(_right, kept + (_right - _textLeft) * scale, letters).High : to, true);
        }

        // Text recognition often makes the text of a word too short. When it starts with the ink, and that ink ends
        // before the next word of the text, there is no other word it could stand for.
        return (from, to, lineFits && SpaceAfter(letters, to) >= 0.6 * usual
            && (Math.Abs(_textLeft - from) <= FitsAlone * _em || Math.Abs(_textRight - to) <= FitsAlone * _em)
            && !_textWords.Exists(w => w.Left > _textRight && w.Left < to || w.Right < _textLeft && w.Right > from));

        bool Fit(double within) => Math.Abs(_textLeft - from) <= within * _em && Math.Abs(_textRight - to) <= within * _em;

        void GrowOver(double gap)
        {
            foreach (var m in letters)
                if (m.Left <= to + gap && m.Right > to) to = m.Right;
            foreach (var m in letters.OrderByDescending(m => m.Right))
                if (m.Right >= from - gap && m.Left < from) from = m.Left;
        }
    }

    /// <summary>
    /// The place to part a word at when letters right beside the redacted ones stay: around <paramref name="text"/>,
    /// where the letter box ends, and <paramref name="ink"/>, where that falls in the ink. A letter goes whole when
    /// its middle lies on the redacted side, so the word's left edge takes Low and its right edge High.
    /// </summary>
    private (double Low, double High) Parted(double text, double ink, List<Ink> letters)
    {
        var near = letters.Where(m => m.Left < ink && m.Right > ink && m.Width < 1.2 * _em).ToList();
        var (low, high) = (Math.Min(text, ink), Math.Max(text, ink));
        return (near.Where(m => m.MiddleU > ink).Select(m => (double)m.Left).Append(low).Min(),
            near.Where(m => m.MiddleU < ink).Select(m => (double)m.Right).Append(high).Max());
    }

    /// <summary>
    /// How far down and up the word's ink goes: its letters, then dots, accents and broken-off tails close to them.
    /// It is not on the line when the ink lies too far from the text to be sure, or goes on into another line.
    /// </summary>
    private (double Low, double High, bool IsOnLine) Extent(
        List<Ink> marks, List<Ink> letters, double baseline, double from, double to)
    {
        var inside = letters.Where(m => m.MiddleU > from && m.MiddleU < to).ToList();
        if (inside.Count == 0) return (_bottom, _top, false);
        double low = inside.Min(m => m.Bottom), high = inside.Max(m => m.Top);
        double lowest = Math.Min(_bottom, baseline) - MostBelow * _em, highest = Math.Max(_top, baseline + _em) + MostAbove * _em;
        var middle = (low + high) / 2 - _bottom;
        var isOnLine = middle > -0.1 * _em && middle < 0.7 * _em && low >= lowest && high <= highest;
        foreach (var m in marks.Where(m => m.MiddleU > from && m.MiddleU < to && m.Height < 0.35 * _em && m.Width < 0.6 * _em))
        {
            if (m.Bottom >= high - 1 && m.Bottom - high < 0.25 * _em && m.Top <= highest) high = m.Top;
            if (m.Top <= low + 1 && low - m.Top < 0.15 * _em && m.Bottom >= lowest) low = m.Bottom;
        }
        return (Math.Max(low, lowest), Math.Min(high, highest), isOnLine);
    }

    /// <summary>
    /// The space that parts words here. A typewriter leaves more beside an i than a justified line between two words,
    /// so no fixed size tells them apart. The text says how many spaces there are: the widest ones are those.
    /// </summary>
    /// <returns>The least a space between words measures, and what it usually does.</returns>
    private (double Least, double Usual) Spacing(List<Ink> letters)
    {
        var spaces = _textWords.Count - 1;
        var gaps = new List<double>();
        var end = double.MaxValue;
        foreach (var m in letters)
        {
            if (m.Left - end > ClosestWords * _em) gaps.Add(m.Left - end);
            end = end == double.MaxValue ? m.Right : Math.Max(end, m.Right);
        }
        gaps.Sort((a, b) => b.CompareTo(a));
        var narrowest = spaces == 0 ? 0.5 * _em : spaces <= gaps.Count ? gaps[spaces - 1] : ClosestWords * _em;
        var next = spaces < gaps.Count ? gaps[spaces] : ClosestWords * _em;
        var usual = spaces == 0 || gaps.Count == 0 ? 0 : gaps[Math.Min(spaces, gaps.Count) / 2];
        return (Math.Clamp((narrowest + next) / 2, ClosestWords * _em, 0.45 * _em), usual);
    }

    /// <summary>
    /// Whether the words of the text start where words of ink do. When the text of a line is too wide or too narrow,
    /// a word can lie on the next one and fit it by chance.
    /// </summary>
    private bool LineFits(List<Ink> letters, double wordGap)
    {
        var starts = new List<double>();
        var end = double.MinValue;
        foreach (var m in letters)
        {
            if (m.Left - end > wordGap) starts.Add(m.Left);
            end = Math.Max(end, m.Right);
        }
        var fitting = _textWords.Count(w => starts.Exists(s => Math.Abs(s - w.Left) <= 0.3 * _em));
        return fitting >= 0.7 * _textWords.Count;
    }

    /// <summary>
    /// Whether the letter boxes of the text end between letters of ink, so that a word can be parted there. Text
    /// recognition may give every letter of a word the same width, and then they don't.
    /// </summary>
    private bool LettersFit(List<Ink> letters)
    {
        var ends = _line.Where(b => b.Left >= _textLeft && b.Right < _textRight).Select(b => b.Right).ToList();
        var through = ends.Count(e => letters.Exists(m => m.Left + 0.1 * _em < e && m.Right - 0.1 * _em > e));
        return through <= 0.25 * ends.Count;
    }

    private static double SpaceBefore(List<Ink> letters, double edge) =>
        letters.Where(m => m.Right <= edge).Select(m => edge - m.Right).DefaultIfEmpty(double.MaxValue).Min();

    private static double SpaceAfter(List<Ink> letters, double edge) =>
        letters.Where(m => m.Left >= edge).Select(m => m.Left - edge).DefaultIfEmpty(double.MaxValue).Min();

    /// <summary>
    /// The line of ink the text stands for: the height nearest to the text's baseline that most letters around the
    /// word stand on. Where there is none, the text's own.
    /// </summary>
    private double Baseline(List<Ink> marks)
    {
        var feet = marks.Where(m => m.Right > _left - 1.5 * _em && m.Left < _right + 1.5 * _em && m.Height >= 0.35 * _em
            && Math.Abs(m.Bottom - _bottom) < 0.6 * _em).Select(m => (double)m.Bottom).ToList();
        if (feet.Count < 2) return _bottom;
        return feet.MaxBy(f => feet.Count(o => Math.Abs(o - f) <= 0.05 * _em + 1) * (1 - Math.Abs(f - _bottom) / _em));
    }

    /// <summary>Ink of this line, not the tail of the line above or the top of the one below reaching in.</summary>
    private bool IsOnLine(Ink mark, double baseline)
    {
        var height = 0.75 * _em;
        var shared = Math.Min(mark.Top, baseline + height) - Math.Max(mark.Bottom, baseline);
        return shared >= 0.35 * mark.Height || shared >= 0.6 * height;
    }

    /// <summary>These edges, in pixels of the view, and never less than the letter boxes and the tails below them.</summary>
    private ScanWordArea Area(double left, double right, double low, double high, bool isCertain)
    {
        var frame = new PdfRectangle(
            Math.Min(_u0 + left / _scale, _word.Left), Math.Min(_v0 + low / _scale, _word.Bottom - Below * _points),
            Math.Max(_u0 + right / _scale, _word.Right), Math.Max(_v0 + high / _scale, _word.Top));
        // Along turned text one upright rectangle would cover the lines above and below, so it goes in steps.
        var steps = Math.Abs(Math.Sin(2 * _angle)) < 1e-3 ? 1 : Math.Clamp((int)Math.Ceiling(frame.Width / _points), 1, 200);
        var parts = Enumerable.Range(0, steps).Select(i => PageBounds(new PdfRectangle(
            frame.Left + frame.Width * i / steps, frame.Bottom,
            frame.Left + frame.Width * (i + 1) / steps, frame.Top), _angle)).ToList();
        return new ScanWordArea(parts, isCertain);
    }

    /// <summary>The ink around the word; null when the picture shows nothing there.</summary>
    private bool[]? ReadInk()
    {
        var darkest = new float[_width * _height];
        var brightest = new float[_width * _height];
        Array.Fill(darkest, float.NaN);
        double c = Math.Cos(_angle), s = Math.Sin(_angle);
        foreach (var picture in _pictures)
        {
            var samples = picture.Samples;
            // More than one look per pixel of the view where the picture is finer, so that thin strokes are not missed.
            var looks = Math.Clamp((int)Math.Ceiling(picture.PixelsPerPoint / _scale - 0.01), 1, 16);
            var step = 1 / (_scale * looks);
            (double X, double Y) InPicture(double u, double v) => picture.ToUnit.TransformPoint(c * u - s * v, s * u + c * v);
            for (var y = 0; y < _height * looks; y++)
            {
                var v = _v0 + (y + 0.5) * step;
                var (x0, y0) = InPicture(_u0 + 0.5 * step, v);
                var (x1, y1) = InPicture(_u0 + 1.5 * step, v);
                var (right, up) = (x1 - x0, y1 - y0);
                for (var x = 0; x < _width * looks; x++)
                {
                    double px = x0 + x * right, py = y0 + x * up;
                    if (px < 0 || px >= 1 || py <= 0 || py > 1) continue;
                    var value = (float)samples.Brightness((int)(px * samples.Width), Math.Min(samples.Height - 1, (int)((1 - py) * samples.Height)));
                    var at = y / looks * _width + x / looks;
                    if (float.IsNaN(darkest[at]) || (x % looks == 0 && y % looks == 0)) darkest[at] = brightest[at] = value;
                    if (value < darkest[at]) darkest[at] = value;
                    if (value > brightest[at]) brightest[at] = value;
                }
            }
        }

        var (paper, contrast) = Paper(darkest, brightest);
        if (contrast < 24) return null;
        // A third of the difference takes in the soft edge of a letter and leaves the grain of the paper.
        var least = Math.Max(16, 0.3 * contrast);
        var ink = new bool[darkest.Length];
        for (var i = 0; i < ink.Length; i++)
            ink[i] = paper - darkest[i] > least || brightest[i] - paper > least;   // false for NaN
        return ink;
    }

    /// <summary>The brightness most of the word's surroundings have, and how far its ink is from that.</summary>
    private (double Paper, double Contrast) Paper(float[] darkest, float[] brightest)
    {
        var counts = new int[256];
        int x0 = At(_left - 0.3 * _em, _width), x1 = At(_right + 0.3 * _em, _width);
        int y0 = At(_bottom - 0.4 * _em, _height), y1 = At(_top + 0.1 * _em, _height);
        var values = new List<float>();
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
        {
            var i = y * _width + x;
            if (float.IsNaN(darkest[i])) continue;
            counts[(int)Math.Clamp((darkest[i] + brightest[i]) / 2, 0, 255)]++;
            values.Add(darkest[i]);
            values.Add(brightest[i]);
        }
        if (values.Count == 0) return (0, 0);
        var peak = Enumerable.Range(0, 256).MaxBy(b => Enumerable.Range(b - 6, 13).Where(n => n is >= 0 and < 256).Sum(n => counts[n]));
        // One pixel in two hundred is enough of a letter, and more than dust.
        var apart = values.Select(v => Math.Abs(v - peak)).Order().ToList();
        return (peak, apart[(int)(apart.Count * 0.995)]);

        static int At(double place, int size) => Math.Clamp((int)place, 0, size - 1);
    }

    /// <summary>
    /// Take table lines, underlines and earlier redactions out of <paramref name="ink"/>. A turned scan turns its
    /// lines, so runs are followed at slopes up to five degrees.
    /// </summary>
    private void RemoveLines(bool[] ink)
    {
        var lines = new bool[ink.Length];
        int across = Math.Max(1, (int)(LongestAcross * _em)), up = Math.Max(1, (int)(LongestUp * _em));
        for (var slope = -5; slope <= 5; slope++)
        {
            var rise = Math.Tan(slope * Math.PI / 180);
            for (var y = -(int)Math.Ceiling(0.09 * _width); y < _height + 0.09 * _width; y++)
                MarkRuns(_width, across, x => y + (int)Math.Round(rise * x) is var row && row >= 0 && row < _height ? row * _width + x : -1);
            for (var x = -(int)Math.Ceiling(0.09 * _height); x < _width + 0.09 * _height; x++)
                MarkRuns(_height, up, y => x + (int)Math.Round(rise * y) is var column && column >= 0 && column < _width ? y * _width + column : -1);
        }
        for (var i = 0; i < ink.Length; i++)
            ink[i] &= !lines[i];

        void MarkRuns(int length, int longest, Func<int, int> at)
        {
            // A run that long holds one of the places looked at, so the rest is only read next to ink.
            bool IsInk(int i) => i >= 0 && i < length && at(i) is >= 0 and var cell && ink[cell];
            for (var i = 0; i < length; i += longest)
            {
                if (!IsInk(i)) continue;
                var (start, end) = (i, i + 1);
                while (IsInk(start - 1)) start--;
                while (IsInk(end)) end++;
                if (end - start > longest)
                    for (var j = start; j < end; j++) lines[at(j)] = true;
                while (i + longest < end) i += longest;
            }
        }
    }

    private List<Ink> Connected(bool[] ink)
    {
        var found = new List<Ink>();
        var open = new Stack<int>();
        var speck = Math.Max(2, 0.05 * _em);
        for (var i = 0; i < ink.Length; i++)
        {
            if (!ink[i]) continue;
            var mark = new Ink();
            ink[i] = false;
            open.Push(i);
            while (open.TryPop(out var at))
            {
                var (y, x) = Math.DivRem(at, _width);
                (mark.Left, mark.Right) = (Math.Min(mark.Left, x), Math.Max(mark.Right, x + 1));
                (mark.Bottom, mark.Top) = (Math.Min(mark.Bottom, y), Math.Max(mark.Top, y + 1));
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(_height - 1, y + 1); ny++)
                for (var nx = Math.Max(0, x - 1); nx <= Math.Min(_width - 1, x + 1); nx++)
                    if (ink[ny * _width + nx])
                    {
                        ink[ny * _width + nx] = false;
                        open.Push(ny * _width + nx);
                    }
            }
            if (Math.Max(mark.Width, mark.Height) >= speck) found.Add(mark);
        }
        return found;
    }

    private static PdfRectangle Box(Letter letter, double angle) =>
        angle == 0 ? letter.GlyphRectangle.Normalize() : LetterGeometry.BoxInLineFrame(letter, angle).Normalize();

    private static PdfRectangle Union(List<PdfRectangle> boxes) => new(
        boxes.Min(b => b.Left), boxes.Min(b => b.Bottom), boxes.Max(b => b.Right), boxes.Max(b => b.Top));

    /// <summary>The upright page rectangle around a rectangle of the line's frame.</summary>
    private static PdfRectangle PageBounds(PdfRectangle frame, double angle)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        return new ContentTransform(c, s, -s, c, 0, 0).TransformBounds(frame);
    }
}
