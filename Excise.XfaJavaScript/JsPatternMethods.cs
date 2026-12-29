using System.Text;

namespace Excise.XfaJavaScript;

/// <summary>What a script does with a pattern: its own methods, and those of a text that take one.</summary>
internal sealed class JsPatternMethods(JsConvert convert, JsBudget budget)
{
    /// <summary>Calls a function of the script: <c>text.replace(/x/, function (found) { … })</c>.</summary>
    public required Func<JsClosure, List<object?>, object?> Invoke { get; init; }

    /// <summary>Told before <c>lastIndex</c> changes.</summary>
    public required Action<JsRegExp> Changing { get; init; }

    public static bool Has(string name) => name is "exec" or "test" or "toString" or "valueOf";

    /// <summary><c>new RegExp(source, flags)</c>.</summary>
    public JsRegExp Make(object? source, object? flags)
    {
        var from = source as JsRegExp;
        var text = from != null ? from.Pattern.Source : source is JsUndefined ? "" : convert.ToText(source);
        var letters = flags is not JsUndefined ? convert.ToText(flags) : from?.Flags ?? "";
        budget.Work(text.Length);
        budget.ReserveObjects(1 + text.Length / 8L);
        try
        {
            return new JsRegExp(JsPattern.Read(text, letters));
        }
        catch (JsSyntaxException ex)
        {
            throw new JsThrownException(new JsErrorValue("SyntaxError", ex.Message));
        }
    }

    public object? Call(JsRegExp regExp, string name, object? argument) => name switch
    {
        "test" => Next(regExp, convert.ToText(argument)) != null,
        "exec" => Exec(regExp, convert.ToText(argument)),
        "valueOf" => regExp,
        _ => convert.ToText(regExp),
    };

    /// <summary>The next match for <c>exec</c> and <c>test</c>. With the flag g it goes on where the last one ended.</summary>
    private int[]? Next(JsRegExp regExp, string text)
    {
        var from = regExp.Pattern.Global ? Math.Truncate(regExp.LastIndex) : 0;
        var found = from >= 0 && from <= text.Length ? new JsPatternMatcher(regExp.Pattern, text, budget).Find((int)from) : null;
        if (regExp.Pattern.Global) SetLastIndex(regExp, found?[1] ?? 0);
        return found;
    }

    public void SetLastIndex(JsRegExp regExp, double value)
    {
        if (regExp.LastIndex == value) return;
        Changing(regExp);
        regExp.LastIndex = value;
    }

    private JsArrayValue? Exec(JsRegExp regExp, string text)
    {
        if (Next(regExp, text) is not { } found) return null;
        budget.ReserveObjects(3 + found.Length / 2);
        return new JsArrayValue(Parts(found, text))
        {
            Named = new Dictionary<string, object?>(StringComparer.Ordinal) { ["index"] = (double)found[0], ["input"] = text },
        };
    }

    /// <summary>The text of the match and of each group; undefined for a group that took no part.</summary>
    private IEnumerable<object?> Parts(int[] found, string text)
    {
        for (var i = 0; i < found.Length; i += 2)
            yield return found[i] < 0 ? JsUndefined.Value : Part(text, found[i], found[i + 1]);
    }

    private string Part(string text, int from, int to)
    {
        budget.ReserveString(to - from);
        return text[from..to];
    }

    public object? Match(string text, object? pattern)
    {
        var regExp = pattern as JsRegExp ?? Make(pattern, JsUndefined.Value);
        if (!regExp.Pattern.Global) return Exec(regExp, text);
        var all = new JsArrayValue();
        foreach (var found in All(regExp, text))
        {
            budget.ReserveObjects(1);
            all.Add(Part(text, found[0], found[1]));
        }
        return all.Count == 0 ? null : all;
    }

    public double Search(string text, object? pattern) =>
        new JsPatternMatcher((pattern as JsRegExp ?? Make(pattern, JsUndefined.Value)).Pattern, text, budget).Find(0)?[0] ?? -1;

    /// <summary>Every match with the flag g, else the first.</summary>
    private IEnumerable<int[]> All(JsRegExp regExp, string text)
    {
        if (regExp.Pattern.Global) SetLastIndex(regExp, 0);
        var matcher = new JsPatternMatcher(regExp.Pattern, text, budget);
        for (var from = 0; from <= text.Length && matcher.Find(from) is { } found;)
        {
            yield return found;
            if (!regExp.Pattern.Global) break;
            from = found[1] == found[0] ? found[1] + 1 : found[1];
        }
    }

