using Excise.Content.Text;

namespace Excise.App.Models;

/// <summary>What the reader searches for.</summary>
/// <param name="Rules">The rules the text is matched by. A regular expression takes only the case rule.</param>
internal readonly record struct DocumentSearchQuery(
    string Text,
    bool UseRegex,
    MatchRules Rules);
