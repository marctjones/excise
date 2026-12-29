using System.Text;

namespace Excise.XfaJavaScript;

/// <summary>The methods of a JavaScript string that need no pattern.</summary>
internal sealed class JsStringMethods(JsConvert convert, JsBudget budget)
{
    public static bool Has(string name) => name is "charAt" or "charCodeAt" or "concat" or "indexOf" or "lastIndexOf"
        or "replace" or "slice" or "split" or "substr" or "substring" or "toLowerCase" or "toUpperCase" or "trim"
        or "toString" or "valueOf";

    public object? Call(string s, string name, IReadOnlyList<object?> args)
    {
        budget.Work(s.Length);
        object? Arg(int i) => i < args.Count ? args[i] : JsUndefined.Value;
        int At(int i, int whenMissing) => Arg(i) is JsUndefined ? whenMissing : Clamp(convert.ToWhole(Arg(i)), s.Length);

        switch (name)
        {
            case "toString" or "valueOf":
                return s;
            case "toUpperCase":
                return ToUpper(s);
            case "toLowerCase":
                return ToLower(s);
            case "charAt":
                {
                    var at = convert.ToWhole(Arg(0));
                    return at >= 0 && at < s.Length ? s[(int)at].ToString() : "";
                }
            case "charCodeAt":
                {
                    var at = convert.ToWhole(Arg(0));
                    return at >= 0 && at < s.Length ? (double)s[(int)at] : double.NaN;
                }
            case "indexOf":
                {
                    var needle = convert.ToText(Arg(0));
                    return (double)s.IndexOf(needle, At(1, 0), StringComparison.Ordinal);
                }
            case "lastIndexOf":
                {
                    var needle = convert.ToText(Arg(0));
                    var from = convert.ToNumber(Arg(1));
                    var last = Math.Min(double.IsNaN(from) ? s.Length : Clamp(from, s.Length), s.Length - needle.Length);
                    return last < 0 ? -1d : s.AsSpan(0, last + needle.Length).LastIndexOf(needle, StringComparison.Ordinal);
                }
            case "substring":
                {
                    var a = At(0, 0);
                    var b = At(1, s.Length);
                    return Part(s, Math.Min(a, b), Math.Max(a, b));
                }
            case "slice":
                {
                    var a = JsArrayMethods.FromEnd(convert, Arg(0), s.Length, 0);
                    var b = JsArrayMethods.FromEnd(convert, Arg(1), s.Length, s.Length);
                    return Part(s, a, Math.Max(a, b));
                }
            case "substr":
                {
                    var a = JsArrayMethods.FromEnd(convert, Arg(0), s.Length, 0);
                    var length = Arg(1) is JsUndefined ? s.Length : Clamp(convert.ToWhole(Arg(1)), s.Length);
                    return Part(s, a, Math.Min(a + length, s.Length));
                }
            case "trim":
                {
                    var part = JsNumberText.TrimSpace(s);
                    budget.ReserveString(part.Length);
                    return part.ToString();
                }
            case "concat":
                {
                    var parts = new string[args.Count + 1];
                    parts[0] = s;
                    for (var i = 0; i < args.Count; i++) parts[i + 1] = convert.ToText(args[i]);
                    budget.ReserveString(parts.Sum(p => (long)p.Length));
                    return string.Concat(parts);
                }
            case "split":
                return Split(s, Arg(0), Arg(1));
            case "replace":
                return Replace(s, convert.ToText(Arg(0)), convert.ToText(Arg(1)));
            default:
                throw new JsRefuseException($"String method '{name}'");
        }
    }

    private string Part(string s, int from, int to)
    {
        budget.ReserveString(to - from);
        return s[from..to];
    }

