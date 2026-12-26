namespace Excise.Metrics;

/// <summary>Halstead counts and the measures derived from them.</summary>
internal readonly record struct HalsteadMetrics(
    int DistinctOperators,
    int DistinctOperands,
    int TotalOperators,
    int TotalOperands)
{
    public int Vocabulary => DistinctOperators + DistinctOperands;
    public int Length => TotalOperators + TotalOperands;

    public double Volume =>
        Length == 0 || Vocabulary <= 1 ? 0 : Length * Math.Log(Vocabulary, 2);

    public double Difficulty =>
        DistinctOperands == 0 ? 0 : DistinctOperators / 2.0 * TotalOperands / DistinctOperands;

    public double Effort => Difficulty * Volume;
}

/// <summary>One function, type, or module and the measures the tool reports for it.</summary>
internal sealed record MetricRow(
    string Kind,
    string Name,
    string Location,
    int Lines,
    int CyclomaticComplexity,
    int NestingDepth,
    int ParameterCount,
    int OutsideTypes,
    HalsteadMetrics Halstead,
    int MaintainabilityIndex)
{
    public string Line =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{Kind}\t{Name}\t{Location}\t{Lines}\t{CyclomaticComplexity}\t{NestingDepth}\t{ParameterCount}\t{OutsideTypes}\t{Halstead.DistinctOperators}\t{Halstead.DistinctOperands}\t{Halstead.TotalOperators}\t{Halstead.TotalOperands}\t{Halstead.Volume:0.##}\t{Halstead.Difficulty:0.##}\t{Halstead.Effort:0.##}\t{MaintainabilityIndex}");
}

/// <summary>Functions, types, and modules measured in one scan.</summary>
internal sealed record MetricsSnapshot(
    IReadOnlyList<MetricRow> Functions,
    IReadOnlyList<MetricRow> Types,
    IReadOnlyList<MetricRow> Modules);
