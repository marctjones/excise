using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>
/// Where a field's pictures act (XFA 3.3 p152-166), each through the one engine <see cref="XfaPicture"/>:
/// <list type="bullet">
/// <item>the merge reads the data file's text through the <c>bind</c> picture into the canonical value
/// (<see cref="Canonical"/>, p176, p163 Rule 2), which the Form DOM, FormCalc and the generated
/// widget's <c>/V</c> hold (decision 19);</item>
/// <item>the drawing writes the canonical value through the <c>format</c> picture
/// (<see cref="Display"/>, p164 Rule 3, p165 Rule 4);</item>
/// <item>a fill writes the user's value into the data file through the bind picture
/// (<see cref="XfaBindPicture"/>).</item>
/// </list>
/// The prevailing locale is the picture's own, else the nearest <c>locale</c> attribute of the field or
/// an enclosing container, else the ambient en_US (p153); its definition comes from the form's
/// <c>localeSet</c> (<see cref="XfaLocaleSet"/>).
/// </summary>
internal static class XfaFieldPictures
{
    /// <summary>The picture of <paramref name="container"/> (<c>bind</c>, <c>format</c>, <c>ui</c>, <c>validate</c>); null when it has none.</summary>
    public static XfaPicture? Picture(XElement field, string container)
        => XfaPicture.Parse(field.Child(container)?.Child("picture")?.Value, ImpliedCategory(field));

    /// <summary>The prevailing locale name of <paramref name="element"/>; null for the ambient locale.</summary>
    public static string? Locale(XElement element)
    {
        foreach (var e in element.AncestorsAndSelf())
        {
            if (e.Attr("locale") is { } name && !string.IsNullOrWhiteSpace(name))
                return name.Trim() == "ambient" ? null : name.Trim();
        }
        return null;
    }

    /// <summary>The category a bare picture of the field takes from its value type or widget (p1157).</summary>
    public static XfaPictureCategory? ImpliedCategory(XElement field)
    {
        var content = field.Child("value")?.Elements().FirstOrDefault()?.Name.LocalName;
        return content switch
        {
            "date" => XfaPictureCategory.Date,
            "time" => XfaPictureCategory.Time,
            "dateTime" => XfaPictureCategory.DateTime,
            "integer" or "decimal" or "float" => XfaPictureCategory.Num,
            "text" => XfaPictureCategory.Text,
            _ => UiKind(field) switch
            {
                "numericEdit" => XfaPictureCategory.Num,
                "dateTimeEdit" => XfaPictureCategory.Date,
                "textEdit" => XfaPictureCategory.Text,
                _ => null,
            },
        };
    }

    private static string? UiKind(XElement field)
        => field.Child("ui")?.Elements().FirstOrDefault(w => w.Name.LocalName is not ("extras" or "picture"))?.Name.LocalName;

    /// <summary>
    /// The canonical value of a field whose data file holds <paramref name="dataText"/> (p176): the text
    /// read through the bind picture when it matches; otherwise the text itself, taken as canonical
    /// (p156, p163 Rule 2). In a numeric field a non-numeric string is zero (p156).
    /// </summary>
    public static string Canonical(XElement field, string dataText)
    {
        var value = dataText;
        if (Picture(field, "bind") is { IsSupported: true } bind
            && bind.TryParse(dataText, XfaLocaleSet.Of(field), Locale(field), out var canonical))
        {
            value = canonical;
        }
        if (UiKind(field) == "numericEdit" && value.Trim().Length > 0 && !XfaNumber.TryParseCanonical(value, out _))
            value = "0";
        return value;
    }

    /// <summary>
    /// The text drawn for the canonical <paramref name="value"/> of <paramref name="field"/> (p164 Rule 3):
    /// through the <c>format</c> picture; when the value does not fit it, through the locale's default
    /// picture for its type (p156); without a format picture, the defaults of Rule 4 (p165). Otherwise the
    /// canonical text. The null value draws nothing unless a <c>null{}</c> clause says otherwise (Rule 4A).
    /// </summary>
    public static string Display(XElement field, string? value)
    {
        var canonical = value ?? string.Empty;
        var locales = XfaLocaleSet.Of(field);
        var locale = Locale(field);
        if (Picture(field, "format") is { IsSupported: true } format)
        {
            if (format.TryFormat(canonical, locales, locale, out var text))
                return text;
            if (canonical.Length == 0)
                return string.Empty;
        }
        if (canonical.Length == 0)
            return string.Empty;
        return DefaultDisplay(field, canonical, locales, locale) ?? canonical;
    }

