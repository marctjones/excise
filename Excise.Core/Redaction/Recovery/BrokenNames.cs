namespace Excise.Core.Redaction.Recovery;

/// <summary>Names inside the file that a word was cut out of, such as the field <c>spouse__first</c>.</summary>
internal static class BrokenNames
{
    /// <summary>Names compared with each other. A long book has a name for every heading.</summary>
    private const int MaxNames = 5_000;

    /// <param name="Kind">What it names, as <see cref="BrokenText.Kind"/> has it.</param>
    /// <param name="Description">Text that describes the same thing, such as a field's tooltip.</param>
    internal readonly record struct Name(string Text, string Kind, int PageNumber, string? Description);

    /// <summary>
    /// The names with a hole that something in the file fills: a similar name, the description, or names built the same
    /// way. A hole alone says nothing, because many programs end names with an underscore.
    /// </summary>
    internal static IEnumerable<BrokenText> Find(IReadOnlyList<Name> names)
    {
        var all = names.Select(name => name.Text).Distinct(StringComparer.Ordinal).Take(MaxNames).ToList();
        var parts = new Lazy<List<string[]>>(() => all.Select(Split).ToList());
        foreach (var name in names.DistinctBy(name => name.Text).Take(MaxNames))
        {
            foreach (var at in BrokenText.Holes(name.Text, 0, name.Text.Length))
            {
                var reasons = new List<string>();
                var words = new List<string>();
                Add("from a similar name", all.Select(other => BrokenText.MissingPart(name.Text, other))
                    .OfType<(string Word, int At)>().Where(part => Math.Abs(part.At - at) <= 1).Select(part => part.Word));
                Add("from its description", BrokenText.FromWords(name.Text, 0, name.Text.Length, at, BrokenText.WordsOf(name.Description)));
                Add("from names built the same way", FromSiblings(name.Text, at, parts.Value));
                if (words.Count > 0)
                    yield return new BrokenText(name.Kind, name.PageNumber, BrokenText.Around(name.Text, at),
                        string.Join(" and ", reasons), words.Distinct(StringComparer.OrdinalIgnoreCase).ToList());

                void Add(string reason, IEnumerable<string> found)
                {
                    var before = words.Count;
                    words.AddRange(found.Where(word => word.Length >= BrokenText.MinWordLength));
                    if (words.Count > before) reasons.Add(reason);
                }
            }
        }
    }

    /// <summary>What other names have in the place of the hole, when the parts on both sides of it are the same.</summary>
    private static IEnumerable<string> FromSiblings(string name, int at, List<string[]> others)
    {
        var before = Split(name[..at]);
        var after = Split(name[at..]);
        if (before.Length == 0 || after.Length == 0) return [];
        return others
            .Where(other => other.Length == before.Length + after.Length + 1
                && other[before.Length + 1] == after[0] && other.AsSpan(before.Length + 1).SequenceEqual(after)
                && other.Take(before.Length).Zip(before).Count(pair => pair.First != pair.Second) <= 1)
            .Select(other => other[before.Length]).Where(word => word.Any(char.IsLetter));
    }

    private static string[] Split(string name) => name.Split(BrokenText.Separators, StringSplitOptions.RemoveEmptyEntries);
}
