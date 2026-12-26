namespace Excise.XfaJavaScript;

/// <summary>Reads, writes and calls the members of any value.</summary>
internal sealed class JsMembers(JsConvert convert, JsBudget budget, JsGlobals globals)
{
    private readonly JsStringMethods _strings = new(convert, budget);
    private readonly JsArrayMethods _arrays = new(convert, budget);

    public object? Get(object? target, string name)
    {
        switch (target)
        {
            case null or JsUndefined:
                throw JsThrownException.TypeError($"Cannot read '{name}' of {(target is null ? "null" : "undefined")}");
            case IJsObject host:
                return host.TryGet(name, out var value) ? convert.FromHost(value) : JsUndefined.Value;
            case JsPlainObject plain when plain.TryGetValue(name, out var own):
                return own;
            case string s when name == "length":
                return (double)s.Length;
            case string s when JsArrayMethods.IsIndex(name, out var i):
                return i < s.Length ? s[(int)i].ToString() : JsUndefined.Value;
            case JsArrayValue array when name == "length":
                return (double)array.Count;
            case JsArrayValue array when JsArrayMethods.IsIndex(name, out var i):
                return i < array.Count ? array[(int)i] : JsUndefined.Value;
            case JsBoxedValue boxed:
                return Get(boxed.Value, name);
            case JsMathObject when !IsInherited(name):
                return JsGlobals.MathMember(name);
            case JsFunctionValue function:
                return JsGlobals.FunctionMember(function, name);
            default:
                return Method(target, name);
        }
    }

    public void Set(object? target, string name, object? value)
    {
        switch (target)
        {
            case null or JsUndefined:
                throw JsThrownException.TypeError($"Cannot write '{name}' of {(target is null ? "null" : "undefined")}");
            case IJsObject host:
                if (!host.TrySet(name, JsConvert.ToHost(value)))
                    throw JsThrownException.TypeError($"Cannot write '{name}'");
                return;
            case JsArrayValue array when name == "length":
                _arrays.SetLength(array, value);
                return;
            case JsArrayValue array when JsArrayMethods.IsIndex(name, out var index):
                _arrays.SetAt(array, index, value);
                return;
            case JsPlainObject plain when name != "__proto__":
                if (!plain.ContainsKey(name)) budget.ReserveObjects(1);
                plain[name] = value;
                return;
            case string or double or bool:
                return; // JavaScript ignores this.
            default:
                throw new JsRefuseException($"writing '{name}' on a built-in object");
        }
    }

    /// <summary>The <c>in</c> operator.</summary>
    public bool Has(object? target, string name) => target switch
    {
        IJsObject host => host.TryGet(name, out _),
        JsPlainObject plain => plain.ContainsKey(name) || IsInherited(name),
        JsArrayValue array => name == "length" || IsInherited(name) || JsArrayMethods.Has(name)
            || (JsArrayMethods.IsIndex(name, out var i) && i < array.Count),
        null or JsUndefined or string or double or bool =>
            throw JsThrownException.TypeError($"Cannot use 'in' to search for '{name}' in this value"),
        _ => throw new JsRefuseException("'in' on a built-in object"),
    };

    public object? Call(object? target, string name, IReadOnlyList<object?> args)
    {
        if (target is IJsObject host)
        {
            if (TryCallHost(host, name, args, out var result)) return result;
            return name switch
            {
                "toString" => convert.ToText(host),
                "valueOf" => host,
                _ => throw NotAFunction(name),
            };
        }
        if (target is JsBoxedValue boxed)
            return name == "valueOf" ? boxed.Value : Call(boxed.Value, name, args);

        var member = Get(target, name);
        if (member is not JsFunctionValue { Owner: MethodOwner }) return CallValue(member, name, args);

        if (name == "hasOwnProperty")
        {
            var key = convert.ToText(args.Count > 0 ? args[0] : JsUndefined.Value);
            return target switch
            {
                JsPlainObject plain => plain.ContainsKey(key),
                JsArrayValue array => key == "length" || (JsArrayMethods.IsIndex(key, out var i) && i < array.Count),
                string s => key == "length" || (JsArrayMethods.IsIndex(key, out var i) && i < s.Length),
                _ => throw new JsRefuseException("hasOwnProperty on a built-in object"),
            };
        }
        return target switch
        {
            string s => _strings.Call(s, name, args),
            JsArrayValue array => _arrays.Call(array, name, args),
            double d => CallNumber(d, name, args),
            JsErrorValue error when name == "toString" => convert.ErrorText(error),
            _ when name == "valueOf" => target,
            _ => convert.ToText(target),
        };
    }

