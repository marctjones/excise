using System.Collections.Generic;
using Excise.App.Services;
using Excise.Core.Redaction;

namespace Excise.App.Models;

/// <summary>
/// A searched text with the rules it was found by (#2563). Marks made from it are applied by term, with
/// these rules, whatever the find bar or the Apply dialog says by then.
/// </summary>
internal sealed record SearchTerm(
    string Text,
    bool CaseSensitive = false,
    bool WholeWord = false,
    bool HyphenAsSpace = true,
    bool ClosedCompounds = false,
    bool IgnoreAccents = true,
    bool WordForms = false)
{
    /// <summary>The query as a term, or null when redaction cannot search it: nothing typed, or a pattern.</summary>
    public static SearchTerm? From(DocumentSearchQuery query) =>
        query.UseRegex || string.IsNullOrWhiteSpace(query.Text)
            ? null
            : new SearchTerm(query.Text.Trim(), query.CaseSensitive, query.WholeWords, query.HyphenAsSpace,
                query.MatchClosedCompounds, query.IgnoreAccents, query.MatchWordForms);

    /// <summary><paramref name="profile"/> with this term's matching rules.</summary>
    public RedactionOptions Options(RedactionOptions profile) => profile with
    {
        CaseSensitive = CaseSensitive,
        WholeWord = WholeWord,
        MatchHyphenAsSpace = HyphenAsSpace,
        MatchClosedCompounds = ClosedCompounds,
        IgnoreAccents = IgnoreAccents,
        MatchWordForms = WordForms,
    };

    /// <summary>The rules that differ from the defaults, to tell two groups of one word apart; empty for none.</summary>
    public string RulesText
    {
        get
        {
            var rules = new List<string>();
            if (CaseSensitive) rules.Add("match case");
            if (WholeWord) rules.Add("whole words");
            if (!HyphenAsSpace) rules.Add("exact hyphens");
            if (ClosedCompounds) rules.Add("without spaces");
            if (!IgnoreAccents) rules.Add("exact accents");
            if (WordForms) rules.Add("word forms");
            return string.Join(", ", rules);
        }
    }
}