    /// <summary>Rule 4 (p165): date, time and date-time values in the locale's default (medium) picture; decimals with its radix.</summary>
    private static string? DefaultDisplay(XElement field, string canonical, XfaLocaleSet locales, string? locale)
    {
        var content = field.Child("value")?.Elements().FirstOrDefault()?.Name.LocalName;
        string? picture = content switch
        {
            "date" => "date.med{}",
            "time" => "time.med{}",
            // p165: the default date and time pictures "separated with a T".
            "dateTime" => "date.med{}'T'time.med{}",
            _ => null,
        };
        if (picture != null)
            return XfaPicture.Parse(picture)!.TryFormat(canonical, locales, locale, out var text) ? text : null;
        if (content is "decimal" or "float" && XfaNumber.TryParseCanonical(canonical, out _)
            && locales.Resolve(locale) is { } resolved)
        {
            // "Separators are not inserted": only the radix is localized.
            return canonical.Trim().Replace(".", resolved.Decimal, StringComparison.Ordinal);
        }
        return null;
    }
}

/// <summary>
/// A field's bind picture as a fill writes a user value through it (#2019, #2029; XFA 3.3 p176: "When the
/// data is saved to a file, the bind picture is used in the reverse direction to convert the data from
/// canonical format into local format"). The user's text is read through the field's <c>ui</c> picture,
/// then the bind picture (p163 Rule 2: input that matches neither is canonical), and the canonical value
/// is written in the bind picture's local form. A value the bind picture cannot write is refused, never
/// stored as typed.
/// </summary>
internal sealed class XfaBindPicture
{
    private readonly XElement _field;
    private readonly XfaPicture _bind;
    private readonly XfaPicture? _ui;

    private XfaBindPicture(XElement field, XfaPicture bind, XfaPicture? ui)
    {
        _field = field;
        _bind = bind;
        _ui = ui is { IsSupported: true } ? ui : null;
    }

    /// <summary>The picture text as the template holds it.</summary>
    public string Source => _bind.Source;

    /// <summary>The field's bind picture when excise can apply it; null when it has none or cannot (see <see cref="Problem"/>).</summary>
    public static XfaBindPicture? TryCreate(XElement field)
    {
        var bind = XfaFieldPictures.Picture(field, "bind");
        if (bind == null || Problem(field) != null)
            return null;
        return new XfaBindPicture(field, bind, XfaFieldPictures.Picture(field, "ui"));
    }

    /// <summary>Why the field's bind picture cannot be applied; null when it can or there is none.</summary>
    public static string? Problem(XElement field)
    {
        var bind = XfaFieldPictures.Picture(field, "bind");
        if (bind == null)
            return null;
        if (bind.Unsupported is { } reason)
            return reason;
        var locales = XfaLocaleSet.Of(field);
        if (locales.Resolve(XfaFieldPictures.Locale(field)) == null)
            return $"its locale '{XfaFieldPictures.Locale(field)}' is not defined in the form";
        if (bind.ExplicitLocales.FirstOrDefault(l => locales.Resolve(l) == null) is { } missing)
            return $"its locale '{missing}' is not defined in the form";
        return null;
    }

    /// <summary>
    /// The data text for a user value. Empty input is the null value and stays empty. False, with the
    /// reason, when the value is not one the bind picture can write.
    /// </summary>
    public bool TryLocalize(string input, out string data, out string error)
    {
        data = string.Empty;
        error = string.Empty;
        if (input.Length == 0)
            return true;
        var locales = XfaLocaleSet.Of(_field);
        var locale = XfaFieldPictures.Locale(_field);

        string canonical;
        if (_ui != null && _ui.TryParse(input, locales, locale, out var fromUi))
            canonical = fromUi;
        else if (_bind.TryParse(input, locales, locale, out var fromBind))
            canonical = fromBind;
        else
            canonical = input;

        // The written text must read back as the same value: a number the picture would round is refused.
        if (canonical.Length > 0 && _bind.TryFormat(canonical, locales, locale, out data)
            && _bind.TryParse(data, locales, locale, out var readBack) && SameValue(canonical, readBack))
        {
            return true;
        }
        data = string.Empty;
        error = _bind.ValueCategory switch
        {
            XfaPictureCategory.Date => $"the value must be a date written as the form writes it ({Source}) or YYYY-MM-DD",
            XfaPictureCategory.Time => $"the value must be a time written as the form writes it ({Source}) or HH:MM:SS",
            XfaPictureCategory.Num => $"the value must be a number that fits the form's picture {Source}",
            _ => $"the value does not fit the form's picture {Source}",
        };
        return false;
    }

    private static bool SameValue(string a, string b)
    {
        if (a == b)
            return true;
        if (XfaNumber.TryParseCanonical(a, out var x) && XfaNumber.TryParseCanonical(b, out var y))
            return x.Negative == y.Negative && x.Integer == y.Integer && x.Fraction.TrimEnd('0') == y.Fraction.TrimEnd('0');
        return XfaDateTimeValue.TryParseCanonical(a, out var d1, out var t1) && XfaDateTimeValue.TryParseCanonical(b, out var d2, out var t2)
            && d1 == d2 && t1 == t2;
    }
}
