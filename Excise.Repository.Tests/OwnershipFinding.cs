namespace Excise.Repository.Tests;

internal enum FindingKind
{
    FileLines,
    TypeLines,
    FunctionLines,
    PartialFiles,
    MixedOwnership,
}

/// <summary>One measurement that crossed a stated threshold.</summary>
internal sealed record OwnershipFinding(
    FindingKind Kind,
    string Key,
    string Subject,
    int Measure,
    int Threshold,
    string Detail)
{
    public string Line =>
        $"{Kind}: {Subject} is {Measure} (threshold {Threshold}). {Detail}";
}
