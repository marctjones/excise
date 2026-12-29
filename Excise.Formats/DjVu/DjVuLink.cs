using System.Globalization;
using System.Text;

namespace Excise.Formats.DjVu;

/// <summary>
/// A link on a page, from its annotations (8.3.4.2). Left and Bottom count pixels from the bottom left of the
/// page as it is shown, after it is turned. A link that is not a rectangle has the box around it.
/// </summary>
public sealed record DjVuLink(string Url, string Comment, int Left, int Bottom, int Width, int Height)
{
    internal static IReadOnlyList<DjVuLink> ReadAll(string annotations)
    {
        var links = new List<DjVuLink>();
        foreach (var item in new Parser(annotations).ReadItems(0))
        {
            if (item is List<object> { Count: >= 4 } list && list[0] is "maparea" && FromArea(list) is { } link)
                links.Add(link);
        }
        return links;
    }

    private static DjVuLink? FromArea(List<object> area)
    {
        var url = area[1] switch
        {
            string text => text,
            List<object> { Count: >= 2 } list when list[0] is "url" => list[1] as string ?? "",
            _ => "",
        };
        if (url.Length == 0 || area[3] is not List<object> { Count: >= 5 } shape || shape[0] is not string kind)
            return null;

        var numbers = new List<int>();
        foreach (var value in shape.Skip(1))
        {
            if (value is not string text || !int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                return null;
            numbers.Add(number);
        }
        var comment = area[2] as string ?? "";
        switch (kind)
        {
            case "rect" or "oval" or "text":
                return new DjVuLink(url, comment, numbers[0], numbers[1], numbers[2], numbers[3]);
            case "poly" or "line":
                var xs = numbers.Where((_, i) => i % 2 == 0).ToList();
                var ys = numbers.Where((_, i) => i % 2 == 1).ToList();
                return new DjVuLink(url, comment, xs.Min(), ys.Min(), xs.Max() - xs.Min(), ys.Max() - ys.Min());
            default:
                return null;
        }
    }

    /// <summary>Reads the parenthesized notation: an item is a string or a list of items. Mistakes are passed over.</summary>
    private sealed class Parser(string text)
    {
        private int _at;

        public List<object> ReadItems(int depth)
        {
            var items = new List<object>();
            while (_at < text.Length)
            {
                var c = text[_at];
                if (c == ')')
                {
                    _at++;
                    if (depth > 0)
                        return items;
                }
                else if (c == '(')
                {
                    _at++;
                    if (depth >= DjVuLimits.Depth)
                        throw new DjVuFormatException("The annotations of this DjVu page are nested too deeply.");
                    items.Add(ReadItems(depth + 1));
                }
                else if (c == '"')
                {
                    _at++;
                    items.Add(ReadQuoted());
                }
                else if (char.IsWhiteSpace(c) || c == '\0')
                {
                    _at++;
                }
                else
                {
                    var start = _at;
                    while (_at < text.Length && !char.IsWhiteSpace(text[_at]) && text[_at] is not ('(' or ')' or '"' or '\0'))
                        _at++;
                    items.Add(text[start.._at]);
                }
            }
            return items;
        }

        private string ReadQuoted()
        {
            var value = new StringBuilder();
            while (_at < text.Length && text[_at] != '"')
            {
                // The only escape the reference defines is \". Any other backslash stands for itself.
                if (text[_at] == '\\' && _at + 1 < text.Length && text[_at + 1] == '"')
                    _at++;
                value.Append(text[_at++]);
            }
            _at++;
            return value.ToString();
        }
    }
}
