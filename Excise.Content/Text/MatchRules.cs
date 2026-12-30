namespace Excise.Content.Text;

/// <summary>
/// The rules a term is matched by, as one value from the request to the match. Search, redaction and the
/// checks after it all take this value, so a rule added here reaches every one of them and they cannot
/// disagree about what a match is (#2871).
/// </summary>
/// <remarks>
/// No rule has a default, so a caller that leaves one out does not compile. A caller that has to match
/// more loosely than it was asked to says so with one of the methods below.
/// </remarks>
/// <param name="CaseSensitive">Letters match only in the same case; otherwise case is folded (<see cref="MatchingKey"/>).</param>
/// <param name="WholeWord">Only a hit with a non-word character or the text's edge on both sides counts (#1052).</param>
/// <param name="Separators">The separator, accent and word-form rules.</param>
internal readonly record struct MatchRules(bool CaseSensitive, bool WholeWord, SeparatorMatching Separators)
{
    /// <summary>The text exactly as written, also inside a word.</summary>
    public static MatchRules Literal => new(CaseSensitive: true, WholeWord: false, SeparatorMatching.Exact);

    /// <summary>What search and redaction use unless the user chooses otherwise: any case, inside words too.</summary>
    public static MatchRules Default => new(CaseSensitive: false, WholeWord: false, SeparatorMatching.Default);

    // Methods, not properties: a record prints its properties, and one that returns its own type never ends.

    /// <summary>These rules in any case.</summary>
    public MatchRules InAnyCase() => this with { CaseSensitive = false };

    /// <summary>These rules for whole words only.</summary>
    public MatchRules AsWholeWord() => this with { WholeWord = true };

    /// <summary>These rules inside words too.</summary>
    public MatchRules InsideWords() => this with { WholeWord = false };

    /// <summary>These rules with <see cref="SeparatorMatching.WordForms"/> off: the term alone, as they find it.</summary>
    public MatchRules WithoutWordForms() => this with { Separators = Separators with { WordForms = false } };

    /// <summary>These rules with <see cref="SeparatorMatching.IgnoreSeparators"/> on: the one space-insensitive comparison (#2246).</summary>
    public MatchRules IgnoringSeparators() => this with { Separators = Separators with { IgnoreSeparators = true } };

    /// <summary>These rules with <see cref="SeparatorMatching.IgnoreSeparators"/> off.</summary>
    public MatchRules KeepingSeparators() => this with { Separators = Separators with { IgnoreSeparators = false } };
}
