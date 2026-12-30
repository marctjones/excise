using Excise.Core.Content;
using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// The tables of a page that are read from its lines and dots (#2621), and the reading order that follows their
/// cells (#2927). Used for selection and copied text only.
/// </summary>
internal static class DrawnTables
{
    /// <returns>For each table, its letters with the cells they stand in. Letters that stand twice at one place count once.</returns>
    public static List<List<(Glyph Glyph, TablePlace Place)>> On(IPdfPageContent page)
    {
        var rules = PageRules.On(page);
        if (!RuledTables.MayHaveTables(rules) && !LeaderTables.MayHaveTables(page.Letters)) return [];
        var glyphs = Glyph.Of(page.Letters);
        var tables = RuledTables.Find(rules, glyphs);
        // Lines tell more than dots.
        if (tables.Count > 0)
        {
            var placed = tables.SelectMany(table => table).Select(letter => PlaceOf(letter.Glyph.Letter)).ToHashSet();
            glyphs.RemoveAll(g => placed.Contains(PlaceOf(g.Letter)));
        }
        tables.AddRange(LeaderTables.Find(glyphs));
        return tables;
    }

    public static (double X, double Y) PlaceOf(Letter letter) => (letter.StartX, letter.StartY);

    /// <summary>
    /// The page's letters in reading order, with the cells of its tables one after the other, row by row. A cell with
    /// several lines is then selected whole before the next one, as copying writes it. Tagged tables keep their order.
    /// </summary>
    public static List<Letter> SortReadingOrder(IPdfPageContent page, IReadOnlyList<Letter> letters, ReadingOrderStrategy strategy)
    {
        var reading = PageReadingOrder.SortReadingOrder(letters, strategy);
        if (strategy != ReadingOrderStrategy.ColumnAware || CopiedFormatting.HasTaggedTables(page)) return reading;
        foreach (var table in On(page)) ByCells(reading, table);
        return reading;
    }

    private static void ByCells(List<Letter> reading, List<(Glyph Glyph, TablePlace Place)> table)
    {
        var places = new Dictionary<(double X, double Y), TablePlace>();
        foreach (var (glyph, place) in table) places.TryAdd(PlaceOf(glyph.Letter), place);
        // A blank belongs to the cell of the letter before it.
        var own = new TablePlace?[reading.Count];
        for (var i = 0; i < own.Length; i++)
            own[i] = string.IsNullOrWhiteSpace(reading[i].Value) ? i > 0 ? own[i - 1] : null
                : places.TryGetValue(PlaceOf(reading[i]), out var place) ? place : null;
        var first = Array.FindIndex(own, place => place != null);
        if (first < 0) return;

        var cells = Enumerable.Range(first, own.Length - first).Where(i => own[i] != null)
            .GroupBy(i => own[i]!.Value).OrderBy(cell => cell.Key.Row).ThenBy(cell => cell.Key.Column)
            .SelectMany(cell => PageReadingOrder.SortSimple(cell.Select(i => reading[i]))).ToList();
        var others = Enumerable.Range(first, own.Length - first).Where(i => own[i] == null).Select(i => reading[i]).ToList();
        reading.RemoveRange(first, reading.Count - first);
        reading.AddRange(cells);
        reading.AddRange(others);
    }
}
