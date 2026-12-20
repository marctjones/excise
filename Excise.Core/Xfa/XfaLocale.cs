using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>
/// One resolved locale of the picture-clause engine (#2019, #2033): the names, patterns and symbols a
/// picture reads (XFA 3.3 "Locale Set Specification", p943 ff). Never the machine's culture: the root
/// locale is the spec's en_US (p154 "the root locale, which is always fully specified and is equivalent
/// to en_US"), and the form's <c>localeSet</c> packet overrides it property by property.
/// </summary>
internal sealed class XfaLocale
{
    public required string Name { get; init; }
    public required IReadOnlyList<string> MonthNames { get; init; }
    public required IReadOnlyList<string> MonthAbbr { get; init; }
    /// <summary>Sunday first, as the localeSet lists them.</summary>
    public required IReadOnlyList<string> DayNames { get; init; }
    public required IReadOnlyList<string> DayAbbr { get; init; }
    public required IReadOnlyList<string> Meridiem { get; init; }
    public required IReadOnlyList<string> Eras { get; init; }
    public required IReadOnlyDictionary<string, string> DatePatterns { get; init; }
    public required IReadOnlyDictionary<string, string> TimePatterns { get; init; }
    public required IReadOnlyDictionary<string, string> NumberPatterns { get; init; }
    public required string Decimal { get; init; }
    public required string Grouping { get; init; }
    public required string Percent { get; init; }
    public required string Minus { get; init; }
    public required string CurrencySymbol { get; init; }
    public required string CurrencyIsoName { get; init; }

    /// <summary>The root locale. Values as Adobe's en_US definition writes them (the Ohio form carries it).</summary>
    public static readonly XfaLocale Root = new()
    {
        Name = "en_US",
        MonthNames = new[] { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" },
        MonthAbbr = new[] { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" },
        DayNames = new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" },
        DayAbbr = new[] { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" },
        Meridiem = new[] { "AM", "PM" },
        Eras = new[] { "BC", "AD" },
        DatePatterns = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["full"] = "EEEE, MMMM D, YYYY",
            ["long"] = "MMMM D, YYYY",
            ["med"] = "MMM D, YYYY",
            ["short"] = "M/D/YY",
        },
        TimePatterns = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["full"] = "h:MM:SS A Z",
            ["long"] = "h:MM:SS A Z",
            ["med"] = "h:MM:SS A",
            ["short"] = "h:MM A",
        },
        NumberPatterns = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["numeric"] = "z,zz9.zzz",
            ["currency"] = "$z,zz9.99|($z,zz9.99)",
            ["percent"] = "z,zz9%",
        },
        Decimal = ".",
        Grouping = ",",
        Percent = "%",
        Minus = "-",
        CurrencySymbol = "$",
        CurrencyIsoName = "USD",
    };

    /// <summary>This locale with the properties <paramref name="definition"/> (a localeSet <c>locale</c>) supplies.</summary>
    public XfaLocale Overlay(XElement definition, string name)
    {
        var calendar = definition.Child("calendarSymbols");
        return new XfaLocale
        {
            Name = name,
            MonthNames = List(calendar, "monthNames", "month", abbr: false, 12) ?? MonthNames,
            MonthAbbr = List(calendar, "monthNames", "month", abbr: true, 12) ?? MonthAbbr,
            DayNames = List(calendar, "dayNames", "day", abbr: false, 7) ?? DayNames,
            DayAbbr = List(calendar, "dayNames", "day", abbr: true, 7) ?? DayAbbr,
            Meridiem = List(calendar, "meridiemNames", "meridiem", abbr: false, 2) ?? Meridiem,
            Eras = List(calendar, "eraNames", "era", abbr: false, 2) ?? Eras,
            DatePatterns = Named(definition.Child("datePatterns"), "datePattern", DatePatterns),
            TimePatterns = Named(definition.Child("timePatterns"), "timePattern", TimePatterns),
            NumberPatterns = Named(definition.Child("numberPatterns"), "numberPattern", NumberPatterns),
            Decimal = Symbol(definition.Child("numberSymbols"), "numberSymbol", "decimal") ?? Decimal,
            Grouping = Symbol(definition.Child("numberSymbols"), "numberSymbol", "grouping") ?? Grouping,
            Percent = Symbol(definition.Child("numberSymbols"), "numberSymbol", "percent") ?? Percent,
            Minus = Symbol(definition.Child("numberSymbols"), "numberSymbol", "minus") ?? Minus,
            CurrencySymbol = Symbol(definition.Child("currencySymbols"), "currencySymbol", "symbol") ?? CurrencySymbol,
            CurrencyIsoName = Symbol(definition.Child("currencySymbols"), "currencySymbol", "isoname") ?? CurrencyIsoName,
        };
    }

