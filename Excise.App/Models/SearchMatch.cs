using Excise.Objects.Primitives;

namespace Excise.App.Models;

/// <summary>
/// Immutable location and preview for one document-search result. The position is the match's
/// box on its first line; a match that runs over a line break has <see cref="FurtherLines"/>.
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

    /// <summary>The boxes on the lines after the first (#2612); empty for a match on one line.</summary>
    public IReadOnlyList<PdfRectangle> FurtherLines { get; init; } = [];

    public string Context { get; init; } = string.Empty;

    /// <summary>Where in <see cref="Context"/> the match starts.</summary>
    public int ContextMatchStart { get; init; }

    public string ContextBefore => Context[..ContextMatchStart];
    public string ContextMatch => Context[ContextMatchStart..ContextMatchEnd];
    public string ContextAfter => Context[ContextMatchEnd..];

    private int ContextMatchEnd => Math.Min(Context.Length, ContextMatchStart + MatchedText.Length);

    /// <summary>What a screen reader says for the row in the results list (#2472).</summary>
    public string AccessibleName => UiText.Format(Strings.Page5, MatchedText, PageNumber, Context);
}
