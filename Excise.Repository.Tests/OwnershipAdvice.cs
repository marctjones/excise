namespace Excise.Repository.Tests;

/// <summary>Compares a scan with the measures recorded last.</summary>
internal static class OwnershipAdvice
{
    /// <summary>The findings that are new, or measure more than <paramref name="recorded"/> says.</summary>
    public static List<string> Worse(IEnumerable<OwnershipFinding> findings, IReadOnlyDictionary<string, int> recorded)
    {
        var worse = new List<string>();
        foreach (var finding in findings)
        {
            var isKnown = recorded.TryGetValue(finding.Key, out var before);
            if (isKnown && finding.Measure <= before) continue;
            var oneJob = KnownOffenders.OneJob.Any(name => finding.Subject.Contains(name, StringComparison.Ordinal));
            worse.Add($"{(isKnown ? $"was {before}" : "new")}\t{(oneJob ? "still one job" : "review")}\t{finding.Line}");
        }

        return worse;
    }
}
