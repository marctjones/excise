using System.Globalization;
using System.Text.RegularExpressions;

namespace Excise.Content.Text.Search;

/// <summary>
/// The amounts and dates in the redacted text, found again where a file writes them another way (#2764):
/// <c>529,87</c> on an invoice page is <c>529.87</c> in its XML, and <c>05.03.2018</c> is <c>20180305</c>.
/// </summary>
internal sealed partial class WrittenValues
{
    private readonly HashSet<decimal> _amounts = [];
    private readonly HashSet<DateOnly> _dates = [];

    public WrittenValues(IEnumerable<string> terms)
    {
        foreach (var term in terms)
        {
            var dates = Dates(term).ToList();
            foreach (var date in dates) _dates.UnionWith(date.Readings);

            var whole = Bare().Match(term) is { Success: true } bare ? bare.Groups[1].Value : null;
            foreach (var (start, end, readings) in Numbers(term, longestOnly: true))
            {
                if (dates.Any(d => start < d.End && end > d.Start)) continue;
                var written = term[start..end];
                // Next to other words a whole number is not an amount: "Main Street 15".
                if (written == whole || HasSeparator(written))
                    _amounts.UnionWith(readings);
                // "2 529,87" can be one number or a quantity and an amount.
                if (written.LastIndexOfAny(Spaces) is var space and >= 0)
                    _amounts.UnionWith(Read(written[(space + 1)..]).Where(_ => HasSeparator(written[(space + 1)..])));
            }
        }
    }

    /// <summary>Looks for these values, however <paramref name="amount"/> and <paramref name="date"/> are written (#2762).</summary>
    public WrittenValues(decimal? amount, DateOnly? date)
    {
        if (amount is { } a) _amounts.Add(Math.Abs(a));
        if (date is { } d) _dates.Add(d);
    }

    public bool IsEmpty => _amounts.Count == 0 && _dates.Count == 0;

    /// <summary>Where <paramref name="text"/> writes one of the values, in order and not overlapping. A plain whole number is not one: see <see cref="HoldsWholeNumber"/>.</summary>
    public List<(int Start, int End)> Find(string text, bool isMarkup)
    {
        var found = new List<(int Start, int End)>();
        if (IsEmpty) return found;
        if (_dates.Count > 0)
            found.AddRange(Dates(text).Where(d => d.Readings.Any(_dates.Contains)).Select(d => (d.Start, d.End)));
        if (_amounts.Count > 0)
            found.AddRange(Numbers(text, longestOnly: false)
                .Where(n => HasSeparator(text[n.Start..n.End]) && n.Readings.Any(_amounts.Contains))
                .Select(n => (n.Start, n.End)));

        var instructions = isMarkup ? Instruction().Matches(text).Select(m => (m.Index, End: m.Index + m.Length)).ToList() : [];
        var result = new List<(int Start, int End)>();
        foreach (var span in found.OrderBy(s => s.Start).ThenByDescending(s => s.End))
        {
            if (result.Count > 0 && span.Start < result[^1].End) continue;
            if (instructions.Any(i => span.Start >= i.Index && span.End <= i.End)) continue; // version="1.0"
            result.Add(span);
        }
        return result;
    }

    /// <summary>
    /// Does a whole number stand alone in <paramref name="text"/> and equal one of the amounts? <c>300</c> may be
    /// the redacted <c>300,00</c>, or a quantity.
    /// </summary>
    public bool HoldsWholeNumber(string text, bool isMarkup)
    {
        if (_amounts.Count == 0) return false;
        foreach (Match number in Digits().Matches(text))
        {
            if (number.Length > MaxDigits || !_amounts.Contains(decimal.Parse(number.ValueSpan, CultureInfo.InvariantCulture))) continue;
            if (StandsAlone(number.Index - 1) && StandsAlone(number.Index + number.Length)) return true;
        }
        return false;

        bool StandsAlone(int at) => at < 0 || at >= text.Length || char.IsWhiteSpace(text[at])
            || text[at] is '<' or '>' or '"' or '\'' or ',' or ';' or '[' or ']' or '{' or '}' or '-' or '+'
            || (text[at] == ':' && !isMarkup) // "...:100" ends the namespaces of an invoice
            || char.GetUnicodeCategory(text[at]) == UnicodeCategory.CurrencySymbol;
    }

