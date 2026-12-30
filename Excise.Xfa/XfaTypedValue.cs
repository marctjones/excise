using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>
/// What a person types in a field, read into the canonical value (#2636, #2638; XFA 3.3 p163 Rule 2). The
/// field's <c>ui</c> and <c>bind</c> pictures read it first; a number or a date is also read the way the field
/// shows it (its <c>format</c> picture, its locale's usual style) and in canonical form. Text nothing reads, and
/// a number that two readings take for different values ("1.234" in a German form), is refused, never guessed.
/// A thousands separator counts only where one belongs, so "1234,50" is never 123450.
/// </summary>
internal static partial class XfaTypedValue
{
    /// <summary>What the field holds: its bind picture's category, else its widget's and value's; null for plain text.</summary>
    public static XfaPictureCategory? Kind(XElement field)
        => XfaFieldPictures.Picture(field, "bind") is { IsSupported: true, ValueCategory: { } bound } ? bound
            : XfaFieldPictures.UiKind(field) switch
            {
                "numericEdit" => XfaPictureCategory.Num,
                "dateTimeEdit" when field.Child("value")?.Child("date") != null => XfaPictureCategory.Date,
                _ => null,
            };

    /// <summary>
    /// The canonical value of <paramref name="input"/>; false, with a sentence for the person, when it has none.
    /// <paramref name="held"/>: the text is a value the field held (undo, a row's own value), so canonical text is
    /// itself, whatever else it could be read as.
    /// </summary>
    public static bool TryRead(XElement field, string input, bool held, out string canonical, out string problem)
    {
        canonical = input;
        problem = string.Empty;
        if (input.Length == 0)
            return true;
        var kind = Kind(field);
        if (held && IsCanonical(kind, input))
            return true;
        var pictures = new Reader(field);
        switch (kind)
        {
            case XfaPictureCategory.Num:
                return TryReadNumber(field, pictures, input, out canonical, out problem);
            case XfaPictureCategory.Date:
                return TryReadDate(field, pictures, input, out canonical, out problem);
            default:
                canonical = pictures.Read("ui", input) ?? pictures.Read("bind", input) ?? input;
                return true;
        }
    }

    /// <summary>The two canonical texts are one value.</summary>
    public static bool SameValue(string a, string b)
    {
        if (a == b)
            return true;
        if (XfaNumber.TryParseCanonical(a, out var x) && XfaNumber.TryParseCanonical(b, out var y))
            return x.Negative == y.Negative && x.Integer == y.Integer && x.Fraction.TrimEnd('0') == y.Fraction.TrimEnd('0');
        return XfaDateTimeValue.TryParseCanonical(a, out var d1, out var t1) && XfaDateTimeValue.TryParseCanonical(b, out var d2, out var t2)
            && d1 == d2 && t1 == t2;
    }

    /// <summary><paramref name="text"/> is a canonical number or date, as <paramref name="kind"/> asks.</summary>
    public static bool IsCanonical(XfaPictureCategory? kind, string text) => kind switch
    {
        XfaPictureCategory.Num => XfaNumber.TryParseCanonical(text, out _),
        XfaPictureCategory.Date => XfaDateTimeValue.TryParseCanonical(text, out var date, out var time) && date != null && time == null,
        _ => false,
    };

    /// <summary>
    /// How to write a number in this field, for a hint or a refusal: "1234.5" with the locale's decimal sign, or
    /// "2026-12-31" where the field shows its digits in groups like that.
    /// </summary>
    public static string NumberExample(XElement field)
        => GroupedExample(field) ?? (IsWhole(field) ? "1234" : "1234" + (Locale(field)?.Decimal ?? ".") + "5");

