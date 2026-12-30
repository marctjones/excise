using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// Leaves out letters painted again over themselves, wherever in the content the copy comes. A word
/// drawn whole four times to look bold, or once more as its shadow, then reads once.
/// </summary>
/// <remarks>
/// Only for text that is shown to someone (<see cref="Document.PdfPageTextFacade.GetShownTextWithPositions"/>).
/// Page text, Find and redaction read each copy, except those that follow one another letter by letter
/// (<see cref="OverprintedGlyphs"/>).
/// </remarks>
internal static class RepeatedLetters
{
    public static List<Letter> LeaveOut(IEnumerable<Letter> letters)
    {
        var kept = new List<Letter>();
        var cells = new Dictionary<(string Value, int Level, long X, long Y), List<Letter>>();
        foreach (var letter in letters)
        {
            // A cell is one to two times as wide as the reach of its letters, so it holds few of them and
            // a copy is in a cell next to it at the furthest. A copy has about the same size.
            var reach = Reach(letter);
            var level = double.IsFinite(reach) ? (int)Math.Ceiling(Math.Log2(reach)) : 0;
            if (IsRepeat(cells, letter, level))
                continue;

            kept.Add(letter);
            var key = Cell(letter, level, 0, 0);
            if (!cells.TryGetValue(key, out var cell))
                cells[key] = cell = [];
            cell.Add(letter);
        }
        return kept;
    }

    private static bool IsRepeat(
        Dictionary<(string, int, long, long), List<Letter>> cells, Letter letter, int ownLevel)
    {
        for (var level = ownLevel - 1; level <= ownLevel + 1; level++)
        for (var x = -1; x <= 1; x++)
        for (var y = -1; y <= 1; y++)
        {
            if (cells.TryGetValue(Cell(letter, level, x, y), out var cell)
                && cell.Exists(earlier => StandsOn(earlier, letter)))
                return true;
        }
        return false;
    }

    private static (string, int, long, long) Cell(Letter letter, int level, int x, int y)
    {
        var size = Math.Pow(2, level);
        return (letter.Value, level, (long)Math.Floor(letter.StartX / size) + x, (long)Math.Floor(letter.StartY / size) + y);
    }

    /// <summary>
    /// How far a copy may be moved: a quarter of the letter's width or height, whichever is less. A Type 3
    /// font can give boxes many lines high.
    /// </summary>
    private static double Reach(Letter letter) =>
        Math.Max(Math.Min(Math.Abs(letter.Width), Math.Abs(letter.GlyphRectangle.Height)) / 4, 0.01);

    private static bool StandsOn(Letter earlier, Letter letter) =>
        Math.Abs(earlier.StartX - letter.StartX) <= Reach(earlier)
        && Math.Abs(earlier.StartY - letter.StartY) <= Reach(earlier);
}
