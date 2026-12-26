using System.CommandLine;

namespace Excise.Cli.Commands;

/// <summary>How <c>excise redact</c> matches the term.</summary>
internal static class RedactCommandMatchOptions
{
    internal static (
        Option<bool> CaseSensitive,
        Option<bool> WholeWord,
        Option<bool> ExactSeparators,
        Option<bool> MatchClosedCompounds,
        Option<bool> MatchWordForms,
        Option<bool> ExactAccents) Build()
    {
        var caseSensitiveOption = new Option<bool>("--case-sensitive")
        {
            Description = "Match case exactly (default: case-insensitive)",
            DefaultValueFactory = _ => false,
        };
        var wholeWordOption = new Option<bool>("--whole-word")
        {
            Description = "Match whole words only: the term must be bounded by a non-word " +
                "character (or the start/end of the run) on both sides. Default is substring " +
                "matching, which is right for a case number inside a longer citation and wrong " +
                "for 'Lee' inside 'Sleeman' -- the tool does not guess, you choose (#1052). " +
                "Applies to page content AND the document-level carrier scrub.",
            DefaultValueFactory = _ => false,
        };
        var exactSeparatorsOption = new Option<bool>("--exact-separators")
        {
            Description = "Match a hyphen or a space inside the term only as itself. By default " +
                "they match each other, so 'open source' also removes 'open-source', " +
                "'open–source' and 'open—source' (and the reverse), as the GUI search finds " +
                "them. Applies to page content AND the document-level carrier scrub.",
            DefaultValueFactory = _ => false,
        };
        var matchClosedCompoundsOption = new Option<bool>("--match-closed-compounds")
        {
            Description = "Also match the term with no separator where it has a hyphen or a " +
                "space: 'open source' also removes 'opensource'. Off by default because it " +
                "can match across a word boundary ('pen nest' in 'pennest'). Combines with " +
                "--exact-separators ('open source' then removes 'open source' and 'opensource' only).",
            DefaultValueFactory = _ => false,
        };
        var matchWordFormsOption = new Option<bool>("--match-word-forms")
        {
            Description = "Also remove the other English forms of a one-word term, as whole " +
                "words in any case: 'goose' also removes 'geese', 'burn' also removes 'burnt' " +
                "and 'burning', 'went' also removes 'go' and 'gone' (#2067). Irregular forms come " +
                "from a table; regular ones from suffix rules, which can over-match ('numb' also " +
                "removes 'number', 'man' the surname 'Manning'). Off by default. Applies to page content AND the document-level carrier scrub.",
            DefaultValueFactory = _ => false,
        };
        var exactAccentsOption = new Option<bool>("--exact-accents")
        {
            Description = "Match an accented letter only as itself. By default accents are " +
                "ignored in the term and the text, so 'cafe' also removes 'café' (and 'café' " +
                "removes 'cafe'), as the GUI search finds them. Only the accents of Latin, " +
                "Greek and Cyrillic letters. Applies to page content AND the document-level carrier scrub.",
            DefaultValueFactory = _ => false,
        };
        return (caseSensitiveOption, wholeWordOption, exactSeparatorsOption, matchClosedCompoundsOption,
            matchWordFormsOption, exactAccentsOption);
    }
}
