namespace Excise.XfaJavaScript;

/// <summary>The global names JavaScript itself defines: <c>Math</c>, <c>parseInt</c>, <c>String</c> and so on.</summary>
internal sealed class JsGlobals(JsConvert convert, JsBudget budget, JsPatternMethods patterns, JsDateMethods dates)
{
    /// <summary>
    /// Global names of ECMAScript 5.1 that the library leaves out. They are refused while reading the script, so
    /// that a <c>try</c> cannot hide that one is missing. Functions from text have their own name.
    /// </summary>
    public static bool IsLeftOut(string name) => name is "JSON" or "escape" or "unescape" or "encodeURI"
        or "encodeURIComponent" or "decodeURI" or "decodeURIComponent" or "EvalError" or "SyntaxError" or "URIError";

    private readonly JsAcrobatDates _acrobat = new(convert, dates, budget);

    public static bool TryGet(string name, out object? value)
    {
        value = name switch
        {
            "undefined" => JsUndefined.Value,
            "NaN" => double.NaN,
            "Infinity" => double.PositiveInfinity,
            "Math" => JsMathObject.Value,
            "String" or "Number" or "Boolean" or "Array" or "Object" or "Error" or "TypeError" or "RangeError"
                or "ReferenceError" or "RegExp" or "Date" or "parseInt" or "parseFloat" or "isNaN" or "isFinite" => new JsFunctionValue("", name),
            _ => null,
        };
        return value != null;
    }

    /// <summary>A member of <c>Math</c>.</summary>
    public static object? MathMember(string name) => name switch
    {
        "PI" => Math.PI,
        "E" => Math.E,
        "LN2" => 0.6931471805599453,
        "LN10" => 2.302585092994046,
        "LOG2E" => 1.4426950408889634,
        "LOG10E" => 0.4342944819032518,
        "SQRT2" => 1.4142135623730951,
        "SQRT1_2" => 0.7071067811865476,
        "abs" or "ceil" or "floor" or "max" or "min" or "pow" or "round" or "sqrt" => new JsFunctionValue("Math", name),
        // These differ between operating systems in the last digit, or every time.
        "acos" or "asin" or "atan" or "atan2" or "cos" or "exp" or "log" or "random" or "sin" or "tan" =>
            throw new JsRefuseException("Math." + name),
        _ => JsUndefined.Value,
    };

    /// <summary>A member of a function, such as <c>Number.MAX_VALUE</c>.</summary>
    public static object? FunctionMember(JsFunctionValue function, string name) => (function.Name, name) switch
    {
        ("String", "fromCharCode") => new JsFunctionValue("String", name),
        ("Array", "isArray") => new JsFunctionValue("Array", name),
        ("Date", "now" or "parse" or "UTC") => new JsFunctionValue("Date", name),
        ("Number", "MAX_VALUE") => double.MaxValue,
        ("Number", "MIN_VALUE") => double.Epsilon,
        ("Number", "NaN") => double.NaN,
        ("Number", "POSITIVE_INFINITY") => double.PositiveInfinity,
        ("Number", "NEGATIVE_INFINITY") => double.NegativeInfinity,
        _ => throw new JsRefuseException($"{function.Name}.{name}"),
    };

    public object? Call(JsFunctionValue function, IReadOnlyList<object?> args)
    {
        object? Arg(int i) => i < args.Count ? args[i] : JsUndefined.Value;

