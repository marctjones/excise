namespace Excise.Content.Text.Search;

/// <summary>
/// An occurrence of the term that a hyphen splits between two places that are not
/// a line and the next line of its block: <c>Ander-</c> at the foot of one column
/// and <c>son</c> at the head of the next. Excise doesn't match it and doesn't
/// remove it (#1372).
/// </summary>
/// <remarks>
/// <para>At a wrap within one block both halves are matched and removed; see
/// <see cref="PageTermSearch.FindMatches"/>. Elsewhere the two halves may be
/// unrelated text, so they stay and are REPORTED: a reviewer must not be told that
/// the document is clean while a reader that joins hyphenated words can read the term.</para>
///
/// <para>A hyphen INSIDE a line is content, not a wrap: <c>well-known</c> must
/// never be reported as <c>wellknown</c>.</para>
/// </remarks>
public sealed record HyphenatedTermCandidate(
    int PageNumber,
    string BeforeBreak,
    string AfterBreak)
{
    /// <summary>How the page reads, e.g. <c>"Ander-" / "son"</c>.</summary>
    public override string ToString() => $"\"{BeforeBreak}-\" / \"{AfterBreak}\"";
}

/// <summary>
/// An occurrence of a MULTI-WORD term split across a line break that is not
/// the next line of the same block — the page reads <c>…signed by Betty</c>
/// at the foot of one column and <c>Mary on behalf of…</c> at the head of the
/// next — so excise does not form the match and does not remove it (#1750,
/// #1791).
/// </summary>
/// <remarks>
/// <para>A term that wraps onto the next line of its block is matched and
/// removed from both lines; see
/// <see cref="PageTermSearch.FindMatches"/>. A continuation
/// that jumps up (the next column) or to the right (another column or cell) may
/// be the same phrase in reading order or unrelated text, and redacting across
/// columns is a defect too, so it is left in place and REPORTED: before #1750
/// such a term printed "Redacted 0 occurrence(s)" and exited 0 while it was
/// still fully readable.</para>
/// </remarks>
public sealed record WordWrapTermCandidate(
    int PageNumber,
    string BeforeBreak,
    string AfterBreak)
{
    /// <summary>How the page reads, e.g. <c>"...Betty" / "Mary..."</c>.</summary>
    public override string ToString() => $"\"{BeforeBreak}\" / \"{AfterBreak}\"";
}
