using Excise.Core.Document;
using Excise.Fonts;
using Excise.HiddenContent;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>A word of a scan's searchable text.</summary>
/// <param name="Text">What it says.</param>
/// <param name="Area">Where the file puts it, in page space.</param>
/// <param name="IsSideways">It runs up or down the page, as on a scan that <c>/Rotate</c> turns upright.</param>
internal readonly record struct ScanWord(string Text, PdfRectangle Area, bool IsSideways = false);

/// <summary>Words of one line under one dark box.</summary>
/// <param name="Text">The words.</param>
/// <param name="Area">Where the file puts them, in page space.</param>
/// <param name="Box">The dark area in the picture, in page space.</param>
internal readonly record struct ScanBoxText(string Text, PdfRectangle Area, PdfRectangle Box);

/// <summary>
/// Finds the words of a scan's searchable text that lie under a solid dark area of its picture.
/// </summary>
/// <remarks>
/// <para>A word that was there when the text was recognised is as wide as its letters. Text recognition that runs
/// after a redaction reads junk from the black box, "ee" or "HE", stretched over the width of the box. So the width
/// tells the two apart.</para>
/// <para>What lies under a photo, a heading in white on black or a chart is left out because the picture there
/// is not even: something can still be seen in it.</para>
/// </remarks>
internal static class ScanBoxFinder
{
    /// <summary>Points. The side of a square that has to fit in a box. The strokes of ordinary letters are thinner.</summary>
    private const double SolidSide = 4;

    /// <summary>How much of that square is dark. Scanning leaves specks.</summary>
    private const double SolidShare = 0.9;

    /// <summary>How much of a word has to be under the box. The file's place for it is never exact.</summary>
    private const double CoveredShare = 0.6;

    /// <summary>Shades of gray between the middle and the lightest tenth. More than this, and something can be seen.</summary>
    private const int EvenShades = 25;

    /// <summary>How far the width of a real word is from what its letters need, on either side.</summary>
    private const double Narrowest = 0.7, Widest = 1.4;

    /// <summary>With more junk than this under a page's boxes, its text may have been recognised after the redaction.</summary>
    private const double JunkShare = 0.25;

    /// <summary>What text recognition makes of a black bar, mostly.</summary>
    private const string BarLetters = "EHBIeil";

    /// <summary>The words under dark areas, line by line in the order of the text.</summary>
    public static IReadOnlyList<ScanBoxText> Find(ScanPicture picture, IReadOnlyList<ScanWord> words, CancellationToken cancellationToken = default)
    {
        var pixels = new ScanPixels(picture, SolidSide, SolidShare);
        if (words.Count == 0 || !pixels.HasSolidArea)
            return [];
        cancellationToken.ThrowIfCancellationRequested();

        var shift = pixels.ShiftOf(words);
        var usual = UsualWidth(words);
        var boxes = new Dictionary<PdfRectangle, List<CoveredWord>>();
        foreach (var word in words)
        {
            var area = pixels.At(word.Area).Moved(shift);
            var middle = word.IsSideways ? area.MiddleOfWidth() : area.MiddleOfHeight();
            if (pixels.SolidShareOf(middle) < CoveredShare || pixels.ShadesIn(middle) > EvenShades
                || pixels.SolidAreaAt(middle) is not { } box)
                continue;
            if (!boxes.TryGetValue(box, out var covered))
                boxes[box] = covered = [];
            covered.Add(new CoveredWord(word, WidthOf(word) / usual));
        }
        return boxes.Where(IsReadBack(boxes.Values)).SelectMany(box => Lines(box.Key, box.Value)).ToList();
    }

    /// <summary>A word under a box, and its width against the page's other words, 1 for the usual.</summary>
    private readonly record struct CoveredWord(ScanWord Word, double Width)
    {
        public int Characters => Word.Text.Count(char.IsLetterOrDigit);

        public bool HasItsWidth => Width is >= Narrowest and <= Widest;

        /// <summary>Of at least so many letters and digits, and not only those that a bar gives.</summary>
        public bool IsWord(int fromCharacters) =>
            HasItsWidth && Characters >= fromCharacters && Word.Text.Any(IsNotFromABar);

        /// <summary>Of four characters or more, most of which a bar doesn't give.</summary>
        public bool IsLongerWord => IsWord(4) && Word.Text.Count(IsNotFromABar) * 2 > Word.Text.Length;

        private static bool IsNotFromABar(char c) => char.IsLetterOrDigit(c) && !BarLetters.Contains(c);
    }

    /// <summary>
    /// Which boxes hold real words. Where the page's text was there before the boxes, everything that has its width
    /// counts. Where most of what lies under the boxes is junk, the text was read after them, and only several longer
    /// words together count: a black bar never gives those.
    /// </summary>
    private static Func<KeyValuePair<PdfRectangle, List<CoveredWord>>, bool> IsReadBack(IReadOnlyCollection<List<CoveredWord>> boxes)
    {
        var all = boxes.SelectMany(words => words).ToList();
        var junk = all.Count(word => !word.HasItsWidth);
        if (junk > all.Count * JunkShare && junk > all.Count(word => word.IsLongerWord))
            return box => box.Value.Count(word => word.IsLongerWord) >= 2;
        return all.Exists(word => word.IsWord(3))
            ? box => box.Value.Exists(word => word.IsWord(1)) && box.Value.Count(word => word.HasItsWidth) * 2 > box.Value.Count
            : _ => false;
    }

    private static IEnumerable<ScanBoxText> Lines(PdfRectangle box, List<CoveredWord> words)
    {
        for (int first = 0, end; first < words.Count; first = end)
        {
            var area = words[first].Word.Area;
            for (end = first + 1; end < words.Count && IsOnLine(area, words[end].Word); end++)
                area = PlaceList.Union(area, words[end].Word.Area);
            yield return new ScanBoxText(string.Join(' ', words[first..end].Select(word => word.Word.Text)), area, box);
        }
    }

    private static bool IsOnLine(PdfRectangle line, ScanWord word)
    {
        var middle = word.IsSideways ? (word.Area.Left + word.Area.Right) / 2 : (word.Area.Bottom + word.Area.Top) / 2;
        return word.IsSideways ? middle > line.Left && middle < line.Right : middle > line.Bottom && middle < line.Top;
    }

    /// <summary>
    /// A word's width over its height and what its letters take up in Helvetica. The font of a scan's text is a
    /// stand-in, so only the comparison with the page's other words says something.
    /// </summary>
    private static double WidthOf(ScanWord word)
    {
        double width = word.Area.Width, height = word.Area.Height;
        if (word.IsSideways)
            (width, height) = (height, width);
        return width / Math.Max(height, 0.1) / word.Text.Sum(c => StandardFontWidth(c));
    }

    private static double StandardFontWidth(char c) =>
        StandardFontMetrics.TryGetWidth("Helvetica", c, out var width) && width > 0 ? width / 1000 : 0.55;

    private static double UsualWidth(IReadOnlyList<ScanWord> words)
    {
        var widths = words.Where(word => word.Text.Count(char.IsLetterOrDigit) >= 3).Select(WidthOf).Order().ToList();
        return widths.Count == 0 ? 1 : widths[widths.Count / 2];
    }
}
