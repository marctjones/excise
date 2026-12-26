namespace Excise.Metrics;

/// <summary>
/// Visual Studio maintainability index, 0 to 100.
/// Formula: https://learn.microsoft.com/visualstudio/code-quality/code-metrics-maintainability-index-range-and-meaning
/// </summary>
internal static class Maintainability
{
    public static int Index(double halsteadVolume, int cyclomaticComplexity, int lines)
    {
        var volume = Math.Max(halsteadVolume, 1.0);
        var loc = Math.Max(lines, 1);
        var raw = 171.0
            - 5.2 * Math.Log(volume)
            - 0.23 * cyclomaticComplexity
            - 16.2 * Math.Log(loc);
        var scaled = Math.Max(0.0, raw) * 100.0 / 171.0;
        return (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
    }
}
