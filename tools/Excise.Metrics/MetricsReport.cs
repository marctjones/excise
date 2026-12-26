using System.Globalization;
using System.Text;

namespace Excise.Metrics;

/// <summary>
/// Writes the metrics report the repository suite lists. Current findings are
/// recorded. They do not fail the tool or the suite.
/// </summary>
internal static class MetricsReport
{
    public const string Header =
        "kind\tname\tlocation\tlines\tcyclomatic\tnesting\tparameters\toutside_types\thalstead_n1\thalstead_n2\thalstead_N1\thalstead_N2\thalstead_volume\thalstead_difficulty\thalstead_effort\tmaintainability";

    public static string Format(MetricsSnapshot snapshot, int worstCount = 15)
    {
        var text = new StringBuilder();
        text.AppendLine("# Code metrics");
        text.AppendLine();
        text.AppendLine("Shipping C# except LibJpeg. Measures are listed for review. Current findings do not fail the build.");
        text.AppendLine();
        text.AppendLine("Microsoft.CodeAnalysis.Metrics has no public API and does not report nesting, parameter count, or Halstead measures. This report uses a Roslyn syntax scan. Maintainability is Visual Studio's 0–100 index from Halstead volume, cyclomatic complexity, and lines.");
        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"Functions: {snapshot.Functions.Count}");
        text.AppendLine(CultureInfo.InvariantCulture, $"Types: {snapshot.Types.Count}");
        text.AppendLine(CultureInfo.InvariantCulture, $"Modules: {snapshot.Modules.Count}");
        text.AppendLine();
        AppendWorst(text, "Worst functions by maintainability", snapshot.Functions, worstCount, byMaintainability: true);
        AppendWorst(text, "Worst functions by cyclomatic complexity", snapshot.Functions, worstCount, byMaintainability: false);
        AppendWorst(text, "Worst types by maintainability", snapshot.Types, worstCount, byMaintainability: true);
        AppendWorst(text, "Worst types by cyclomatic complexity", snapshot.Types, worstCount, byMaintainability: false);
        AppendWorst(text, "Modules by maintainability", snapshot.Modules, snapshot.Modules.Count, byMaintainability: true);
        text.AppendLine("## All functions");
        text.AppendLine();
        text.AppendLine(Header);
        foreach (var row in snapshot.Functions)
            text.AppendLine(row.Line);
        text.AppendLine();
        text.AppendLine("## All types");
        text.AppendLine();
        text.AppendLine(Header);
        foreach (var row in snapshot.Types)
            text.AppendLine(row.Line);
        text.AppendLine();
        text.AppendLine("## All modules");
        text.AppendLine();
        text.AppendLine(Header);
        foreach (var row in snapshot.Modules)
            text.AppendLine(row.Line);
        return text.ToString();
    }

    public static IEnumerable<MetricRow> WorstByMaintainability(IReadOnlyList<MetricRow> rows, int count) =>
        rows.OrderBy(r => r.MaintainabilityIndex)
            .ThenByDescending(r => r.CyclomaticComplexity)
            .ThenByDescending(r => r.Lines)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .Take(count);

    public static IEnumerable<MetricRow> WorstByCyclomatic(IReadOnlyList<MetricRow> rows, int count) =>
        rows.OrderByDescending(r => r.CyclomaticComplexity)
            .ThenBy(r => r.MaintainabilityIndex)
            .ThenByDescending(r => r.Lines)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .Take(count);

    public static IReadOnlyList<string> ListingLines(MetricsSnapshot snapshot, int worstCount = 15)
    {
        var lines = new List<string>
        {
            $"functions: {snapshot.Functions.Count}",
            $"types: {snapshot.Types.Count}",
            $"modules: {snapshot.Modules.Count}",
        };
        foreach (var row in WorstByMaintainability(snapshot.Functions, worstCount))
            lines.Add("worst-function-mi\t" + row.Line);
        foreach (var row in WorstByCyclomatic(snapshot.Functions, worstCount))
            lines.Add("worst-function-cc\t" + row.Line);
        foreach (var row in WorstByMaintainability(snapshot.Types, worstCount))
            lines.Add("worst-type-mi\t" + row.Line);
        foreach (var row in WorstByCyclomatic(snapshot.Types, worstCount))
            lines.Add("worst-type-cc\t" + row.Line);
        foreach (var row in snapshot.Modules.OrderBy(m => m.MaintainabilityIndex).ThenBy(m => m.Name, StringComparer.Ordinal))
            lines.Add("module\t" + row.Line);
        return lines;
    }

    private static void AppendWorst(
        StringBuilder text,
        string title,
        IReadOnlyList<MetricRow> rows,
        int count,
        bool byMaintainability)
    {
        text.AppendLine("## " + title);
        text.AppendLine();
        text.AppendLine(Header);
        var worst = byMaintainability ? WorstByMaintainability(rows, count) : WorstByCyclomatic(rows, count);
        foreach (var row in worst)
            text.AppendLine(row.Line);
        text.AppendLine();
    }
}
