using System.Globalization;

namespace Excise.XfaJavaScript;

internal sealed class JsRuntimeException : Exception
{
    public JsRuntimeException(string message) : base(message) { }
}

internal sealed class JsThrowValue : Exception
{
    public JsThrowValue(object? value) : base("throw") => Value = value;
    public object? Value { get; }
}

internal sealed class JsBreakSignal : Exception
{
    public JsBreakSignal() : base("break") { }
}

internal sealed class JsArrayValue : List<object?>
{
    public JsArrayValue() { }
    public JsArrayValue(IEnumerable<object?> items) : base(items) { }
}

internal sealed class JsBuiltin : IJsObject
{
    public static readonly JsBuiltin String = new("String");
    public static readonly JsBuiltin Number = new("Number");
    public static readonly JsBuiltin Boolean = new("Boolean");
    public static readonly JsBuiltin Array = new("Array");
    public static readonly JsBuiltin Object = new("Object");

    private JsBuiltin(string name) => Name = name;
    public string Name { get; }

    public static JsBuiltin Named(string name) => name switch
    {
        "String" => String,
        "Number" => Number,
        "Boolean" => Boolean,
        "Array" => Array,
        _ => Object,
    };

    public bool TryGet(string name, out object? value)
    {
        value = null;
        return false;
    }

    public bool TrySet(string name, object? value) => false;

    public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result)
    {
        result = null;
        if (Name == "String" && name == "fromCharCode")
        {
            var chars = new char[arguments.Count];
            for (var i = 0; i < arguments.Count; i++)
                chars[i] = (char)(ushort)JsConvert.ToNumber(arguments[i]);
            result = new string(chars);
            return true;
        }
        return false;
    }
}

internal sealed class JsMath : IJsObject
{
    public static readonly JsMath Value = new();

    public bool TryGet(string name, out object? value)
    {
        value = null;
        return false;
    }

    public bool TrySet(string name, object? value) => false;

    public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result)
    {
        double N(int i) => i < arguments.Count ? JsConvert.ToNumber(arguments[i]) : double.NaN;
        result = name switch
        {
            "abs" => Math.Abs(N(0)),
            "ceil" => Math.Ceiling(N(0)),
            "floor" => Math.Floor(N(0)),
            "round" => Math.Round(N(0), MidpointRounding.AwayFromZero),
            "sqrt" => Math.Sqrt(N(0)),
            "min" => arguments.Count == 0 ? double.PositiveInfinity : arguments.Min(JsConvert.ToNumber),
            "max" => arguments.Count == 0 ? double.NegativeInfinity : arguments.Max(JsConvert.ToNumber),
            "pow" => Math.Pow(N(0), N(1)),
            _ => null,
        };
        return result != null || name is "abs" or "ceil" or "floor" or "round" or "sqrt" or "min" or "max" or "pow";
    }
}

internal sealed class JsPlainObject : IJsObject
{
    private readonly Dictionary<string, object?> _props = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, object?> Properties => _props;

    public bool TryGet(string name, out object? value) => _props.TryGetValue(name, out value);

    public bool TrySet(string name, object? value)
    {
        _props[name] = value;
        return true;
    }

    public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result)
    {
        result = null;
        return false;
    }
}

internal static class JsConvert
{
    public static bool IsUndefined(object? value) => ReferenceEquals(value, JsUndefined.Value);

    public static bool IsNullish(object? value) => value is null || IsUndefined(value);

    public static bool ToBoolean(object? value)
    {
        if (IsNullish(value)) return false;
        return value switch
        {
            bool b => b,
            double d => d != 0 && !double.IsNaN(d),
            string s => s.Length > 0,
            _ => true,
        };
    }

    public static double ToNumber(object? value)
    {
        if (value is null) return 0;
        if (IsUndefined(value)) return double.NaN;
        switch (value)
        {
            case double d: return d;
            case bool b: return b ? 1 : 0;
            case string s:
                s = s.Trim();
                if (s.Length == 0) return 0;
                if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    && ulong.TryParse(s[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
                    return hex;
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN;
            case JsArrayValue arr:
                if (arr.Count == 0) return 0;
                if (arr.Count == 1) return ToNumber(arr[0]);
                return double.NaN;
            default:
                return double.NaN;
        }
    }

    public static string ToJsString(object? value)
    {
        if (value is null) return "null";
        if (IsUndefined(value)) return "undefined";
        return value switch
        {
            string s => s,
            bool b => b ? "true" : "false",
            double d => NumberToString(d),
            JsArrayValue arr => string.Join(",", arr.Select(ToJsString)),
            IJsObject => "[object Object]",
            _ => value.ToString() ?? "",
        };
    }

    public static string NumberToString(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        if (d == 0) return "0";
        return d.ToString("G17", CultureInfo.InvariantCulture);
    }

    public static bool LooseEquals(object? a, object? b)
    {
        if (StrictEquals(a, b)) return true;
        if (IsNullish(a) && IsNullish(b)) return true;
        if (IsNullish(a) || IsNullish(b)) return false;
        if (a is double || b is double || a is bool || b is bool)
            return ToNumber(a) == ToNumber(b);
        if (a is string sa && b is string sb) return sa == sb;
        return ToJsString(a) == ToJsString(b);
    }

    public static bool StrictEquals(object? a, object? b)
    {
        if (IsUndefined(a) && IsUndefined(b)) return true;
        if (a is null && b is null) return true;
        if (IsNullish(a) || IsNullish(b)) return false;
        if (a is double da && b is double db) return da == db;
        if (a is bool ba && b is bool bb) return ba == bb;
        if (a is string sa && b is string sb) return sa == sb;
        return ReferenceEquals(a, b);
    }

    public static string TypeOf(object? value)
    {
        if (IsUndefined(value)) return "undefined";
        if (value is null) return "object";
        return value switch
        {
            bool => "boolean",
            double => "number",
            string => "string",
            _ => "object",
        };
    }

    public static object? BoxPublic(object? value) => IsUndefined(value) ? null : value;
}
