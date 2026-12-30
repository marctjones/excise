using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>
/// Finds the searchable words of a scan that lie where its picture shows nothing: not the words that were recognized
/// there. It cannot tell whether words on print are the printed ones.
/// </summary>
internal static class BlankScanWords
{
    /// <summary>How far, in heights of the word, the text may lie beside its print.</summary>
    private const double Reach = 0.5;

    /// <summary>Shades of gray between print and paper. Faint print is about 50 from it, the grain of paper less than 25.</summary>
    private const int Contrast = 40;

    /// <summary>A stain or a speck covers less of the place than this, and the thinnest word more.</summary>
    private const double InkShare = 0.004;

    /// <summary>Text recognition makes single letters and signs out of specks.</summary>
    private const int FewestLetters = 3;

    public static void Mark(List<List<PageContentWalk.Glyph>> words, ScanPicture picture)
    {
        foreach (var word in words)
        {
            if (word.Sum(g => g.Text.Count(char.IsLetterOrDigit)) < FewestLetters)
                continue;
            var area = word.Select(g => g.Cell).Aggregate(PlaceList.Union);
            if (IsBlank(area, picture))
                foreach (var glyph in word)
                    glyph.IsOnBlank = true;
        }
    }

    private static bool IsBlank(PdfRectangle word, ScanPicture picture)
    {
        var reach = Reach * Math.Min(word.Width, word.Height);
        var scale = picture.PixelsPerUnit;
        int left = X(word.Left - reach), right = X(word.Right + reach);
        int top = Y(word.Top + reach), bottom = Y(word.Bottom - reach);
        if (right <= left || bottom <= top)
            return false;

        Span<int> shades = stackalloc int[256];
        for (var y = top; y < bottom; y++)
            foreach (var gray in picture.Gray.AsSpan(y * picture.Width + left, right - left))
                shades[gray]++;
        var size = (right - left) * (bottom - top);
        int middle = 0;
        for (var seen = shades[0]; seen * 2 < size; seen += shades[middle])
            middle++;

        var ink = 0;
        for (var gray = 0; gray < 256; gray++)
            if (Math.Abs(gray - middle) >= Contrast)
                ink += shades[gray];
        return ink <= size * InkShare;

        int X(double x) => Math.Clamp((int)Math.Round((x - picture.Area.Left) * scale), 0, picture.Width);
        int Y(double y) => Math.Clamp((int)Math.Round((picture.Area.Top - y) * scale), 0, picture.Height);
    }
}
