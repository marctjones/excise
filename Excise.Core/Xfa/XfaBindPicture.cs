using System.Globalization;
using System.Text;

namespace Excise.Core.Xfa;

/// <summary>
/// The part of the bind picture language (XFA 3.3 p176-177, picture clauses p1145 ff) that a user value
/// can be written through without a locale (#2019, the subset S2 needs, #2029). A bind picture states the
/// format of the data in the Data DOM: "When the data is saved to a file, the bind picture is used in the
/// reverse direction to convert the data from canonical format into local format" (p176). Input that
/// matches the picture is taken as already local; any other input is canonical (p163 Rule 2) and is
/// localized through the picture. Input that is neither is refused, never stored as typed.
/// <list type="bullet">
/// <item><c>date{...}</c> with the symbols <c>YYYY</c>, <c>MM</c>, <c>DD</c> and literal punctuation:
/// canonical input is <c>YYYY-MM-DD</c> or <c>YYYYMMDD</c> (p156, p1045).</item>
/// <item><c>num{99..}</c>: only <c>9</c> digits; canonical input is a non-negative integer that fits,
/// written zero-padded.</item>
/// <item><c>text{99..}</c> with <c>|</c> alternatives (p159): only <c>9</c> digits; input matching an
/// alternative is kept verbatim.</item>
/// </list>
/// Every symbol in the subset is locale independent (ASCII digits, no month names, no grouping), so no
/// locale is read. Anything else (a locale in the clause, <c>num.integer{}</c>, <c>z</c>, <c>$</c>,
/// quoted literals, time pictures) is not supported and its field stays read-only.
/// </summary>
internal sealed class XfaBindPicture
{
    private enum Category
    {
        Date,
        Number,
        Text,
    }

    private readonly Category _category;
    private readonly IReadOnlyList<string> _patterns;

    private XfaBindPicture(Category category, IReadOnlyList<string> patterns, string source)
    {
        _category = category;
        _patterns = patterns;
        Source = source;
    }

    /// <summary>The picture text as the template holds it.</summary>
    public string Source { get; }

    /// <summary>The supported picture for <paramref name="picture"/>; null when it is outside the subset.</summary>
    public static XfaBindPicture? TryCreate(string? picture)
    {
        if (string.IsNullOrWhiteSpace(picture))
            return null;
        var source = picture.Trim();
        Category? category = null;
        var patterns = new List<string>();
        foreach (var alternative in source.Split('|'))
        {
            var clause = alternative.Trim();
            int open = clause.IndexOf('{');
            if (open <= 0 || !clause.EndsWith('}'))
                return null;
            var kind = clause[..open] switch
            {
                "date" => Category.Date,
                "num" => Category.Number,
                "text" => Category.Text,
                _ => (Category?)null,   // a locale "date(fr){...}", "num.integer{}", time...: not supported
            };
            if (kind == null || (category != null && category != kind))
                return null;
            category = kind;
            var body = clause[(open + 1)..^1];
            if (!Supported(kind.Value, body))
                return null;
            patterns.Add(body);
        }
        if (category == null || patterns.Count == 0)
            return null;
        // p159: alternatives are a canonicalization aid; dates and numbers in the corpus use one clause.
        if (category != Category.Text && patterns.Count != 1)
            return null;
        return new XfaBindPicture(category.Value, patterns, source);
    }

    private static bool Supported(Category category, string body)
    {
        if (body.Length == 0)
            return false;
        switch (category)
        {
            case Category.Number:
            case Category.Text:
                return body.All(c => c == '9');
            default:
            {
                // YYYY, MM and DD once each, separated by punctuation that is not a picture symbol.
                var rest = body;
                int year = 0, month = 0, day = 0;
                for (int i = 0; i < rest.Length;)
                {
                    if (string.CompareOrdinal(rest, i, "YYYY", 0, 4) == 0) { year++; i += 4; }
                    else if (string.CompareOrdinal(rest, i, "MM", 0, 2) == 0) { month++; i += 2; }
                    else if (string.CompareOrdinal(rest, i, "DD", 0, 2) == 0) { day++; i += 2; }
                    else if (rest[i] is '-' or '/' or '.' or ' ') i++;
                    else return false;
                }
                return year == 1 && month == 1 && day == 1;
            }
        }
    }

