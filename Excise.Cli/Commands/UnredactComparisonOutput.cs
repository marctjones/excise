using Excise.Core.Redaction.Recovery;

namespace Excise.Cli.Commands;

/// <summary>Prints what <c>excise unredact --compare</c> found.</summary>
internal static class UnredactComparisonOutput
{
    public static void Write(UnredactComparison comparison, TextWriter output)
    {
        var other = Path.GetFileName(comparison.OtherFile);
        output.WriteLine($"COMPARED WITH {other} — {comparison.PagesCompared} page(s) compared.");
        WriteNotCompared("this file", comparison.NotCompared, output);
        WriteNotCompared(other, comparison.NotComparedInOther, output);

        if (comparison.HiddenHere.Count == 0 && comparison.HiddenInOther.Count == 0)
        {
            output.WriteLine(comparison.PagesCompared > 0
                ? "  Neither file shows text that the other one hides, on the pages compared."
                : "  Nothing could be compared, so this says nothing about either file.");
            return;
        }

        WriteFindings("this file", other, comparison.HiddenHere, output);
        WriteFindings(other, "this file", comparison.HiddenInOther, output);
    }

    private static void WriteFindings(
        string hides, string has, IReadOnlyList<UnredactComparedText> findings, TextWriter output)
    {
        var read = findings.Where(finding => finding.IsRead).ToList();
        if (read.Count > 0)
            output.WriteLine($"  ✗ READ — hidden in {hides}, still in {has} ({read.Count}):");
        foreach (var finding in read)
            output.WriteLine($"      {Where(finding)}: \"{finding.Text}\"");

        var guesses = findings.Where(finding => !finding.IsRead).ToList();
        if (guesses.Count > 0)
            output.WriteLine($"  ~ GUESSES — {has} has this text where {hides} shows none, but it may not be what was removed ({guesses.Count}):");
        foreach (var finding in guesses)
            output.WriteLine($"      {Where(finding)}: \"{finding.Text}\" ({string.Join("; ", finding.Doubts)})");
    }

    private static string Where(UnredactComparedText finding) =>
        finding.Page == finding.OtherPage ? $"page {finding.Page}" : $"page {finding.Page} (page {finding.OtherPage} there)";

    private static void WriteNotCompared(string file, IReadOnlyList<UncomparedPage> pages, TextWriter output)
    {
        foreach (var group in pages.GroupBy(page => page.Reason))
            output.WriteLine($"  ⚠ not compared in {file}, {group.Key}: page(s) {Ranges(group.Select(page => page.PageNumber))}");
    }

    /// <summary>1-3, 7</summary>
    private static string Ranges(IEnumerable<int> pages)
    {
        var ranges = new List<(int First, int Last)>();
        foreach (var page in pages)
        {
            if (ranges.Count > 0 && ranges[^1].Last == page - 1) ranges[^1] = (ranges[^1].First, page);
            else ranges.Add((page, page));
        }
        return string.Join(", ", ranges.Select(range => range.First == range.Last ? $"{range.First}" : $"{range.First}-{range.Last}"));
    }
}
