using System.Collections.Generic;
using Excise.App.Services;
using Excise.Core.Redaction;
using Excise.Core.Text;

namespace Excise.App.Models;

/// <summary>
/// A searched text with the rules it was found by (#2563). Marks made from it are applied by term, with
/// these rules, whatever the find bar or the Apply dialog says by then. Each rule is its own value here,
/// not one <see cref="MatchRules"/>, because the file that recovers unsaved work stores this record.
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
            : new SearchTerm(query.Text.Trim(), query.Rules.CaseSensitive, query.Rules.WholeWord,
                query.Rules.Separators.HyphenAsSpace, query.Rules.Separators.AllowNoSeparator,
                query.Rules.Separators.IgnoreAccents, query.Rules.Separators.WordForms);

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
            if (CaseSensitive) rules.Add(Strings.MatchCase);
            if (WholeWord) rules.Add(Strings.WholeWords2);
            if (!HyphenAsSpace) rules.Add(Strings.ExactHyphens);
            if (ClosedCompounds) rules.Add(Strings.WithoutSpaces);
            if (!IgnoreAccents) rules.Add(Strings.ExactAccents);
            if (WordForms) rules.Add(Strings.WordForms);
            return string.Join(", ", rules);
        }
    }
}
