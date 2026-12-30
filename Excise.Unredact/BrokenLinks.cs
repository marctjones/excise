using System.Text.RegularExpressions;

namespace Excise.Core.Redaction.Recovery;

/// <summary>Link addresses that a word was cut out of, such as <c>irs.gov/-account</c>.</summary>
internal static partial class BrokenLinks
{
    /// <summary>A link of the file.</summary>
    /// <param name="Text">What the page shows on it, and its description.</param>
    internal readonly record struct Link(string Address, int PageNumber, Func<IReadOnlyList<string>> Text);

    [GeneratedRegex(@"(?:https?://|www\.)[^\s<>""')\]]+", RegexOptions.IgnoreCase)]
    internal static partial Regex Address();

    /// <param name="links">Every link of the file.</param>
    /// <param name="written">Addresses written in the file's text. Asked for only when a link is broken.</param>
    internal static IEnumerable<BrokenText> Find(IReadOnlyList<Link> links, Lazy<IReadOnlyList<string>> written)
    {
        foreach (var same in links.GroupBy(link => link.Address, StringComparer.Ordinal))
        {
            var address = same.Key;
            foreach (var (start, end, at) in Holes(address).DistinctBy(hole => hole.At))
            {
                var link = same.First();
                var elsewhere = links.Select(other => other.Address).Concat(written.Value).Distinct(StringComparer.Ordinal)
                    .Select(other => BrokenText.MissingPart(address, other, StringComparison.OrdinalIgnoreCase))
                    .OfType<(string Word, int At)>().Where(part => Math.Abs(part.At - at) <= 1).Select(part => part.Word).ToList();
                var shown = same.SelectMany(other => BrokenText.FromWords(address, start, end, at, other.Text()))
                    .Where(word => word.Length >= BrokenText.MinWordLength).ToList();
                // Some servers have folders that begin with an underscore.
                if (elsewhere.Count + shown.Count == 0 && at == start && address[at] == '_') continue;
                var reason = (elsewhere.Count, shown.Count) switch
                {
                    (0, 0) => "a separator has nothing beside it",
                    (0, _) => "from the text of the link",
                    (_, 0) => "from a whole address elsewhere in the file",
                    _ => "from a whole address elsewhere in the file and the text of the link",
                };
                yield return new BrokenText("link", link.PageNumber, BrokenText.Around(address, at), reason,
                    elsewhere.Concat(shown).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            }
        }
    }

    /// <summary>The holes in an address, each with the part between two slashes or other marks that it is in.</summary>
    private static IEnumerable<(int Start, int End, int At)> Holes(string address)
    {
        var scheme = address.IndexOf("://", StringComparison.Ordinal);
        if (scheme < 0)
        {
            const string mail = "mailto:";
            if (address.StartsWith(mail, StringComparison.OrdinalIgnoreCase) && address.IndexOf('@') is > 0 and var sign)
                foreach (var at in LocalPart(mail.Length, sign)) yield return (mail.Length, sign, at);
            yield break;
        }

        var host = scheme + 3;
        var path = address.IndexOfAny(['/', '?', '#'], host);
        if (path < 0) path = address.Length;
        if (path > host)
            foreach (var at in BrokenText.Holes(address, host, path, ".")) yield return (host, path, at);

        // After the question mark come codes, which end and begin with anything.
        var last = address.IndexOfAny(['?', '#'], path);
        if (last < 0) last = address.Length;
        for (var start = path + 1; start < last;)
        {
            var end = address.IndexOf('/', start, last - start);
            if (end < 0) end = last;
            if (end > start && address[start..end].Any(char.IsLetter))
                foreach (var at in BrokenText.Holes(address, start, end, "-_")) yield return (start, end, at);
            start = end + 1;
        }

        IEnumerable<int> LocalPart(int from, int to) => from == to ? [from] : BrokenText.Holes(address, from, to, ".-_");
    }
}
