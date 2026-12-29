using System.Runtime.CompilerServices;

namespace Excise.XfaJavaScript;

/// <summary>
/// Conversions between JavaScript types, and equality. An instance per run, because turning an array into
/// text costs budget and turning a host object into a value asks the host.
/// </summary>
internal sealed class JsConvert(JsBudget budget)
{
    /// <summary>Arrays being joined now. JavaScript writes an array inside itself as nothing.</summary>
    private readonly HashSet<JsArrayValue> _joining = new(ReferenceEqualityComparer.Instance);

    public static bool IsNullish(object? value) => value is null or JsUndefined;

    public static bool IsPrimitive(object? value) => value is null or JsUndefined or bool or double or string;

    public static bool ToBoolean(object? value) => value switch
    {
        null or JsUndefined => false,
        bool b => b,
        double d => d != 0 && !double.IsNaN(d),
        string s => s.Length > 0,
        _ => true,
    };

    public static string TypeOf(object? value) => value switch
    {
        JsUndefined => "undefined",
        bool => "boolean",
        double => "number",
        string => "string",
        JsFunctionValue or JsClosure => "function",
        _ => "object",
    };

    /// <summary>The value an object stands for in arithmetic, comparison and joining text.</summary>
    public object? ToPrimitive(object? value, bool preferText = false)
    {
        if (IsPrimitive(value)) return value;
        switch (value)
        {
            case JsBoxedValue boxed:
                return boxed.Value;
            case JsArrayValue array:
                return Join(array, ",");
            case JsErrorValue error:
                return ErrorText(error);
            case JsPlainObject plain:
                if (plain.ContainsKey("toString") || plain.ContainsKey("valueOf"))
                    throw new JsRefuseException("object with its own toString or valueOf");
                return "[object Object]";
            case JsRegExp regExp:
                var written = regExp.Pattern.Written();
                budget.ReserveString(written.Length + 5L);
                return $"/{written}/{regExp.Flags}";
            case JsDateValue date:
                return preferText ? DateText(date.Time) : date.Time;
            case JsAcrobatUtil:
                throw new JsRefuseException("util as a value");
            case JsMathObject:
                return "[object Math]";
            case JsFunctionValue or JsClosure or JsLibrary:
                throw new JsRefuseException("text of a function");
            case IJsObject host:
                return HostPrimitive(host, preferText ? "toString" : "valueOf")
                    ?? HostPrimitive(host, preferText ? "valueOf" : "toString")
                    ?? "[object Object]";
            default:
                throw new JsRefuseException($"value of type {value!.GetType().Name}");
        }
    }

    /// <summary>What a date is as text, which depends on the time zone.</summary>
    public Func<double, string> DateText { private get; set; } = static _ => throw new JsRefuseException("date as text");

    /// <summary>For <c>+</c> and <c>==</c>, where a date counts as its text.</summary>
    public object? ToOperand(object? value) => ToPrimitive(value, preferText: value is JsDateValue);

    public double ToNumber(object? value) => ToPrimitive(value) switch
    {
        null => 0,
        bool b => b ? 1 : 0,
        double d => d,
        string s => JsNumberText.Parse(s),
        _ => double.NaN,
    };

    public string ToText(object? value) => ToPrimitive(value, preferText: true) switch
    {
        null => "null",
        string s => s,
        bool b => b ? "true" : "false",
        double d => JsNumberText.Format(d),
        _ => "undefined",
    };

    /// <summary>A whole number, or an infinity. NaN counts as 0.</summary>
    public double ToWhole(object? value)
    {
        var n = ToNumber(value);
        return double.IsNaN(n) ? 0 : Math.Truncate(n);
    }

    public int ToInt32(object? value)
    {
        var n = ToNumber(value);
        return double.IsFinite(n) ? unchecked((int)(uint)(long)(Math.Truncate(n) % 4294967296)) : 0;
    }

    public string Join(JsArrayValue array, string separator)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        if (!_joining.Add(array)) return "";
        try
        {
            var parts = new string[array.Count];
            long length = (long)separator.Length * Math.Max(array.Count - 1, 0);
            for (var i = 0; i < array.Count; i++)
            {
                budget.Step();
                parts[i] = IsNullish(array[i]) ? "" : ToText(array[i]);
                length += parts[i].Length;
            }
            budget.ReserveString(length);
            return string.Join(separator, parts);
        }
        finally { _joining.Remove(array); }
    }

    public string ErrorText(JsErrorValue error)
    {
        var name = error.TryGetValue("name", out var n) && n is not JsUndefined ? ToText(n) : "Error";
        var message = error.TryGetValue("message", out var m) && m is not JsUndefined ? ToText(m) : "";
        return name.Length == 0 ? message : message.Length == 0 ? name : $"{name}: {message}";
    }

    public bool LooseEquals(object? a, object? b)
    {
        if (IsNullish(a) || IsNullish(b)) return IsNullish(a) && IsNullish(b);
        if (!IsPrimitive(a) && !IsPrimitive(b)) return StrictEquals(a, b);
        a = ToOperand(a);
        b = ToOperand(b);
        if (IsNullish(a) || IsNullish(b)) return IsNullish(a) && IsNullish(b);
        if (a is string x && b is string y) return x == y;
        return ToNumber(a) == ToNumber(b);
    }

    public static bool StrictEquals(object? a, object? b) => (a, b) switch
    {
        (double x, double y) => x == y,
        (bool x, bool y) => x == y,
        (string x, string y) => x == y,
        (JsFunctionValue x, JsFunctionValue y) => x == y,
        _ => ReferenceEquals(a, b),
    };

    /// <summary>A value from the host, as the interpreter keeps it.</summary>
    public object? FromHost(object? value)
    {
        switch (value)
        {
            case null or JsUndefined or bool or double or IJsObject:
            case JsArrayValue or JsPlainObject or JsLibrary:
                return value;
            case string s:
                budget.ReserveString(s.Length);
                return s;
            case int or long or short or byte or uint or ulong or ushort or sbyte or float or decimal:
                return Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
            default:
                throw new ArgumentException($"A host returned a {value.GetType()}, which is not a JavaScript value.");
        }
    }

    /// <summary>A value on its way to the host, which sees the text or number inside <c>new String()</c> and its like.</summary>
    public static object? ToHost(object? value) => value switch
    {
        JsBoxedValue boxed => boxed.Value,
        JsFunctionValue or JsMathObject or JsAcrobatUtil or JsClosure or JsLibrary => throw new JsRefuseException("function as a value"),
        JsRegExp => throw new JsRefuseException("pattern as a value"),
        JsDateValue => throw new JsRefuseException("date as a value"),
        _ => value,
    };

    private object? HostPrimitive(IJsObject host, string method)
    {
        budget.HostUses++;
        if (!host.TryCall(method, [], out var raw)) return null;
        var value = FromHost(raw);
        return IsPrimitive(value) ? value : null;
    }
}
