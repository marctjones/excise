namespace Excise.Content.Text.Search;

/// <summary>
/// Which gaps of a line without a blank read as a space in the text that is searched.
/// </summary>
/// <remarks>
/// <see cref="Words"/> says where a word ends. A gap near that bar can be meant either way, and a term may be typed
/// either way, so the text is searched with the fewest and the most spaces too: "DEXare" and "DEX are" both find a
/// phrase that pdfTeX set with narrow gaps (#2242), and both are removed.
/// </remarks>
internal enum WordSpacing
{
    /// <summary>Only gaps that can't be inside a word (<see cref="PageLines.IsInferredWordGapAt"/>).</summary>
    Fewest,

    /// <summary>The gaps between words (<see cref="Excise.Content.Text.WordSpaces"/>), as copied text and word lists have them.</summary>
    Words,

    /// <summary>Every gap that can be a word space (<see cref="PageLines.IsLooseWordGapAt"/>).</summary>
    Most,
}