    private static string[]? List(XElement? calendar, string listName, string itemName, bool abbr, int count)
    {
        var list = calendar?.ChildrenNamed(listName).FirstOrDefault(l => (l.Attr("abbr") == "1") == abbr);
        var items = list?.ChildrenNamed(itemName).Select(i => i.Value).ToArray();
        return items != null && items.Length == count ? items : null;
    }

    private static IReadOnlyDictionary<string, string> Named(XElement? group, string itemName, IReadOnlyDictionary<string, string> inherited)
    {
        if (group == null)
            return inherited;
        var result = new Dictionary<string, string>(inherited, StringComparer.Ordinal);
        foreach (var item in group.ChildrenNamed(itemName))
        {
            if (item.Attr("name") is { Length: > 0 } name)
                result[name] = item.Value;
        }
        return result;
    }

    private static string? Symbol(XElement? group, string itemName, string name)
        => group?.ChildrenNamed(itemName).FirstOrDefault(s => s.Attr("name") == name)?.Value;
}

/// <summary>
/// The locales a form can use: its <c>localeSet</c> packet over the root locale (XFA 3.3 p153-158). A
/// partial definition inherits from the more generic names (<c>fr_CA</c> from <c>fr</c>, then the root).
/// A name the packet does not define, other than English, resolves to null: excise carries no locale
/// database, and formatting a French form with US symbols would draw wrong text.
/// </summary>
internal sealed class XfaLocaleSet
{
    private static readonly ConditionalWeakTable<XElement, XfaLocaleSet> Attached = new();
    private static readonly XfaLocaleSet Empty = new(null);

    private readonly Dictionary<string, XElement> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XfaLocale?> _resolved = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public XfaLocaleSet(XElement? localeSet)
    {
        if (localeSet == null)
            return;
        foreach (var locale in localeSet.ChildrenNamed("locale"))
        {
            if (locale.Attr("name") is { Length: > 0 } name)
                _definitions.TryAdd(Normalize(name), locale);
        }
    }

    /// <summary>
    /// Records <paramref name="localeSet"/> for the resolved template tree whose root is
    /// <paramref name="templateRoot"/>, so every element of it finds the form's locales.
    /// </summary>
    public static void Attach(XElement templateRoot, XElement? localeSet)
        => Attached.AddOrUpdate(templateRoot, new XfaLocaleSet(localeSet));

    /// <summary>The locale set of the template tree <paramref name="element"/> belongs to; the root locale only when none was attached.</summary>
    public static XfaLocaleSet Of(XElement element)
    {
        var root = element;
        while (root.Parent != null)
            root = root.Parent;
        return Attached.TryGetValue(root, out var set) ? set : Empty;
    }

    /// <summary>The ambient locale: excise has no system locale to use, so the spec's default, en_US (p153).</summary>
    public const string Ambient = "en_US";

    /// <summary>The locale named <paramref name="name"/>; null when neither the form nor the root defines it.</summary>
    public XfaLocale? Resolve(string? name)
    {
        var key = Normalize(string.IsNullOrWhiteSpace(name) || name.Trim() == "ambient" ? Ambient : name);
        lock (_gate)
        {
            if (_resolved.TryGetValue(key, out var cached))
                return cached;
            var resolved = Build(key);
            _resolved[key] = resolved;
            return resolved;
        }
    }

    private XfaLocale? Build(string key)
    {
        // Most generic first: "fr", "fr_CA", "fr_CA_x".
        var parts = key.Split('_');
        var chain = new List<string>();
        for (int i = 1; i <= parts.Length; i++)
            chain.Add(string.Join('_', parts.Take(i)));

        bool english = parts[0] == "en";
        if (!english && !chain.Any(_definitions.ContainsKey))
            return null;

        var locale = XfaLocale.Root;
        foreach (var name in chain)
        {
            if (_definitions.TryGetValue(name, out var definition))
                locale = locale.Overlay(definition, name);
        }
        return locale;
    }

    private static string Normalize(string name) => name.Trim().Replace('-', '_').ToLowerInvariant();
}
