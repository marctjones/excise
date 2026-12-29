namespace Excise.XfaJavaScript;

/// <summary>The characters one place in a pattern takes, as ranges in order.</summary>
internal sealed class JsCharSet
{
    private static readonly Lazy<Dictionary<char, char[]>> SameLetter = new(FindSameLetters);

    public static readonly JsCharSet Digit = new([('0', '9')], negated: false);
    public static readonly JsCharSet Word = new([('0', '9'), ('A', 'Z'), ('_', '_'), ('a', 'z')], negated: false);
    public static readonly JsCharSet Space = new(
        Enumerable.Range(0, 0x10000).Select(c => (char)c).Where(c => JsNumberText.IsSpace(c) || JsLexer.IsLineEnd(c)).Select(c => (c, c)), negated: false);
    public static readonly JsCharSet NotLineEnd = new([('\n', '\n'), ('\r', '\r'), ('\u2028', '\u2029')], negated: true);

    private readonly (char From, char To)[] _ranges;
    private readonly bool _negated;

    public JsCharSet(IEnumerable<(char From, char To)> ranges, bool negated)
    {
        var joined = new List<(char From, char To)>();
        foreach (var range in ranges.OrderBy(r => r.From))
        {
            if (joined.Count > 0 && range.From <= joined[^1].To + 1)
                joined[^1] = (joined[^1].From, (char)Math.Max(joined[^1].To, range.To));
            else
                joined.Add(range);
        }
        _ranges = [.. joined];
        _negated = negated;
    }

    /// <summary>The ranges of the set, or of all it leaves out.</summary>
    public IEnumerable<(char From, char To)> Ranges(bool opposite)
    {
        if (_negated == opposite) return _ranges;
        var gaps = new List<(char, char)>();
        var next = 0;
        foreach (var (from, to) in _ranges)
        {
            if (from > next) gaps.Add(((char)next, (char)(from - 1)));
            next = to + 1;
        }
        if (next <= char.MaxValue) gaps.Add(((char)next, char.MaxValue));
        return gaps;
    }

    public bool Has(char c, bool ignoreCase)
    {
        var inside = Contains(c);
        if (!inside && ignoreCase && SameLetter.Value.TryGetValue(Fold(c), out var others)) inside = Array.Exists(others, Contains);
        return inside != _negated;
    }

    private bool Contains(char c)
    {
        int low = 0, high = _ranges.Length - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (c < _ranges[middle].From) high = middle - 1;
            else if (c > _ranges[middle].To) low = middle + 1;
            else return true;
        }
        return false;
    }

    /// <summary>
    /// The letter that stands for a letter's capital and small form (ECMAScript 5.1, 15.10.2.8). A letter outside ASCII
    /// never stands for one inside it, and one whose capital is two letters stands for itself.
    /// </summary>
    public static char Fold(char c)
    {
        var upper = char.ToUpperInvariant(c);
        return upper < 128 && c >= 128 ? c : upper;
    }

    private static Dictionary<char, char[]> FindSameLetters() => Enumerable.Range(0, 0x10000).Select(c => (char)c)
        .GroupBy(Fold).Where(g => g.Skip(1).Any()).ToDictionary(g => g.Key, g => g.ToArray());
}
