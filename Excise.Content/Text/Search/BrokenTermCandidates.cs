namespace Excise.Content.Text.Search;

/// <summary>
/// An occurrence of the term that a line-end hyphen splits across two lines —
/// the page really reads <c>Ander-</c> / <c>son</c> — so excise never forms a
/// match and never removes it (#1372).
/// </summary>
/// <remarks>
/// <para><b>Reported, never silently removed.</b> A line-end hyphen splits a
/// word, not a phrase, and <c>well-</c> / <c>known</c> may be one hyphenated
/// word, so excise does not guess the join. This is the project's "surface,
/// don't guess" carrier policy applied to a matcher gap: the reviewer is TOLD
/// the occurrence is there and still present, rather than excise reporting
/// success over it. That silence is what let this class of leak sit undetected
/// — excise and mutool both keep the real hyphen and never form the match, so a
/// single-extractor check called the document clean while Poppler's
/// de-hyphenating reflow read the term straight out of it.</para>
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
