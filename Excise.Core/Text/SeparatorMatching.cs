namespace Excise.Core.Text;

/// <summary>
/// How a separator INSIDE a search or redaction term matches the text, and
/// whether accents are ignored (<see cref="IgnoreAccents"/>). Search, annotation
/// search and term redaction read the same value through <see cref="TermMatch"/>,
/// so what search shows is what redaction removes.
/// </summary>
/// <remarks>
/// <para>A separator is a space or a hyphen (after
/// <see cref="MatchingNormalization.Fold"/>: en dash, em dash and minus read as a
/// hyphen, every whitespace run as one space; U+2010 and U+2011 count as
/// hyphens here too). Only a run of separators BETWEEN two other characters of
/// the term is affected: a term with no separator (<c>opensource</c>) and a
/// leading or trailing hyphen (<c>co-</c>) match literally under every setting.</para>
/// <para><see cref="HyphenAsSpace"/>: the run matches any run of separators in the
/// text, so <c>open source</c> and <c>open-source</c> each find <c>open source</c>,
/// <c>open-source</c>, <c>open–source</c>, <c>open—source</c> and a hyphenated wrap
/// (<c>open-</c> ending one line, <c>source</c> the next).</para>
/// <para><see cref="AllowNoSeparator"/>: the run may also match nothing, so both
/// also find the closed compound <c>opensource</c>. Off by default: it lets
/// <c>pen nest</c> match inside <c>pennest</c>.</para>
/// </remarks>
/// <param name="HyphenAsSpace">A hyphen and a space in the term match each other (default on).</param>
/// <param name="AllowNoSeparator">A separator in the term also matches no separator (default off).</param>
/// <param name="IgnoreAccents">The term and the text are compared without the combining
/// accents of Latin, Greek and Cyrillic letters (<see cref="MatchingKey"/>), in both
/// directions: <c>cafe</c> finds <c>café</c> and <c>café</c> finds <c>cafe</c> (default on).
/// It has nothing to do with separators; it travels with them because every matcher
/// that takes the separator rule must take it too.</param>
/// <param name="IgnoreSeparators">Besides what the rule finds without it, the term's letters
/// with every separator left out of the term and the text, as a whole run in the raw text:
/// <c>SECRET</c> finds <c>S E C R E T</c> and <c>K E S T R E L</c> finds <c>KESTREL</c>, but a
/// removed <c>Lee</c> does not re-form from <c>single entry</c> (#2246; see <see cref="TermMatch.Holds"/>). For the checks that decide a term
/// is GONE and for scrubbing carriers with text an area mark captured: both read text
/// whose spaces come from a word-break heuristic. Never for search, where it would let
/// <c>pen nest</c> match <c>pennest</c>.</param>
/// <param name="WordForms">#2067: a one-word term also matches the whole words that are English
/// forms of it (<see cref="EnglishWordForms"/>): <c>goose</c> finds <c>geese</c>, <c>burn</c> finds
/// <c>burnt</c> and <c>burning</c>, <c>went</c> finds <c>go</c>. Forms match as whole words and in
/// any case, whatever the case and whole-word rules say; the term itself still matches under
/// them. Off by default everywhere. Like accents, it travels with the separator rule so that
/// every matcher that takes the rule takes it too.</param>
internal readonly record struct SeparatorMatching(
    bool HyphenAsSpace, bool AllowNoSeparator, bool IgnoreAccents = false, bool IgnoreSeparators = false,
    bool WordForms = false)
{
    /// <summary>This rule with <see cref="WordForms"/> off: the term alone, as the rule finds it.</summary>
    public SeparatorMatching WithoutWordForms => this with { WordForms = false };

    /// <summary>This rule with <see cref="IgnoreSeparators"/> on: the one space-insensitive comparison (#2246).</summary>
    public SeparatorMatching IgnoringSeparators => this with { IgnoreSeparators = true };

    /// <summary>Separators and accents match only themselves: the behaviour before these options.</summary>
    public static SeparatorMatching Exact => default;

    /// <summary>The default everywhere: a hyphen and a space match each other; no closed compounds; accents ignored.</summary>
    public static SeparatorMatching Default => new(HyphenAsSpace: true, AllowNoSeparator: false, IgnoreAccents: true);

    /// <summary>True when a separator in the term matches only itself.</summary>
    public bool IsExact => !HyphenAsSpace && !AllowNoSeparator;
}