    // ───────────────────────── numbers ─────────────────────────

    private const int MaxDigits = 20;
    private const int MaxGroups = 7;
    private static readonly char[] Spaces = [' ', '\u00A0', '\u202F', '\u2009'];

    [GeneratedRegex("[0-9]+")]
    private static partial Regex Digits();

    /// <summary>A number with nothing beside it but a sign, a percent sign and a currency.</summary>
    [GeneratedRegex(@"^\s*[-+−]?\s*(?:\p{Sc}|[A-Z]{3}|Euro)?\s*[-+−]?\s*([0-9][0-9.,'’ \u00A0\u202F\u2009]*?)\s*(?:\p{Sc}|[A-Z]{3}|Euro|%)?\s*-?\s*$")]
    private static partial Regex Bare();

    [GeneratedRegex(@"<\?.*?\?>", RegexOptions.Singleline)]
    private static partial Regex Instruction();

    private static bool IsNumberSeparator(char c) => c is '.' or ',' or '\'' or '’' || Spaces.Contains(c);

    private static bool HasSeparator(string number) => number.Any(IsNumberSeparator);

    /// <summary>The numbers of <paramref name="text"/>: from each group of digits on, the longest, or every one.</summary>
    private static IEnumerable<(int Start, int End, List<decimal> Readings)> Numbers(string text, bool longestOnly)
    {
        var groups = Digits().Matches(text);
        var next = 0;
        for (var first = 0; first < groups.Count; first++)
        {
            if (longestOnly && first < next) continue;
            var last = first;
            while (last + 1 < groups.Count && last - first + 1 < MaxGroups && Joined(groups[last], groups[last + 1]))
                last++;
            for (; last >= first; last--)
            {
                int start = groups[first].Index, end = groups[last].Index + groups[last].Length;
                var readings = Read(text[start..end]);
                if (readings.Count == 0) continue;
                var point = text[start..end].LastIndexOfAny(['.', ',']) is var p and >= 0 ? text[start + p] : '\0';
                if ((first > 0 && Joined(groups[first - 1], groups[first]) && !SplitsAt(text[start - 1], point))
                    || (last + 1 < groups.Count && Joined(groups[last], groups[last + 1]) && !SplitsAt(text[end], point)))
                    continue;
                yield return (start, end, readings);
                next = last + 1;
                if (longestOnly) break;
            }
        }

        bool Joined(Match a, Match b) => b.Index == a.Index + a.Length + 1 && IsNumberSeparator(text[b.Index - 1]);
        // A space, or the comma between two CSV fields. Not the points of 05.03.2018.
        static bool SplitsAt(char c, char point) => Spaces.Contains(c) || (c == ',' && point != ',');
    }

    /// <summary>What a written number can mean. <c>1.234</c> means two things, <c>05.03.2018</c> none.</summary>
    private static List<decimal> Read(string number)
    {
        if (number.Count(char.IsAsciiDigit) > MaxDigits) return [];
        var written = new string(number.Select(c => Spaces.Contains(c) ? ' ' : c == '’' ? '\'' : c).ToArray());
        var parts = written.Split('.', ',', '\'', ' ');
        var separators = written.Where(c => !char.IsAsciiDigit(c)).ToArray();
        if (parts.Any(p => p.Length == 0)) return [];
        if (separators.Length == 0) return [Value(written, "")];

        var readings = new List<decimal>();
        var last = separators[^1];
        var isGrouped = parts[0].Length <= 3 && parts[0] != "0";
        if (separators.Distinct().Count() == 1 && isGrouped && parts.Skip(1).All(p => p.Length == 3))
            readings.Add(Value(string.Concat(parts), ""));
        if (last is '.' or ',' && separators.Count(c => c == last) == 1
            && (separators.Length == 1
                || (separators[..^1].Distinct().Count() == 1 && isGrouped && parts[1..^1].All(p => p.Length == 3))))
            readings.Add(Value(string.Concat(parts[..^1]), parts[^1]));
        return readings;

        static decimal Value(string whole, string fraction) =>
            decimal.Parse(whole + "." + fraction + "0", CultureInfo.InvariantCulture);
    }

