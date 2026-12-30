using System.Text.Json;
using System.Text.RegularExpressions;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// Attached XML and JSON that a word was cut out of: a tag that no longer matches the one that closes it, or a record
/// that lacks a name the records beside it have.
/// </summary>
internal static partial class BrokenData
{
    [GeneratedRegex(@"<!--.*?-->|<!\[CDATA\[.*?\]\]>|<[!?][^>]*>|<(?<close>/?)(?<name>[^\s<>/=]*)(?<rest>[^<>]*)>", RegexOptions.Singleline)]
    private static partial Regex Tag();

    /// <summary>Tags found per file at most; a cut in every row of a table is one finding many times over.</summary>
    private const int MaxFindings = 50;

    internal static IEnumerable<BrokenText> Find(string text, int page)
    {
        var start = text.AsSpan().TrimStart();
        var found = start.StartsWith("<", StringComparison.Ordinal) ? InMarkup(text, page)
            : start.StartsWith("{", StringComparison.Ordinal) || start.StartsWith("[", StringComparison.Ordinal) ? InJson(text, page)
            : [];
        return found.DistinctBy(finding => (string.Join('\n', finding.Words), finding.Reason)).Take(MaxFindings);
    }

    /// <summary>The names of a data file, to compare with the other names of the PDF.</summary>
    internal static IEnumerable<string> NamesIn(string text) =>
        (text.AsSpan().TrimStart().StartsWith("<", StringComparison.Ordinal)
            ? Tag().Matches(text).Select(tag => tag.Groups["name"].Value)
            : JsonKey().Matches(text).Select(key => key.Groups[1].Value))
        .Where(name => name.Length > 0).Distinct(StringComparer.Ordinal);

    [GeneratedRegex(@"""([^""\\\r\n]{1,200})""\s*:")]
    private static partial Regex JsonKey();

    // ── XML and HTML ──────────────────────────────────────────────────

    private sealed record Element(string Name, int NameAt, Element? Parent)
    {
        public List<Element> Children { get; } = [];
    }

    private static List<BrokenText> InMarkup(string text, int page)
    {
        var found = new List<BrokenText>();
        var root = new Element("", 0, null);
        var open = root;
        foreach (Match tag in Tag().Matches(text))
        {
            var name = tag.Groups["name"];
            if (tag.Value[1] is '!' or '?') continue;
            if (tag.Groups["close"].Length == 0)
            {
                var element = new Element(name.Value, name.Index, open);
                open.Children.Add(element);
                if (!tag.Groups["rest"].Value.EndsWith('/') && !IsEmptyInHtml(name.Value)) open = element;
                continue;
            }

            if (open == root) continue;
            if (!open.Name.Equals(name.Value, StringComparison.Ordinal))
            {
                if (Compare(open.Name, open.NameAt, name.Value) is { } opening) found.Add(opening);
                else if (Compare(name.Value, name.Index, open.Name) is { } closing) found.Add(closing);
                else
                {
                    // HTML leaves elements open. Close up to the one this tag names, if there is one.
                    var match = open;
                    while (match != root && !match.Name.Equals(name.Value, StringComparison.OrdinalIgnoreCase)) match = match.Parent!;
                    if (match == root) continue;
                    open = match;
                }
            }
            open = open.Parent!;
        }
        found.AddRange(InRecords(page, root));
        return found;

        BrokenText? Compare(string left, int at, string whole)
        {
            if (IsHtml(left) && IsHtml(whole)) return null;
            return Missing(left, whole) is { } part
                ? new BrokenText("attached data", page, BrokenText.Around(text, at + part.At), $"the other tag of the pair is \"{whole}\"", [part.Word])
                : null;
        }
    }

    private static IEnumerable<BrokenText> InRecords(int page, Element root)
    {
        var parents = new Stack<Element>([root]);
        while (parents.TryPop(out var parent))
        {
            foreach (var child in parent.Children) parents.Push(child);
            foreach (var records in parent.Children.GroupBy(child => child.Name).Where(group => group.Count() > 1))
                foreach (var found in Odd(page, records.Select(record =>
                             record.Children.Select(child => child.Name).ToHashSet(StringComparer.Ordinal)).ToList()))
                    yield return found;
        }
    }

    /// <summary>The names of one record that no other has, where the record lacks a name that every other has and that holds it.</summary>
    private static IEnumerable<BrokenText> Odd(int page, List<HashSet<string>> records)
    {
        if (records.Count < 2) yield break;
        var counts = records.SelectMany(record => record).CountBy(name => name).ToDictionary();
        var common = counts.Where(name => name.Value == records.Count - 1).Select(name => name.Key).ToList();
        if (common.Count == 0) yield break;
        foreach (var record in records)
            foreach (var name in record.Where(name => counts[name] == 1))
                foreach (var whole in common.Where(whole => !record.Contains(whole)))
                    if (Missing(name, whole) is { } part)
                        yield return new BrokenText("attached data", page, BrokenText.Around(name, part.At),
                            $"the other records have \"{whole}\"", [part.Word]);
    }

    private static (string Word, int At)? Missing(string left, string whole) =>
        left.Length > 0 ? BrokenText.MissingPart(left, whole)
        : whole.Length >= BrokenText.MinWordLength ? (whole, 0) : null;

    private static readonly HashSet<string> HtmlNames = new("""
        a abbr address article aside audio b base blockquote body br button caption center cite code col colgroup dd del details
        div dl dt em embed fieldset figcaption figure font footer form frame frameset h1 h2 h3 h4 h5 h6 head header hr html i iframe
        img input ins kbd label legend li link main map mark menu meta nav noscript object ol optgroup option output p param pre
        section select small source span strong style sub summary sup table tbody td template textarea tfoot th thead time title tr
        track tt u ul var video wbr
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    private static bool IsHtml(string name) => HtmlNames.Contains(name);

    private static bool IsEmptyInHtml(string name) =>
        name.ToLowerInvariant() is "area" or "base" or "br" or "col" or "embed" or "hr" or "img" or "input" or "meta" or "param" or "source" or "wbr";

    // ── JSON ──────────────────────────────────────────────────────────

    private static List<BrokenText> InJson(string text, int page)
    {
        var found = new List<BrokenText>();
        try
        {
            using var json = JsonDocument.Parse(text);
            var values = new Stack<JsonElement>([json.RootElement]);
            while (values.TryPop(out var value))
            {
                if (value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in value.EnumerateObject()) values.Push(property.Value);
                }
                else if (value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in value.EnumerateArray()) values.Push(item);
                    var records = value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Select(item =>
                        item.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal)).ToList();
                    found.AddRange(Odd(page, records));
                }
            }
        }
        catch (JsonException)
        {
            // A cut number or a cut quote. Nothing in the file says what was there.
        }
        return found;
    }
}
