namespace Excise.XfaJavaScript;

/// <summary>Reads, writes and calls the members of any value.</summary>
internal sealed class JsMembers(JsConvert convert, JsBudget budget, JsGlobals globals, JsPatternMethods patterns, JsDateMethods dates)
{
    private readonly JsStringMethods _strings = new(convert, budget, patterns);
    private readonly JsArrayMethods _arrays = new(convert, budget);

    /// <summary>The objects this script changed that a library had before it.</summary>
    public HashSet<object> Changed { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables of a library, which is started for it.</summary>
    public required Func<JsLibrary, JsScope> Open { get; init; }

    public object? Get(object? target, string name)
    {
        switch (target)
        {
            case null or JsUndefined:
                throw JsThrownException.TypeError($"Cannot read '{name}' of {(target is null ? "null" : "undefined")}");
            case JsLibrary library:
                return Open(library).Variables.TryGetValue(name, out var part) ? Known(part, name, library) : JsUndefined.Value;
            case JsClosure:
                throw new JsRefuseException($"'{name}' of a function");
            case IJsObject host:
                budget.HostUses++;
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
            case JsArrayValue { Named: { } named } when named.TryGetValue(name, out var stored):
                return stored;
            case JsBoxedValue boxed:
                return Get(boxed.Value, name);
            case JsRegExp regExp when !IsInherited(name) && !JsPatternMethods.Has(name):
                return name switch
                {
                    "source" => regExp.Pattern.Written(),
                    "global" => regExp.Pattern.Global,
                    "ignoreCase" => regExp.Pattern.IgnoreCase,
                    "multiline" => regExp.Pattern.Multiline,
                    "lastIndex" => regExp.LastIndex,
                    _ => throw new JsRefuseException($"'{name}' of a pattern"),
                };
            case JsMathObject when !IsInherited(name):
                return JsGlobals.MathMember(name);
            case JsAcrobatUtil:
                return JsAcrobatUtil.Member(name);
            case JsScriptGlobals:
                throw new JsRefuseException($"'{name}' of 'this' in a function that was not called on an object");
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
            case JsLibrary library:
                Open(library).Variables[name] = value;
                return;
            case IJsObject host:
                budget.HostUses++;
                if (!host.TrySet(name, JsConvert.ToHost(value)))
                    throw JsThrownException.TypeError($"Cannot write '{name}'");
                return;
            case JsArrayValue array when name == "length":
                Change(array);
                _arrays.SetLength(array, value);
                return;
            case JsArrayValue array when JsArrayMethods.IsIndex(name, out var index):
                Change(array);
                _arrays.SetAt(array, index, value);
                return;
            case JsArrayValue array when !IsInherited(name) && !JsArrayMethods.Has(name):
                Change(array);
                array.Named ??= new Dictionary<string, object?>(StringComparer.Ordinal);
                if (!array.Named.ContainsKey(name)) budget.ReserveObjects(1);
                array.Named[name] = value;
                return;
            case JsPlainObject plain when name != "__proto__":
                Change(plain);
                if (!plain.ContainsKey(name)) budget.ReserveObjects(1);
                plain[name] = value;
                return;
            case JsRegExp regExp when name == "lastIndex" && value is double at:
                patterns.SetLastIndex(regExp, at);
                return;
            case string or double or bool:
                return; // JavaScript ignores this.
            default:
                throw new JsRefuseException($"writing '{name}' on a built-in object");
        }
    }

    /// <summary>A variable of a library, unless an earlier script left something in it that was not kept.</summary>
    public static object? Known(object? value, string name, JsLibrary? library) => ReferenceEquals(value, JsLibrary.Forgotten)
        ? throw new JsRefuseException($"it needs what an earlier script left in '{name}' of '{library?.Name}', which was not kept")
        : value;

    private void Change(object container)
    {
        if (container is JsArrayValue { Kept: true } or JsPlainObject { Kept: true } or JsDateValue { Kept: true }) Changed.Add(container);
    }

    /// <summary>The names <c>for (name in target)</c> goes through.</summary>
    public IReadOnlyList<string> Names(object? target)
    {
        var names = target switch
        {
            JsScriptGlobals => throw new JsRefuseException("for in over 'this' in a function that was not called on an object"),
            null or JsUndefined or bool or double => [],
            string s => Enumerable.Range(0, s.Length).Select(i => JsNumberText.Format(i)).ToList(),
            JsArrayValue array => [.. Enumerable.Range(0, array.Count).Select(i => JsNumberText.Format(i)), .. array.Named?.Keys ?? Enumerable.Empty<string>()],
            // Whole numbers come first and in order, then the rest as they were added.
            JsPlainObject plain => [.. plain.Keys.Where(k => JsArrayMethods.IsIndex(k, out _)).OrderBy(k => uint.Parse(k, System.Globalization.CultureInfo.InvariantCulture)),
                .. plain.Keys.Where(k => !JsArrayMethods.IsIndex(k, out _))],
            _ => throw new JsRefuseException("for in over a form object"),
        };
        budget.ReserveObjects(names.Count);
        return names;
    }

    /// <summary>The <c>in</c> operator.</summary>
    public bool Has(object? target, string name) => target switch
    {
        IJsObject host => HasHost(host, name),
        JsPlainObject plain => plain.ContainsKey(name) || (plain is JsScriptGlobals ? throw new JsRefuseException("'in' on a built-in object") : IsInherited(name)),
        JsArrayValue array => name == "length" || IsInherited(name) || JsArrayMethods.Has(name) || array.Named?.ContainsKey(name) == true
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
                JsPlainObject plain and not JsScriptGlobals => plain.ContainsKey(key),
                JsArrayValue array => key == "length" || array.Named?.ContainsKey(key) == true || (JsArrayMethods.IsIndex(key, out var i) && i < array.Count),
                string s => key == "length" || (JsArrayMethods.IsIndex(key, out var i) && i < s.Length),
                _ => throw new JsRefuseException("hasOwnProperty on a built-in object"),
            };
        }
        return target switch
        {
            string s => _strings.Call(s, name, args),
            JsArrayValue array => CallArray(array, name, args),
            double d => CallNumber(d, name, args),
            JsRegExp regExp => patterns.Call(regExp, name, args.Count > 0 ? args[0] : JsUndefined.Value),
            JsDateValue date => CallDate(date, name, args),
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

    private object? CallArray(JsArrayValue array, string name, IReadOnlyList<object?> args)
    {
        if (name is "push" or "unshift" or "pop" or "shift" or "reverse" or "splice" or "sort") Change(array);
        return _arrays.Call(array, name, args);
    }

    private object? CallDate(JsDateValue date, string name, IReadOnlyList<object?> args)
    {
        if (JsDateMethods.Changes(name)) Change(date);
        return dates.Call(date, name, args);
    }

    private bool HasHost(IJsObject host, string name)
    {
        budget.HostUses++;
        return host.TryGet(name, out _);
    }

    public required Action<JsScriptCall> RunScript { get; init; }

    private const string MethodOwner = "method";

    private static JsThrownException NotAFunction(string name) =>
        JsThrownException.TypeError(name.Length == 0 ? "This value is not a function" : $"'{name}' is not a function");

    private bool TryCallHost(IJsObject host, string name, IReadOnlyList<object?> args, out object? result)
    {
        budget.HostUses++;
        var passed = args.Select(JsConvert.ToHost).ToList();
        if (!host.TryCall(name, passed, out result)) return false;
        if (result is JsScriptCall script)
        {
            RunScript(script);
            result = JsUndefined.Value;
        }
        result = convert.FromHost(result);
        return true;
    }

    /// <summary>
    /// A method, read or about to be called. One that JavaScript has and this library leaves out stops the script:
    /// answering <c>undefined</c> would send it down the wrong branch.
    /// </summary>
    private static object Method(object target, string name)
    {
        var (type, has, leftOut) = target switch
        {
            string => ("String", JsStringMethods.Has(name), name is "localeCompare"
                or "toLocaleLowerCase" or "toLocaleUpperCase" or "anchor" or "link" or "bold" or "italics" or "fontcolor"
                or "at" or "codePointAt" or "endsWith" or "includes" or "matchAll" or "normalize" or "padEnd" or "padStart"
                or "repeat" or "replaceAll" or "startsWith" or "trimEnd" or "trimLeft" or "trimRight" or "trimStart"),
            JsArrayValue => ("Array", JsArrayMethods.Has(name), name is "every" or "filter" or "forEach" or "map"
                or "reduce" or "reduceRight" or "some" or "at" or "copyWithin" or "entries" or "fill" or "find" or "findIndex"
                or "findLast" or "findLastIndex" or "flat" or "flatMap" or "includes" or "keys" or "toReversed" or "toSorted"
                or "toSpliced" or "values" or "with"),
            double => ("Number", name is "toFixed" or "toString" or "valueOf", name is "toExponential" or "toPrecision"),
            JsRegExp => ("RegExp", JsPatternMethods.Has(name), name is "compile"),
            JsDateValue => ("Date", JsDateMethods.Has(name), name is "toLocaleDateString" or "toLocaleTimeString"),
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