        switch (function.Owner, function.Name)
        {
            case ("", "String"):
                return args.Count == 0 ? "" : convert.ToText(args[0]);
            case ("", "Number"):
                return args.Count == 0 ? 0d : convert.ToNumber(args[0]);
            case ("", "Boolean"):
                return JsConvert.ToBoolean(Arg(0));
            case ("", "Array" or "Object" or "Error" or "TypeError" or "RangeError" or "ReferenceError"):
                return Construct(function, args);
            case ("", "RegExp"):
                return Arg(0) is JsRegExp same && Arg(1) is JsUndefined ? same : patterns.Make(Arg(0), Arg(1));
            case ("", "Date"):
                budget.ReserveString(40);
                return dates.Text(dates.Now());   // without new it is the time now, as text
            case ("util", _):
                return _acrobat.Call(function.Name, args);
            case ("Date", _):
                return dates.CallStatic(function.Name, args);
            case ("", "parseInt"):
                {
                    var text = convert.ToText(Arg(0));
                    return JsNumberText.ParseWhole(text, convert.ToInt32(Arg(1)));
                }
            case ("", "parseFloat"):
                return JsNumberText.ParseLeading(convert.ToText(Arg(0)));
            case ("", "isNaN"):
                return double.IsNaN(convert.ToNumber(Arg(0)));
            case ("", "isFinite"):
                return double.IsFinite(convert.ToNumber(Arg(0)));
            case ("Array", "isArray"):
                return Arg(0) is JsArrayValue;
            case ("String", "fromCharCode"):
                {
                    budget.ReserveString(args.Count);
                    var chars = new char[args.Count];
                    for (var i = 0; i < chars.Length; i++) chars[i] = unchecked((char)convert.ToInt32(args[i]));
                    return new string(chars);
                }
            case ("Math", _):
                return CallMath(function.Name, args);
            default:
                throw new JsRefuseException($"'{function.Name}' called on its own");
        }
    }

    public object? Construct(JsFunctionValue function, IReadOnlyList<object?> args)
    {
        budget.ReserveObjects(1);
        var first = args.Count > 0 ? args[0] : JsUndefined.Value;
        switch (function.Owner.Length == 0 ? function.Name : "")
        {
            case "String":
                return new JsBoxedValue(args.Count == 0 ? "" : convert.ToText(first));
            case "Number":
                return new JsBoxedValue(args.Count == 0 ? 0d : convert.ToNumber(first));
            case "Boolean":
                return new JsBoxedValue(JsConvert.ToBoolean(first));
            case "Error" or "TypeError" or "RangeError" or "ReferenceError":
                return new JsErrorValue(function.Name, first is JsUndefined ? "" : convert.ToText(first));
            case "RegExp":
                return patterns.Make(first, args.Count > 1 ? args[1] : JsUndefined.Value);
            case "Date":
                return dates.Make(args);
            case "Object":
                return JsConvert.IsNullish(first) ? new JsPlainObject()
                    : first is string or double or bool ? new JsBoxedValue(first)
                    : first;
            case "Array":
                if (args is [double length])
                {
                    var sized = new JsArrayValue();
                    new JsArrayMethods(convert, budget).SetLength(sized, length);
                    return sized;
                }
                budget.ReserveObjects(args.Count);
                return new JsArrayValue(args);
            default:
                throw JsThrownException.TypeError($"{function.Name} is not a constructor");
        }
    }

    private object CallMath(string name, IReadOnlyList<object?> args)
    {
        // Every argument is converted, in order, before any is used.
        var n = new double[Math.Max(args.Count, 2)];
        Array.Fill(n, double.NaN);
        for (var i = 0; i < args.Count; i++) n[i] = convert.ToNumber(args[i]);

        return name switch
        {
            "abs" => Math.Abs(n[0]),
            "ceil" => Math.Ceiling(n[0]),
            "floor" => Math.Floor(n[0]),
            "round" => Round(n[0]),
            "sqrt" => Math.Sqrt(n[0]),
            "max" => n.Take(args.Count).Aggregate(double.NegativeInfinity, Math.Max),
            "min" => n.Take(args.Count).Aggregate(double.PositiveInfinity, Math.Min),
            // .NET gives 1 for these where JavaScript gives NaN.
            "pow" => Math.Abs(n[0]) == 1 && !double.IsFinite(n[1]) ? double.NaN : Math.Pow(n[0], n[1]),
            _ => throw new JsRefuseException("Math." + name),
        };
    }

    /// <summary>Halves go up, towards positive infinity: 2.5 gives 3 and -2.5 gives -2.</summary>
    private static double Round(double n)
    {
        var floor = Math.Floor(n);
        var rounded = n - floor >= 0.5 ? floor + 1 : floor;
        return Math.CopySign(rounded, n);
    }
}
