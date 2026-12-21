namespace Excise.App.Models;

/// <summary>
/// Immutable location and preview for one document-search result.
/// </summary>
internal sealed class SearchMatch
{
    public int PageIndex { get; init; }
    public int PageNumber => PageIndex + 1;
    public string MatchedText { get; init; } = string.Empty;
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public string Context { get; init; } = string.Empty;

    /// <summary>What a screen reader says for the row in the results list (#2472).</summary>
    public string AccessibleName => $"{MatchedText}, page {PageNumber}: {Context}";
}
