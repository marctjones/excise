namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// The wording of a recovery channel's shortfall (#2365): what it could not
/// read, so the report says "partial" instead of "nothing found".
/// </summary>
internal static class RecoveryIncomplete
{
    /// <summary>"3 page(s) not examined (content would not parse; first: page 2)".</summary>
    internal static string Pages(IReadOnlyList<int> pages, string why)
        => $"{pages.Count} page(s) not examined ({why}; first: page {pages[0]})";
}