    /// <summary>
    /// The data text for a user value: the value itself when it matches the picture, else the canonical
    /// value localized through it. Empty input is the null value and stays empty. False, with the reason,
    /// for input that is neither.
    /// </summary>
    public bool TryLocalize(string input, out string data, out string error)
    {
        data = string.Empty;
        error = string.Empty;
        if (input.Length == 0)
            return true;
        switch (_category)
        {
            case Category.Text:
                if (_patterns.Any(p => p.Length == input.Length && input.All(char.IsAsciiDigit)))
                {
                    data = input;
                    return true;
                }
                error = $"the value must be {string.Join(" or ", _patterns.Select(p => p.Length.ToString(CultureInfo.InvariantCulture)).Distinct())} digits (bind picture {Source})";
                return false;

            case Category.Number:
            {
                var width = _patterns[0].Length;
                if (input.All(char.IsAsciiDigit) && input.TrimStart('0').Length <= width)
                {
                    var digits = input.TrimStart('0');
                    data = digits.PadLeft(width, '0');
                    return true;
                }
                error = $"the value must be a whole number of at most {width} digits (bind picture {Source})";
                return false;
            }

            default:
            {
                var pattern = _patterns[0];
                if (TryParseDate(input, pattern, out var date) || TryParseCanonicalDate(input, out date))
                {
                    data = FormatDate(date, pattern);
                    return true;
                }
                error = pattern == "YYYY-MM-DD"
                    ? $"the value must be a date written YYYY-MM-DD (bind picture {Source})"
                    : $"the value must be a date written {pattern} or YYYY-MM-DD (bind picture {Source})";
                return false;
            }
        }
    }

    private static bool TryParseCanonicalDate(string input, out DateOnly date)
    {
        date = default;
        return (input.Length == 10 && TryParseDate(input, "YYYY-MM-DD", out date))
            || (input.Length == 8 && TryParseDate(input, "YYYYMMDD", out date));
    }

    private static bool TryParseDate(string input, string pattern, out DateOnly date)
    {
        date = default;
        if (input.Length != pattern.Length)
            return false;
        int year = 0, month = 0, day = 0;
        for (int i = 0; i < pattern.Length;)
        {
            int width = string.CompareOrdinal(pattern, i, "YYYY", 0, 4) == 0 ? 4
                : string.CompareOrdinal(pattern, i, "MM", 0, 2) == 0 || string.CompareOrdinal(pattern, i, "DD", 0, 2) == 0 ? 2
                : 0;
            if (width == 0)
            {
                if (input[i] != pattern[i])
                    return false;
                i++;
                continue;
            }
            var digits = input.AsSpan(i, width);
            foreach (var c in digits)
            {
                if (!char.IsAsciiDigit(c))
                    return false;
            }
            int value = int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
            switch (pattern[i])
            {
                case 'Y': year = value; break;
                case 'M': month = value; break;
                default: day = value; break;
            }
            i += width;
        }
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;
        date = new DateOnly(year, month, day);
        return true;
    }

    private static string FormatDate(DateOnly date, string pattern)
    {
        var sb = new StringBuilder(pattern.Length);
        for (int i = 0; i < pattern.Length;)
        {
            if (string.CompareOrdinal(pattern, i, "YYYY", 0, 4) == 0)
            {
                sb.Append(date.Year.ToString("D4", CultureInfo.InvariantCulture));
                i += 4;
            }
            else if (string.CompareOrdinal(pattern, i, "MM", 0, 2) == 0)
            {
                sb.Append(date.Month.ToString("D2", CultureInfo.InvariantCulture));
                i += 2;
            }
            else if (string.CompareOrdinal(pattern, i, "DD", 0, 2) == 0)
            {
                sb.Append(date.Day.ToString("D2", CultureInfo.InvariantCulture));
                i += 2;
            }
            else
            {
                sb.Append(pattern[i++]);
            }
        }
        return sb.ToString();
    }
}