    /// <summary>
    /// An example for a field whose <c>format</c> picture sets digits apart with marks, such as a date or a telephone
    /// number kept as a number (<c>num{zzzz-zz-zz}</c>, #2674); null for any other field.
    /// </summary>
    private static string? GroupedExample(XElement field)
    {
        if (XfaFieldPictures.Picture(field, "format") is not { IsSupported: true } picture
            || DigitGroups().Match(picture.Source) is not { Success: true } match)
        {
            return null;
        }
        var groups = match.Groups["digits"].Captures.Select(c => c.Length).ToList();
        var digits = groups is [4, 2, 2] ? "20261231" : string.Concat(Enumerable.Range(1, groups.Sum()).Select(i => (char)('0' + i % 10)));
        int next = 0;
        return string.Concat(match.Groups["body"].Value.Select(c => char.IsAsciiLetterOrDigit(c) ? digits[next++] : c));
    }

    /// <summary>How the field writes a date: "DD/MM/YYYY", or an example for a predefined picture; null when only YYYY-MM-DD is known.</summary>
    public static string? DateStyle(XElement field)
    {
        foreach (var container in new[] { "ui", "format", "bind" })
        {
            if (XfaFieldPictures.Picture(field, container) is not { IsSupported: true, ValueCategory: XfaPictureCategory.Date } picture)
                continue;
            var body = DateBody().Match(picture.Source);
            var style = body.Success ? body.Groups[1].Value
                : !picture.Source.Contains('{', StringComparison.Ordinal) ? picture.Source
                : picture.TryFormat("2026-12-31", XfaLocaleSet.Of(field), XfaFieldPictures.Locale(field), out var example) ? example
                : null;
            if (style != null)
                return style;
        }
        return null;
    }

    private static bool TryReadNumber(XElement field, Reader pictures, string input, out string canonical, out string problem)
    {
        canonical = string.Empty;
        problem = string.Empty;
        var locale = Locale(field);
        // A French form groups with a no-break space; a person types an ordinary one.
        var text = locale is { Grouping: [var mark] } && char.IsWhiteSpace(mark)
            ? AnySpace().Replace(input.Trim(), locale.Grouping)
            : input.Trim();

        var readings = new List<string>();
        void Add(string? reading)
        {
            if (reading != null && !readings.Any(r => SameValue(r, reading)))
                readings.Add(reading);
        }
        Add(pictures.Read("ui", input) ?? pictures.Read("ui", text));
        Add(pictures.Read("bind", input) ?? pictures.Read("bind", text));
        Add(XfaNumber.TryParseCanonical(text, out _) ? text : null);
        Add(locale == null ? null : ReadLocal(text, locale));
        if (readings.Count == 0)
            Add(pictures.Read("format", input) ?? pictures.Read("format", text));
        // A whole-number field settles "1.234" in a form that groups with points.
        if (readings.Count > 1 && IsWhole(field) && readings.Where(IsInteger).ToList() is { Count: > 0 } whole)
            readings = whole;

        if (readings.Count == 1)
        {
            canonical = readings[0];
            return true;
        }
        problem = readings.Count == 0
            ? $"this is not a number the field can read. Write it like {NumberExample(field)}"
            : $"this could mean {string.Join(" or ", readings.Select(r => Plain(r, locale)))}. Write it without a thousands separator, like {NumberExample(field)}";
        return false;
    }

    private static bool TryReadDate(XElement field, Reader pictures, string input, out string canonical, out string problem)
    {
        problem = string.Empty;
        foreach (var text in new[] { input, Padded(input.Trim()) })
        {
            // The ui picture is how the form says a person writes the date.
            if (pictures.Read("ui", text) is { } typed)
            {
                canonical = typed;
                return true;
            }
            if (IsCanonical(XfaPictureCategory.Date, text) && XfaDateTimeValue.TryParseCanonical(text, out _, out _))
            {
                canonical = text.Trim();
                return true;
            }
            var readings = new[] { pictures.Read("bind", text), pictures.Read("format", text) }.OfType<string>().Distinct().ToList();
            if (readings.Count == 0 && pictures.Read(XfaPicture.Parse("date.med{}")!, text) is { } usual)
                readings.Add(usual);
            if (readings.Count == 1)
            {
                canonical = readings[0];
                return true;
            }
            if (readings.Count > 1)
            {
                canonical = string.Empty;
                problem = $"this could mean {string.Join(" or ", readings)}. Write the date as YYYY-MM-DD";
                return false;
            }
        }
        canonical = string.Empty;
        problem = DateStyle(field) is { } style && style != "YYYY-MM-DD"
            ? $"this is not a date the field can read. Write it as {style} or YYYY-MM-DD"
            : "this is not a date the field can read. Write it as YYYY-MM-DD";
        return false;
    }