    private JsArrayValue Split(string s, object? separator, object? limit)
    {
        var most = limit is JsUndefined ? uint.MaxValue : (uint)convert.ToInt32(limit);
        if (separator is JsUndefined)
        {
            budget.ReserveObjects(2);
            return most == 0 ? [] : [s];
        }

        var by = convert.ToText(separator);
        var parts = new JsArrayValue();
        budget.ReserveObjects(1);
        budget.ReserveString(s.Length);
        if (by.Length == 0)
        {
            for (var i = 0; i < s.Length && parts.Count < most; i++) Add(s[i].ToString());
            return parts;
        }
        for (var from = 0; parts.Count < most;)
        {
            var at = s.IndexOf(by, from, StringComparison.Ordinal);
            Add(at < 0 ? s[from..] : s[from..at]);
            if (at < 0) break;
            from = at + by.Length;
        }
        return parts;

        void Add(string part)
        {
            budget.Step();
            budget.ReserveObjects(1);
            parts.Add(part);
        }
    }

    /// <summary>
    /// Replaces the first match only. <c>$$</c>, <c>$&amp;</c>, <c>$`</c> and <c>$'</c> in the new text stand
    /// for a dollar sign, the match, and what is before and after it (ECMAScript 5.1, table 22).
    /// </summary>
    private string Replace(string s, string find, string with)
    {
        var at = s.IndexOf(find, StringComparison.Ordinal);
        if (at < 0) return s;

        var after = at + find.Length;
        var text = new StringBuilder();
        for (var i = 0; i < with.Length; i++)
        {
            ReadOnlySpan<char> piece = with[i] == '$' && i + 1 < with.Length
                ? with[i + 1] switch
                {
                    '$' => "$",
                    '&' => find,
                    '`' => s.AsSpan(0, at),
                    '\'' => s.AsSpan(after),
                    _ => default,
                }
                : default;
            if (with[i] == '$' && i + 1 < with.Length && with[i + 1] is '$' or '&' or '`' or '\'')
            {
                budget.ReserveString(piece.Length);
                text.Append(piece);
                i++;
            }
            else text.Append(with[i]);
        }
        budget.ReserveString((long)s.Length - find.Length + text.Length);
        return string.Concat(s.AsSpan(0, at), text.ToString(), s.AsSpan(after));
    }

    /// <summary>
    /// JavaScript turns some letters into two or three, where .NET leaves them alone. The Latin ones are done
    /// here. The Armenian and old Greek ones stop the script.
    /// </summary>
    private string ToUpper(string s)
    {
        budget.ReserveString(s.Length * 3L);
        if (!s.AsSpan().ContainsAnyExceptInRange('\0', '\u007F')) return s.ToUpperInvariant();
        var text = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is '\u0149' or '\u01F0' or '\u0390' or '\u03B0' or '\u0587' or (>= '\u1E96' and <= '\u1E9A')
                or (>= '\u1F50' and <= '\u1FFC') or (>= '\uFB13' and <= '\uFB17'))
                throw new JsRefuseException($"toUpperCase of '{c}'");
            text.Append(c switch
            {
                '\u00DF' => "SS",
                '\u0131' => "I",
                '\uFB00' => "FF",
                '\uFB01' => "FI",
                '\uFB02' => "FL",
                '\uFB03' => "FFI",
                '\uFB04' => "FFL",
                '\uFB05' or '\uFB06' => "ST",
                _ => c.ToString(),
            });
        }
        return text.ToString().ToUpperInvariant();
    }

    private string ToLower(string s)
    {
        budget.ReserveString(s.Length * 2L);
        // A capital sigma at the end of a word has its own small form, and the Turkish dotted I keeps its dot.
        var text = s.ToLowerInvariant().ToCharArray();
        for (var i = 1; i < s.Length; i++)
            if (s[i] == '\u03A3' && char.IsLetter(s[i - 1]) && (i + 1 == s.Length || !char.IsLetter(s[i + 1])))
                text[i] = '\u03C2';
        return new string(text).Replace("\u0130", "i\u0307", StringComparison.Ordinal);
    }

    private static int Clamp(double n, int length) => (int)Math.Clamp(Math.Truncate(n), 0, length);
}