    // ───────────────────────── dates ─────────────────────────

    // English, German and French: the languages of the invoices this is for.
    private static readonly string[][] Months =
    [
        ["january", "jan", "januar", "jänner", "janvier", "janv"],
        ["february", "feb", "februar", "février", "fevrier", "févr", "fevr"],
        ["march", "mar", "märz", "maerz", "mrz", "mär", "mars"],
        ["april", "apr", "avril", "avr"],
        ["may", "mai"],
        ["june", "jun", "juni", "juin"],
        ["july", "jul", "juli", "juillet", "juil"],
        ["august", "aug", "août", "aout"],
        ["september", "sep", "sept", "septembre"],
        ["october", "oct", "oktober", "okt", "octobre"],
        ["november", "nov", "novembre"],
        ["december", "dec", "dezember", "dez", "décembre", "decembre", "déc"],
    ];

    [GeneratedRegex(@"(?<![0-9])(?:(?<y>[0-9]{4})(?<s>[-/.])\s?(?<b>[0-9]{1,2})\k<s>\s?(?<c>[0-9]{1,2})|(?<a>[0-9]{1,2})(?<s>[-/.])\s?(?<b>[0-9]{1,2})\k<s>\s?(?<y>[0-9]{4}|[0-9]{2})|(?<y>[0-9]{4})(?<b>[0-9]{2})(?<c>[0-9]{2})(?=(?:[0-9]{4}(?:[0-9]{2})?)?(?![0-9])))(?=(?:$|[^0-9]|(?<=[0-9]{8})[0-9]))")]
    private static partial Regex NumericDate();

    [GeneratedRegex(@"(?<![0-9])(?<d>[0-9]{1,2})(?:\.|st|nd|rd|th|er)?[\s-]+(?:of\s+|de\s+)?(?<m>\p{L}{3,9})\.?,?[\s-]+(?<y>[0-9]{4})(?![0-9])|(?<!\p{L})(?<m>\p{L}{3,9})\.?\s+(?<d>[0-9]{1,2})(?:st|nd|rd|th)?,?\s+(?<y>[0-9]{4})(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedDate();

    internal static IEnumerable<(int Start, int End, List<DateOnly> Readings)> Dates(string text)
    {
        foreach (Match m in NumericDate().Matches(text))
        {
            var readings = new List<DateOnly>();
            int Number(string group) => int.Parse(m.Groups[group].ValueSpan, CultureInfo.InvariantCulture);
            if (m.Groups["c"].Success)
                Add(Number("y"), Number("b"), Number("c"));
            else
                foreach (var year in m.Groups["y"].Length == 2 ? new[] { 1900 + Number("y"), 2000 + Number("y") } : [Number("y")])
                {
                    Add(year, Number("b"), Number("a"));
                    if (m.Groups["s"].Value != ".") Add(year, Number("a"), Number("b")); // 05/03 is March in one country and May in another
                }
            if (readings.Count > 0) yield return (m.Index, m.Index + m.Length, readings);

            void Add(int year, int month, int day)
            {
                if (year is >= 1900 and < 2200 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                    readings.Add(new DateOnly(year, month, day));
            }
        }
        foreach (Match m in NamedDate().Matches(text))
        {
            var month = Array.FindIndex(Months, names => names.Contains(m.Groups["m"].Value.ToLowerInvariant())) + 1;
            var year = int.Parse(m.Groups["y"].ValueSpan, CultureInfo.InvariantCulture);
            var day = int.Parse(m.Groups["d"].ValueSpan, CultureInfo.InvariantCulture);
            if (month > 0 && year is >= 1900 and < 2200 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                yield return (m.Index, m.Index + m.Length, [new DateOnly(year, month, day)]);
        }
    }
}
