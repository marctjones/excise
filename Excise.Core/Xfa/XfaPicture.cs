using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Excise.Core.Xfa;

/// <summary>The category of a picture clause (XFA 3.3 p1155-1157, p1184-1185).</summary>
internal enum XfaPictureCategory
{
    Date,
    Time,
    DateTime,
    Num,
    Text,
    Null,
    Zero,
}

/// <summary>
/// The XFA picture-clause engine (XFA 3.3 chapter 26, "Picture Clause Specification", p1150-1185), shared by
/// every place a picture converts a value (#2019, #2033): the bind picture between the data file's local
/// text and the canonical value (p176), the format picture from the canonical value to the drawn text
/// (p164 Rule 3), the ui picture from what a user types to the canonical value (p163 Rule 2) and the
/// validate picture's format test (p382).
/// <para>Both directions only report match or no match. What a caller does on no match is its own
/// rule: the merge keeps the data text as canonical (p156, p163 Rule 2), the drawing falls back to the
/// locale's default picture and then to the canonical text (p156), a fill refuses the value.</para>
/// <para>Supported: compound and alternate clauses, explicit locales, the predefined clauses
/// (<c>date.med{}</c>, <c>num.currency{}</c>, ...; p1155), the standard date, time, numeric and text
/// symbols, <c>null{}</c> and <c>zero{}</c>. Not supported, so the whole picture is refused with
/// <see cref="Unsupported"/> set: Asian era and ideographic symbols, full-width symbols, the exponent
/// <c>E</c> and week-of-month <c>w</c>, and a bare picture whose category the field does not imply.</para>
/// </summary>
internal sealed class XfaPicture
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(200);

    [ThreadStatic] private static Action? t_checkpoint;
    [ThreadStatic] private static int t_work;

    /// <summary>
    /// Runs <paramref name="checkpoint"/> every 1024 steps of the engine's loops on this thread, and before
    /// each match, until the scope is disposed: a FormCalc <c>Format</c> or <c>Parse</c> call with a long
    /// picture observes the script's shared deadline inside the call (#1923). The checkpoint throws to stop.
    /// </summary>
    public static CheckpointScope WithCheckpoint(Action checkpoint)
    {
        var scope = new CheckpointScope(t_checkpoint);
        t_checkpoint = checkpoint;
        return scope;
    }

    internal readonly struct CheckpointScope : IDisposable
    {
        private readonly Action? _previous;
        public CheckpointScope(Action? previous) => _previous = previous;
        public void Dispose() => t_checkpoint = _previous;
    }

    /// <summary>One step of an engine loop: runs the checkpoint of <see cref="WithCheckpoint"/> every 1024 steps.</summary>
    internal static void Tick()
    {
        if (t_checkpoint != null && (++t_work & 1023) == 0)
            t_checkpoint();
    }

    private readonly List<List<Segment>> _alternatives;

    private XfaPicture(string source, List<List<Segment>> alternatives, string? unsupported)
    {
        Source = source;
        _alternatives = alternatives;
        Unsupported = unsupported;
    }

    /// <summary>The picture as the template writes it.</summary>
    public string Source { get; }

    /// <summary>Why the picture cannot be applied; null when it can.</summary>
    public string? Unsupported { get; }

    public bool IsSupported => Unsupported == null;

    /// <summary>The locales the picture names itself (<c>date(fr){...}</c>, p1158).</summary>
    public IEnumerable<string> ExplicitLocales
        => _alternatives.SelectMany(a => a).Select(s => s.Clause?.Locale).OfType<string>().Distinct(StringComparer.Ordinal);

    /// <summary>The category of the first alternative that is not <c>null{}</c> or <c>zero{}</c>; null when there is none.</summary>
    public XfaPictureCategory? ValueCategory
        => _alternatives.SelectMany(a => a).Select(s => s.Clause?.Category)
            .FirstOrDefault(c => c is not (null or XfaPictureCategory.Null or XfaPictureCategory.Zero));

    /// <summary>
    /// Reads <paramref name="source"/>. A picture with no category braces takes
    /// <paramref name="implied"/> (the field's value type, p1157), and is unsupported without one.
    /// Null for an empty picture.
    /// </summary>
    public static XfaPicture? Parse(string? source, XfaPictureCategory? implied = null)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;
        var text = source.Trim();
        var alternatives = new List<List<Segment>>();
        string? unsupported = null;
        foreach (var alternative in SplitAlternatives(text))
        {
            var segments = ReadAlternative(alternative, implied, ref unsupported);
            if (segments.Count > 0)
                alternatives.Add(segments);
        }
        if (alternatives.Count == 0)
            unsupported ??= "the picture is empty";
        return new XfaPicture(text, alternatives, unsupported);
    }

    // ----------------------------------------------------------------------------------- formatting

    /// <summary>
    /// Output formatting (localization): <paramref name="canonical"/> written through the first alternative
    /// it fits (p1159). An empty value is the null value: it formats only through a <c>null{}</c> clause.
    /// </summary>
    public bool TryFormat(string canonical, XfaLocaleSet locales, string? prevailingLocale, out string text)
    {
        text = string.Empty;
        if (!IsSupported)
            return false;
        bool isNull = canonical.Length == 0;
        bool isZero = !isNull && XfaNumber.TryParseCanonical(canonical, out var number) && number.IsZero;
        foreach (var alternative in _alternatives)
        {
            var kinds = alternative.Where(s => s.Clause != null).Select(s => s.Clause!.Category).ToList();
            if (kinds.Contains(XfaPictureCategory.Null) != isNull)
                continue;
            if (kinds.Contains(XfaPictureCategory.Zero) && !isZero)
                continue;
            if (TryFormatAlternative(alternative, canonical, locales, prevailingLocale, out text))
                return true;
        }
        text = string.Empty;
        return false;
    }

    private static bool TryFormatAlternative(
        List<Segment> segments, string canonical, XfaLocaleSet locales, string? prevailing, out string text)
    {
        var sb = new StringBuilder();
        text = string.Empty;
        foreach (var segment in segments)
        {
            XfaPicture.Tick();
            if (segment.Literal != null)
            {
                sb.Append(segment.Literal);
                continue;
            }
            var clause = segment.Clause!;
            var locale = locales.Resolve(clause.Locale ?? prevailing);
            if (locale == null)
                return false;
            foreach (var body in clause.Bodies(locale))
            {
                if (TryFormatClause(clause.Category, body, canonical, locale, out var part))
                {
                    sb.Append(part);
                    goto next;
                }
            }
            return false;
        next:;
        }
        text = sb.ToString();
        return true;
    }

    private static bool TryFormatClause(XfaPictureCategory category, string body, string canonical, XfaLocale locale, out string text)
    {
        text = string.Empty;
        switch (category)
        {
            case XfaPictureCategory.Null:
                // p1184: symbols of a null clause have no value to show; only its literals are written.
                if (!XfaNumberPicture.TryTokenize(body, out var nullTokens))
                    return false;
                text = string.Concat(nullTokens.Where(t => t.Kind == XfaNumberPicture.TokenKind.Literal).Select(t => t.Text));
                return true;
            case XfaPictureCategory.Zero:
            case XfaPictureCategory.Num:
                return XfaNumber.TryParseCanonical(canonical, out var number)
                    && XfaNumberPicture.TryFormat(body, number, locale, out text);
            case XfaPictureCategory.Text:
                return XfaTextPicture.TryFormat(body, canonical, out text);
            case XfaPictureCategory.Date:
                return XfaDateTimeValue.TryParseCanonical(canonical, out var date, out _)
                    && date != null && XfaDatePicture.TryFormat(body, date.Value, locale, out text);
            case XfaPictureCategory.Time:
                return XfaDateTimeValue.TryParseCanonical(canonical, out _, out var time)
                    && time != null && XfaTimePicture.TryFormat(body, time.Value, locale, out text);
            default:
                return false;
        }
    }

    // ------------------------------------------------------------------------------------- parsing

    /// <summary>
    /// Input parsing (canonicalization): <paramref name="input"/> read through the first alternative it
    /// matches (p1159). A match of a <c>null{}</c> clause is the null value, the empty string.
    /// <paramref name="wholeGroups"/> is for typed text (#2638): a thousands separator must stand where the picture
    /// or its group size puts one, and at every such place, so "1234,50" is not 123450.
    /// </summary>
    public bool TryParse(string input, XfaLocaleSet locales, string? prevailingLocale, out string canonical, bool wholeGroups = false)
    {
        canonical = string.Empty;
        if (!IsSupported)
            return false;
        foreach (var alternative in _alternatives)
        {
            if (TryParseAlternative(alternative, input, locales, prevailingLocale, wholeGroups, out canonical))
                return true;
        }
        canonical = string.Empty;
        return false;
    }

    private static bool TryParseAlternative(
        List<Segment> segments, string input, XfaLocaleSet locales, string? prevailing, bool wholeGroups, out string canonical)
    {
        canonical = string.Empty;
        // Each clause can have several bodies (a predefined clause whose locale pattern has alternatives);
        // try them as a cross product, which in practice is one or two combinations.
        var choices = new List<List<(Segment Segment, string? Body, XfaLocale? Locale)>> { new() };
        foreach (var segment in segments)
        {
            if (segment.Literal != null)
            {
                foreach (var choice in choices)
                    choice.Add((segment, null, null));
                continue;
            }
            var locale = locales.Resolve(segment.Clause!.Category is XfaPictureCategory.Null ? prevailing ?? XfaLocaleSet.Ambient : segment.Clause.Locale ?? prevailing);
            if (locale == null)
                return false;
            var bodies = segment.Clause.Bodies(locale).ToList();
            var next = new List<List<(Segment, string?, XfaLocale?)>>();
            foreach (var choice in choices)
            {
                foreach (var body in bodies)
                    next.Add(new List<(Segment, string?, XfaLocale?)>(choice) { (segment, body, locale) });
            }
            choices = next;
            if (choices.Count > 16)
                return false;
        }

        foreach (var choice in choices)
        {
            var pattern = new StringBuilder("^");
            int index = 0;
            var parts = new List<(XfaPictureCategory Category, string Prefix, string Body, XfaLocale Locale)>();
            bool ok = true;
            foreach (var (segment, body, locale) in choice)
            {
                XfaPicture.Tick();
                if (segment.Literal != null)
                {
                    pattern.Append(Regex.Escape(segment.Literal));
                    continue;
                }
                var prefix = "c" + index.ToString(CultureInfo.InvariantCulture) + "_";
                index++;
                var category = segment.Clause!.Category;
                string? fragment = category switch
                {
                    XfaPictureCategory.Null or XfaPictureCategory.Zero or XfaPictureCategory.Num
                        => XfaNumberPicture.ParsePattern(body!, locale!, prefix, nullClause: category == XfaPictureCategory.Null),
                    XfaPictureCategory.Text => XfaTextPicture.ParsePattern(body!, prefix),
                    XfaPictureCategory.Date => XfaDatePicture.ParsePattern(body!, locale!, prefix),
                    XfaPictureCategory.Time => XfaTimePicture.ParsePattern(body!, locale!, prefix),
                    _ => null,
                };
                if (fragment == null)
                {
                    ok = false;
                    break;
                }
                pattern.Append(fragment);
                parts.Add((category, prefix, body!, locale!));
            }
            if (!ok)
                continue;
            pattern.Append('$');

            Match match;
            t_checkpoint?.Invoke();
            try
            {
                match = new Regex(pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, MatchTimeout).Match(input);
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }
            if (!match.Success)
                continue;
            if (wholeGroups && parts.Any(p => p.Category is XfaPictureCategory.Num or XfaPictureCategory.Zero
                && !XfaNumberPicture.GroupsAreWhole(match, p.Prefix, p.Body)))
                continue;
            if (TryBuildCanonical(parts, match, out canonical))
                return true;
        }
        return false;
    }

    private static bool TryBuildCanonical(
        List<(XfaPictureCategory Category, string Prefix, string Body, XfaLocale Locale)> parts, Match match, out string canonical)
    {
        canonical = string.Empty;
        if (parts.Any(p => p.Category == XfaPictureCategory.Null))
            return true;
        string? date = null, time = null, number = null;
        var text = new StringBuilder();
        foreach (var (category, prefix, body, locale) in parts)
        {
            XfaPicture.Tick();
            switch (category)
            {
                case XfaPictureCategory.Num:
                case XfaPictureCategory.Zero:
                    if (!XfaNumberPicture.TryCanonical(match, prefix, body, out var n))
                        return false;
                    if (number != null && number != n)
                        return false;
                    number = n;
                    break;
                case XfaPictureCategory.Text:
                    text.Append(XfaTextPicture.Canonical(match, prefix));
                    break;
                case XfaPictureCategory.Date:
                    if (!XfaDatePicture.TryCanonical(match, prefix, locale, out var d))
                        return false;
                    date = d;
                    break;
                case XfaPictureCategory.Time:
                    if (!XfaTimePicture.TryCanonical(match, prefix, locale, out var t))
                        return false;
                    time = t;
                    break;
            }
        }
        if (number != null)
            canonical = number;
        else if (date != null && time != null)
            canonical = date + "T" + time;
        else if (date != null)
            canonical = date;
        else if (time != null)
            canonical = time;
        else
            canonical = text.ToString();
        return true;
    }

    // ------------------------------------------------------------------------------ the expression

    private static IEnumerable<string> SplitAlternatives(string text)
    {
        var current = new StringBuilder();
        bool quoted = false;
        int braces = 0;
        foreach (var c in text)
        {
            if (c == '\'')
                quoted = !quoted;
            else if (!quoted && c == '{')
                braces++;
            else if (!quoted && c == '}' && braces > 0)
                braces--;
            if (c == '|' && !quoted && braces == 0)
            {
                yield return current.ToString().Trim();
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        yield return current.ToString().Trim();
    }

    private static List<Segment> ReadAlternative(string text, XfaPictureCategory? implied, ref string? unsupported)
    {
        var segments = new List<Segment>();
        if (text.Length == 0)
            return segments;
        if (!ContainsUnquoted(text, '{'))
        {
            // A bare picture (p1157): its category is the field's value type.
            if (implied == null)
            {
                unsupported ??= $"the picture '{text}' names no category and the field implies none";
                return segments;
            }
            segments.Add(new Segment(null, Clause.Create(implied.Value, null, null, text, ref unsupported)));
            return segments;
        }

        int i = 0;
        var literal = new StringBuilder();
        while (i < text.Length)
        {
            XfaPicture.Tick();
            char c = text[i];
            if (c == '\'')
            {
                i = ReadQuoted(text, i, literal);
                continue;
            }
            if (char.IsAsciiLetterLower(c))
            {
                int start = i;
                while (i < text.Length && (char.IsAsciiLetterLower(text[i]) || text[i] == '.'))
                    i++;
                var name = text[start..i];
                string? locale = null;
                if (i < text.Length && text[i] == '(')
                {
                    int close = text.IndexOf(')', i);
                    if (close < 0)
                    {
                        unsupported ??= $"the picture '{text}' has an unclosed locale";
                        return segments;
                    }
                    locale = text[(i + 1)..close].Trim();
                    i = close + 1;
                }
                if (i >= text.Length || text[i] != '{')
                {
                    unsupported ??= $"'{name}' in the picture '{text}' is not a picture category";
                    return segments;
                }
                int end = BodyEnd(text, i + 1);
                if (end < 0)
                {
                    unsupported ??= $"the picture '{text}' has an unclosed brace";
                    return segments;
                }
                if (literal.Length > 0)
                {
                    segments.Add(new Segment(literal.ToString(), null));
                    literal.Clear();
                }
                var dot = name.IndexOf('.');
                var categoryName = dot < 0 ? name : name[..dot];
                var sub = dot < 0 ? null : name[(dot + 1)..];
                XfaPictureCategory? category = categoryName switch
                {
                    "date" => XfaPictureCategory.Date,
                    "time" => XfaPictureCategory.Time,
                    "datetime" => XfaPictureCategory.DateTime,
                    "num" => XfaPictureCategory.Num,
                    "text" => XfaPictureCategory.Text,
                    "null" => XfaPictureCategory.Null,
                    "zero" => XfaPictureCategory.Zero,
                    _ => null,
                };
                if (category == null)
                {
                    unsupported ??= $"'{categoryName}' is not a picture category";
                    return segments;
                }
                var body = text[(i + 1)..end];
                if (category == XfaPictureCategory.DateTime)
                {
                    // datetime{} is predefined only (p1156): the locale's date picture, a space, its time picture.
                    if (sub == null || body.Length > 0)
                    {
                        unsupported ??= "a datetime clause other than a predefined one";
                        return segments;
                    }
                    segments.Add(new Segment(null, Clause.Create(XfaPictureCategory.Date, sub, locale, string.Empty, ref unsupported)));
                    segments.Add(new Segment(" ", null));
                    segments.Add(new Segment(null, Clause.Create(XfaPictureCategory.Time, sub, locale, string.Empty, ref unsupported)));
                }
                else
                {
                    segments.Add(new Segment(null, Clause.Create(category.Value, sub, locale, body, ref unsupported)));
                }
                i = end + 1;
                continue;
            }
            if (char.IsLetter(c))
            {
                unsupported ??= $"'{c}' outside a clause of the picture '{text}'";
                return segments;
            }
            if (!char.IsWhiteSpace(c) || literal.Length > 0 || segments.Count > 0)
                literal.Append(c);
            i++;
        }
        if (literal.Length > 0 && segments.Count > 0)
            segments.Add(new Segment(literal.ToString().TrimEnd(), null));

        var categories = segments.Where(s => s.Clause != null).Select(s => s.Clause!.Category).Distinct().ToList();
        bool dateAndTime = categories.All(c => c is XfaPictureCategory.Date or XfaPictureCategory.Time);
        if (categories.Count > 1 && !dateAndTime)
            unsupported ??= $"the picture '{text}' compounds clauses of different categories";
        return segments;
    }

    private static bool ContainsUnquoted(string text, char wanted)
    {
        bool quoted = false;
        foreach (var c in text)
        {
            if (c == '\'')
                quoted = !quoted;
            else if (!quoted && c == wanted)
                return true;
        }
        return false;
    }

    /// <summary>The index of the brace closing the body that starts at <paramref name="start"/>; -1 when none.</summary>
    private static int BodyEnd(string text, int start)
    {
        bool quoted = false;
        for (int i = start; i < text.Length; i++)
        {
            if (text[i] == '\'')
                quoted = !quoted;
            else if (!quoted && text[i] == '}')
                return i;
        }
        return -1;
    }

    /// <summary>Appends the quoted literal starting at <paramref name="start"/> ('' is a quote); returns the index after it.</summary>
    internal static int ReadQuoted(string text, int start, StringBuilder literal)
    {
        int i = start + 1;
        while (i < text.Length)
        {
            if (text[i] == '\'')
            {
                if (i + 1 < text.Length && text[i + 1] == '\'')
                {
                    literal.Append('\'');
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            literal.Append(text[i++]);
        }
        return i;
    }

    private sealed record Segment(string? Literal, Clause? Clause);

    private sealed class Clause
    {
        private static readonly System.Buffers.SearchValues<char> RadixMarks = System.Buffers.SearchValues.Create(".vV");

        private Clause(XfaPictureCategory category, string? sub, string? locale, string body)
        {
            Category = category;
            Sub = sub;
            Locale = string.IsNullOrEmpty(locale) ? null : locale;
            Body = body;
        }

        public XfaPictureCategory Category { get; }
        public string? Sub { get; }
        public string? Locale { get; }
        public string Body { get; }

        public static Clause Create(XfaPictureCategory category, string? sub, string? locale, string body, ref string? unsupported)
        {
            var clause = new Clause(category, sub, locale, body);
            if (sub != null)
            {
                bool known = category switch
                {
                    XfaPictureCategory.Date or XfaPictureCategory.Time => sub is "short" or "med" or "medium" or "long" or "full" or "default",
                    XfaPictureCategory.Num => sub is "integer" or "decimal" or "currency" or "percent",
                    _ => false,
                };
                if (!known || body.Trim().Length > 0)
                    unsupported ??= $"'{category.ToString().ToLowerInvariant()}.{sub}' is not a predefined picture";
                return clause;
            }
            var problem = category switch
            {
                XfaPictureCategory.Date => XfaDatePicture.Check(body),
                XfaPictureCategory.Time => XfaTimePicture.Check(body),
                XfaPictureCategory.Text => XfaTextPicture.Check(body),
                _ => XfaNumberPicture.Check(body),
            };
            if (problem != null)
                unsupported ??= problem;
            return clause;
        }

        /// <summary>The bodies to apply: the clause's own, or a predefined clause's locale pattern split at its alternatives.</summary>
        public IEnumerable<string> Bodies(XfaLocale locale)
        {
            if (Sub == null)
                return new[] { Body };
            var name = Sub is "default" or "medium" ? "med" : Sub;
            string? pattern = Category switch
            {
                XfaPictureCategory.Date => locale.DatePatterns.GetValueOrDefault(name),
                XfaPictureCategory.Time => locale.TimePatterns.GetValueOrDefault(name),
                _ => name switch
                {
                    // p1156: "numeric" does double duty; its integer part is num.integer.
                    "integer" => IntegerPart(locale.NumberPatterns.GetValueOrDefault("numeric")),
                    "decimal" => locale.NumberPatterns.GetValueOrDefault("numeric"),
                    _ => locale.NumberPatterns.GetValueOrDefault(name),
                },
            };
            if (pattern == null)
                return Array.Empty<string>();
            return pattern.Split('|').Select(p => p.Trim()).Where(p => p.Length > 0
                && (Category switch
                {
                    XfaPictureCategory.Date => XfaDatePicture.Check(p),
                    XfaPictureCategory.Time => XfaTimePicture.Check(p),
                    _ => XfaNumberPicture.Check(p),
                }) == null);
        }

        private static string? IntegerPart(string? numeric)
        {
            if (numeric == null)
                return null;
            var parts = numeric.Split('|');
            return string.Join('|', parts.Select(p =>
            {
                int radix = p.AsSpan().IndexOfAny(RadixMarks);
                return radix < 0 ? p : p[..radix];
            }));
        }
    }
}

/// <summary>A token of a date, time or text picture body: a literal, a global symbol (?, *, +) or a run of one symbol letter.</summary>
internal readonly record struct XfaPictureToken(char Symbol, int Count, string? Literal)
{
    public bool IsLiteral => Literal != null;

    /// <summary>
    /// Splits <paramref name="body"/> into tokens. Letters in <paramref name="symbols"/> form runs (each
    /// letter of <paramref name="singles"/> is its own token); quoted text and any non-letter are literals;
    /// any other letter is reserved (p1153) and makes the body unsupported.
    /// </summary>
    public static bool TryTokenize(string body, string symbols, string singles, out List<XfaPictureToken> tokens, out char bad)
    {
        tokens = new List<XfaPictureToken>();
        bad = '\0';
        var literal = new StringBuilder();
        for (int i = 0; i < body.Length;)
        {
            XfaPicture.Tick();
            char c = body[i];
            if (c == '\'')
            {
                i = XfaPicture.ReadQuoted(body, i, literal);
                continue;
            }
            if (c is '?' or '*' or '+')
            {
                Flush(tokens, literal);
                tokens.Add(new XfaPictureToken(c, 1, null));
                i++;
                continue;
            }
            if (symbols.Contains(c) || singles.Contains(c))
            {
                Flush(tokens, literal);
                int run = 1;
                if (!singles.Contains(c))
                {
                    while (i + run < body.Length && body[i + run] == c)
                        run++;
                }
                tokens.Add(new XfaPictureToken(c, run, null));
                i += run;
                continue;
            }
            if (char.IsLetter(c) || c > '\u007f' && !char.IsWhiteSpace(c) && !char.IsPunctuation(c))
            {
                bad = c;
                return false;
            }
            literal.Append(c);
            i++;
        }
        Flush(tokens, literal);
        return true;
    }

    private static void Flush(List<XfaPictureToken> tokens, StringBuilder literal)
    {
        if (literal.Length == 0)
            return;
        tokens.Add(new XfaPictureToken('\0', 0, literal.ToString()));
        literal.Clear();
    }

    /// <summary>What a global symbol writes (p1152: a space) or matches when parsing.</summary>
    public static string GlobalPattern(char symbol) => symbol switch
    {
        '?' => ".",
        '*' => @"\s*",
        _ => @"\s+",
    };
}
