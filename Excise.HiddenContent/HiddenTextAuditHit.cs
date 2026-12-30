using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>One hidden-text audit hit from <see cref="PageContentWalk"/>.</summary>
/// <param name="IsScanText">The searchable text of a scanned page, with no dark box over it (#1669).</param>
internal sealed record HiddenTextAuditHit(string Text, PdfRectangle Area, string HiddenBy, PdfRectangle? ObstructionBox, bool IsScanText = false)
{
    /// <summary>The words one by one. Empty for the text of a scan.</summary>
    public IReadOnlyList<HiddenWord> Words { get; init; } = [];

    /// <summary>What covers the text is white or nearly white, so nothing shows where it is.</summary>
    public bool IsUnderWhite { get; init; }
}

/// <summary>A word of a hidden passage.</summary>
/// <param name="Area">From the end of the word before it on its line, so that the words of a line leave no gaps.</param>
/// <param name="Cover">What lies over it, when that is known.</param>
internal sealed record HiddenWord(string Text, PdfRectangle Area, PdfRectangle? Cover);