    /// <summary>Call a value that is not reached through an object, such as <c>parseInt</c> or a host's global function.</summary>
    public object? CallValue(object? callee, string name, IReadOnlyList<object?> args) => callee switch
    {
        JsFunctionValue function => globals.Call(function, args),
        IJsObject host when TryCallHost(host, "", args, out var result) => result,
        _ => throw NotAFunction(name),
    };

    private const string MethodOwner = "method";

    private static JsThrownException NotAFunction(string name) =>
        JsThrownException.TypeError(name.Length == 0 ? "This value is not a function" : $"'{name}' is not a function");

    private bool TryCallHost(IJsObject host, string name, IReadOnlyList<object?> args, out object? result)
    {
        var passed = args.Select(JsConvert.ToHost).ToList();
        if (!host.TryCall(name, passed, out result)) return false;
        result = convert.FromHost(result);
        return true;
    }

    /// <summary>
    /// A method, read or about to be called. One that JavaScript has and stage 1 leaves out stops the script:
    /// answering <c>undefined</c> would send it down the wrong branch.
    /// </summary>
    private static object Method(object target, string name)
    {
        var (type, has, leftOut) = target switch
        {
            string => ("String", JsStringMethods.Has(name), name is "localeCompare" or "match" or "search"
                or "toLocaleLowerCase" or "toLocaleUpperCase" or "anchor" or "link" or "bold" or "italics" or "fontcolor"
                or "at" or "codePointAt" or "endsWith" or "includes" or "matchAll" or "normalize" or "padEnd" or "padStart"
                or "repeat" or "replaceAll" or "startsWith" or "trimEnd" or "trimLeft" or "trimRight" or "trimStart"),
            JsArrayValue => ("Array", JsArrayMethods.Has(name), name is "every" or "filter" or "forEach" or "map"
                or "reduce" or "reduceRight" or "some" or "at" or "copyWithin" or "entries" or "fill" or "find" or "findIndex"
                or "findLast" or "findLastIndex" or "flat" or "flatMap" or "includes" or "keys" or "toReversed" or "toSorted"
                or "toSpliced" or "values" or "with"),
            double => ("Number", name is "toFixed" or "toString" or "valueOf", name is "toExponential" or "toPrecision"),
            _ => ("Object", name is "toString" or "valueOf", false),
        };
        if (has || name == "hasOwnProperty") return new JsFunctionValue(MethodOwner, name);
        if (leftOut || IsInherited(name)) throw new JsRefuseException($"{type} method '{name}'");
        return JsUndefined.Value;
    }

    /// <summary>What every object has from <c>Object.prototype</c>.</summary>
    private static bool IsInherited(string name) => name is "constructor" or "hasOwnProperty" or "isPrototypeOf"
        or "propertyIsEnumerable" or "toLocaleString" or "toString" or "valueOf" or "__proto__" or "__defineGetter__"
        or "__defineSetter__" or "__lookupGetter__" or "__lookupSetter__";

    private object CallNumber(double d, string name, IReadOnlyList<object?> args)
    {
        if (name == "valueOf") return d;
        var argument = args.Count > 0 ? args[0] : JsUndefined.Value;
        if (name == "toFixed")
        {
            var places = convert.ToWhole(argument);
            if (places is < 0 or > 100) throw JsThrownException.RangeError("toFixed() digits argument must be between 0 and 100");
            return JsNumberText.ToFixed(d, (int)places);
        }
        var radix = argument is JsUndefined ? 10 : convert.ToWhole(argument);
        if (radix is < 2 or > 36) throw JsThrownException.RangeError("toString() radix must be between 2 and 36");
        if (radix == 10 || !double.IsFinite(d)) return JsNumberText.Format(d);
        return JsNumberText.TryFormatWhole(d, (int)radix, out var text)
            ? text
            : throw new JsRefuseException("a fraction in another base");
    }
}