    /// <summary>A number as the locale writes it: an optional sign, digits grouped fully or not at all, its decimal sign.</summary>
    private static string? ReadLocal(string text, XfaLocale locale)
    {
        string g = Regex.Escape(locale.Grouping), d = Regex.Escape(locale.Decimal), m = Regex.Escape(locale.Minus);
        var grouped = locale.Grouping.Length == 0 || locale.Grouping == locale.Decimal
            ? string.Empty
            : $"[1-9][0-9]{{0,2}}(?:{g}[0-9]{{3}})+|[1-9][0-9]?(?:{g}[0-9]{{2}})+{g}[0-9]{{3}}|";
        var match = Regex.Match(text, $"^(?:(?<n>-|{m})|\\+)?(?<i>{grouped}[0-9]*)(?:{d}(?<f>[0-9]*))?$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        if (!match.Success || match.Groups["i"].Length + match.Groups["f"].Length == 0)
            return null;
        var integer = locale.Grouping.Length == 0
            ? match.Groups["i"].Value
            : match.Groups["i"].Value.Replace(locale.Grouping, string.Empty, StringComparison.Ordinal);
        var plain = integer + (match.Groups["f"].Length > 0 ? "." + match.Groups["f"].Value : string.Empty);
        return (match.Groups["n"].Success ? "-" : string.Empty) + (plain.StartsWith('.') ? "0" + plain : plain);
    }

    private static string Plain(string canonical, XfaLocale? locale)
        => canonical.Replace(".", locale?.Decimal ?? ".", StringComparison.Ordinal);

    private static bool IsWhole(XElement field) => field.Child("value")?.Child("integer") != null;

    private static bool IsInteger(string canonical)
        => XfaNumber.TryParseCanonical(canonical, out var number) && number.Fraction.All(c => c == '0');

    /// <summary>5/3/2026 as 05/03/2026: most pictures ask for two digits.</summary>
    private static string Padded(string text)
        => ShortDate().Replace(text, m => $"{m.Groups[1].Value.PadLeft(2, '0')}{m.Groups[2].Value}{m.Groups[3].Value.PadLeft(2, '0')}{m.Groups[2].Value}{m.Groups[4].Value}");

    private static XfaLocale? Locale(XElement field) => XfaLocaleSet.Of(field).Resolve(XfaFieldPictures.Locale(field));

    [GeneratedRegex(@"^date\{([^{}']+)\}")]
    private static partial Regex DateBody();

    [GeneratedRegex(@"^num\{(?<body>(?<digits>[9zZ8]+)(?:[-/ ](?<digits>[9zZ8]+))+)\}$")]
    private static partial Regex DigitGroups();

    [GeneratedRegex(@"[ \u00a0\u2007\u2009\u202f]")]
    private static partial Regex AnySpace();

    [GeneratedRegex(@"^([0-9]{1,2})([/.\-])([0-9]{1,2})\2([0-9]{4}|[0-9]{2})$")]
    private static partial Regex ShortDate();

    /// <summary>The field's pictures as readers of typed text; null when a picture is absent or does not match.</summary>
    private sealed class Reader(XElement field)
    {
        private readonly XfaLocaleSet _locales = XfaLocaleSet.Of(field);
        private readonly string? _locale = XfaFieldPictures.Locale(field);

        public string? Read(string container, string text)
            => XfaFieldPictures.Picture(field, container) is { } picture ? Read(picture, text) : null;

        public string? Read(XfaPicture picture, string text)
            => picture.TryParse(text, _locales, _locale, out var canonical, wholeGroups: true) && canonical.Length > 0 ? canonical : null;
    }
}
