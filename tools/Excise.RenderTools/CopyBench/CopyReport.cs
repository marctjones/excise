using System.Globalization;
using System.Text;

namespace Excise.RenderTools.CopyBench;

/// <summary>One measure of one copied file: a line of <c>results.tsv</c>.</summary>
internal sealed record CopyResult(string Reader, CopyCase Case, string Format, CopyMeasure Measure, CopyCount Count)
{
    public const string Header = "reader\tsource\tprogram\tselection\tformat\tmeasure\texpected\tfound\tgiven\tright\tscore";

    public string ToTsv() => string.Create(CultureInfo.InvariantCulture,
        $"{Reader}\t{Case.Source}\t{Case.Program}\t{Case.Selection}\t{Format}\t{Measure}\t{Count.Expected}\t{Count.Found}\t{Count.Given}\t{Count.Right}\t{Count.Score:0.0000}");

    public static IReadOnlyList<CopyResult> Read(string path) =>
        File.ReadLines(path).Skip(1).Select(line => line.Split('\t')).Select(cells => new CopyResult(
            cells[0], new CopyCase(cells[1], cells[2], cells[3]), cells[4], Enum.Parse<CopyMeasure>(cells[5]),
            new CopyCount(Number(cells[6]), Number(cells[7]), Number(cells[8]), Number(cells[9])))).ToList();

    private static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);
}

/// <summary>Writes the results as Markdown tables, with the change since an earlier run where there is one.</summary>
internal static class CopyReport
{
    /// <summary>The "reader" whose copies are the source documents themselves.</summary>
    private const string Control = "source";

    public static string Write(
        IReadOnlyList<CopyResult> results, IReadOnlyList<CopySelection> selections, IReadOnlyDictionary<string, string> documents,
        IReadOnlyList<CopyResult>? earlier)
    {
        var kinds = selections.ToDictionary(s => (s.Source, s.Name), s => s.Kind);
        // For each copy, because Acrobat gives some documents as plain text only.
        var main = results.GroupBy(r => (r.Reader, r.Case)).ToDictionary(
            copy => copy.Key, copy => MainFormat(copy.Select(r => r.Format)));
        bool IsMain(CopyResult r) => r.Format == main[(r.Reader, r.Case)];
        var report = new StringBuilder("# Copying benchmark\n\n");
        report.Append("Each score is the balance (F1) of what the copy kept and what it got right, in percent. A dash means there was nothing to score.");
        report.Append(earlier == null ? "\n" : " In brackets: the change since the earlier run, over the copies that both runs have.\n");

        Compare("Whole documents, by kind", r => r.Case.Selection == CopySelection.All && IsMain(r));
        Compare("Partial selections, by kind of document", r => r.Case.Selection != CopySelection.All && IsMain(r));
        foreach (var format in results.Select(r => r.Format).Where(f => f.StartsWith("paste-", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal))
            Compare($"Really pasted, by kind of document: {format}", r => r.Format == format);
        Table("Whole documents", ["reader", "format"], r => r.Case.Selection == CopySelection.All ? [r.Reader, r.Format] : null);
        Table("Partial selections", ["reader", "format"], r => r.Case.Selection != CopySelection.All ? [r.Reader, r.Format] : null);
        Table("Whole documents, one by one", ["reader", "document", "made by", "format"],
            r => r.Case.Selection == CopySelection.All && IsMain(r)
                ? [r.Reader, r.Case.Source, r.Case.Program, r.Format] : null);
        Table("Partial selections, by kind of selection", ["reader", "selection", "made by", "format"],
            r => r.Case.Selection != CopySelection.All && IsMain(r)
                ? [r.Reader, kinds[(r.Case.Source, r.Case.Selection)], r.Case.Program, r.Format] : null);
        return report.ToString();

        // Only the copies that every reader has, or a reader would gain from a hard one that it left out. The control has none of them.
        void Compare(string title, Func<CopyResult, bool> wanted)
        {
            var chosen = results.Where(r => r.Reader != Control && wanted(r)).ToList();
            var readers = chosen.Select(r => r.Reader).Distinct().Count();
            var shared = chosen.GroupBy(r => r.Case).Where(c => c.Select(r => r.Reader).Distinct().Count() == readers).Select(c => c.Key).ToHashSet();
            Table(title, ["document", "reader"], r => wanted(r) && (r.Reader == Control || shared.Contains(r.Case)) ? [documents[r.Case.Source], r.Reader] : null);
        }

        void Table(string title, string[] columns, Func<CopyResult, string[]?> keyOf)
        {
            var rows = results.Select(r => (Key: keyOf(r), Result: r)).Where(r => r.Key != null)
                .GroupBy(r => string.Join(" | ", r.Key!), r => r.Result).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            if (rows.Count == 0) return;
            var measures = Enum.GetValues<CopyMeasure>();
            report.Append(CultureInfo.InvariantCulture, $"\n## {title}\n\n| {string.Join(" | ", columns.Concat(measures.Select(m => m.ToString())))} |\n");
            report.Append('|').Insert(report.Length, "---|", columns.Length).Insert(report.Length, "---:|", measures.Length).Append('\n');
            foreach (var row in rows)
            {
                report.Append(CultureInfo.InvariantCulture, $"| {row.Key} |");
                foreach (var measure in measures) report.Append(' ').Append(Cell(row.Where(r => r.Measure == measure).ToList())).Append(" |");
                report.Append('\n');
            }
        }

        string Cell(IReadOnlyList<CopyResult> cell)
        {
            if (Sum(cell) is not { } score) return "–";
            var text = Percent(score);
            if (earlier == null) return text;
            var before = earlier.Where(e => cell.Any(r => Same(r, e))).ToList();
            var change = Sum(cell.Where(r => before.Any(e => Same(r, e)))) - Sum(before);
            return change is { } c && Math.Abs(c) >= 0.0005 ? $"{text} ({(c * 100).ToString("+0.0;-0.0", CultureInfo.InvariantCulture)})" : text;
        }

        static bool Same(CopyResult a, CopyResult b) =>
            (a.Reader, a.Case, a.Format, a.Measure) == (b.Reader, b.Case, b.Format, b.Measure);

        static double? Sum(IEnumerable<CopyResult> cell) =>
            cell.Aggregate(default(CopyCount), (sum, r) => sum + r.Count).Score;
    }

    /// <summary>
    /// What the comparison goes by, of the formats that a reader copies. RTF comes before HTML because LibreOffice restarts some
    /// lists when it opens HTML, and Pages opens no HTML.
    /// </summary>
    public static string MainFormat(IEnumerable<string> formats)
    {
        var all = formats.ToHashSet();
        return new[] { "rtf", "html", "txt" }.First(all.Contains);
    }

    /// <summary>Rounded down, so that 100 means that nothing at all was wrong.</summary>
    private static string Percent(double score) =>
        (Math.Floor(score * 1000 + 1e-6) / 10).ToString("0.0", CultureInfo.InvariantCulture);
}