    /// <param name="find">A pattern, or a text to look for once.</param>
    /// <param name="with">The new text, or a function that gives it.</param>
    public string Replace(string text, object? find, object? with)
    {
        IEnumerable<int[]> matches;
        if (find is JsRegExp regExp)
            matches = All(regExp, text);
        else
        {
            var plain = convert.ToText(find);
            var at = text.IndexOf(plain, StringComparison.Ordinal);
            matches = at < 0 ? [] : [[at, at + plain.Length]];
        }
        var template = with is JsClosure ? "" : convert.ToText(with);
        var result = new StringBuilder();
        var done = 0;
        // All matches are found before the first function runs, which may use the pattern itself.
        foreach (var found in matches.ToList())
        {
            Append(text.AsSpan(done, found[0] - done));
            if (with is JsClosure function)
                Append(convert.ToText(Invoke(function, [.. Parts(found, text), (double)found[0], text])));
            else
                Expand(template, found, text, Append);
            done = found[1];
        }
        if (done == 0 && result.Length == 0) return text;
        Append(text.AsSpan(done));
        return result.ToString();

        void Append(ReadOnlySpan<char> piece)
        {
            budget.ReserveString(piece.Length);
            budget.CheckLength(result.Length + (long)piece.Length);
            result.Append(piece);
        }
    }

    private delegate void Appender(ReadOnlySpan<char> piece);

    /// <summary>
    /// The new text with <c>$1</c> to <c>$99</c>, <c>$&amp;</c>, <c>$`</c>, <c>$'</c> and <c>$$</c> filled in (ECMAScript 5.1, table 22). A dollar
    /// sign before anything else is itself.
    /// </summary>
    private void Expand(string template, int[] found, string text, Appender append)
    {
        var groups = found.Length / 2 - 1;
        budget.Work(template.Length);
        var plain = 0;
        for (var i = template.IndexOf('$'); i >= 0 && i + 1 < template.Length; i = template.IndexOf('$', i))
        {
            budget.Step();
            var c = template[i + 1];
            var length = 2;
            var (from, to) = (-1, -1);
            if (char.IsAsciiDigit(c))
            {
                var group = c - '0';
                if (i + 2 < template.Length && char.IsAsciiDigit(template[i + 2]) && group * 10 + template[i + 2] - '0' is var two && two >= 1 && two <= groups)
                    (group, length) = (two, 3);
                if (group == 0 || group > groups) { i++; continue; }
                (from, to) = (found[2 * group], found[2 * group + 1]);
            }
            else
            {
                switch (c)
                {
                    case '&': (from, to) = (found[0], found[1]); break;
                    case '`': (from, to) = (0, found[0]); break;
                    case '\'': (from, to) = (found[1], text.Length); break;
                    case '$': break;
                    default: i++; continue;
                }
            }
            append(template.AsSpan(plain, i - plain));
            if (c == '$') append("$");
            else if (from >= 0) append(text.AsSpan(from, to - from));
            plain = i += length;
        }
        append(template.AsSpan(plain));
    }

    public JsArrayValue Split(string text, JsRegExp by, uint most)
    {
        budget.ReserveObjects(1);
        var parts = new JsArrayValue();
        if (most == 0) return parts;
        var matcher = new JsPatternMatcher(by.Pattern, text, budget);
        if (text.Length == 0)
        {
            if (matcher.Find(0) == null) Add("");
            return parts;
        }
        var done = 0;
        for (var from = 0; from < text.Length && matcher.Find(from) is { } found && found[0] < text.Length;)
        {
            if (found[1] == done)
            {
                from = found[0] + 1; // nothing between the last separator and this empty one
                continue;
            }
            if (!Add(Part(text, done, found[0]))) return parts;
            foreach (var group in Parts(found, text).Skip(1))
                if (!Add(group)) return parts;
            from = done = found[1];
        }
        Add(Part(text, done, text.Length));
        return parts;

        bool Add(object? part)
        {
            budget.ReserveObjects(1);
            parts.Add(part);
            return parts.Count < most;
        }
    }
}
