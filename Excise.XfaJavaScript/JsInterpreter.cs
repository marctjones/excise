using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Excise.XfaJavaScript;

internal sealed class JsInterpreter
{
    private readonly IJsHost? _host;
    private readonly JsLimits _limits;
    private readonly CancellationToken _cancellation;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<string, object?> _globals = new(StringComparer.Ordinal);
    private long _steps;
    private long _stringChars;
    private int _objects;
    private int _callDepth;
    private object? _last;

    public JsInterpreter(IJsHost? host, JsLimits limits, CancellationToken cancellation)
    {
        _host = host;
        _limits = limits;
        _cancellation = cancellation;
    }

    public object? Run(JsScript script)
    {
        CheckTime();
        foreach (var stmt in script.Body)
            Exec(stmt);
        CheckTime();
        return JsConvert.BoxPublic(_last);
    }

    private void Exec(JsStmt stmt)
    {
        Tick();
        RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (stmt)
        {
            case JsEmpty:
                return;
            case JsExprStmt e:
                _last = Eval(e.Expr);
                return;
            case JsVar v:
                foreach (var (name, init) in v.Bindings)
                    _globals[name] = init == null ? JsUndefined.Value : Eval(init);
                return;
            case JsBlock b:
                foreach (var s in b.Body) Exec(s);
                return;
            case JsIf i:
                if (JsConvert.ToBoolean(Eval(i.Test))) Exec(i.Then);
                else if (i.Else != null) Exec(i.Else);
                return;
            case JsSwitch sw:
                ExecSwitch(sw);
                return;
            case JsTry t:
                ExecTry(t);
                return;
            case JsThrow th:
                throw new JsThrowValue(Eval(th.Value));
            case JsBreak:
                throw new JsBreakSignal();
            default:
                throw new JsRuntimeException("Unknown statement");
        }
    }

    private void ExecSwitch(JsSwitch sw)
    {
        var test = Eval(sw.Test);
        var matched = false;
        try
        {
            foreach (var c in sw.Cases)
            {
                if (!matched)
                {
                    if (c.Test == null) matched = true;
                    else if (JsConvert.StrictEquals(test, Eval(c.Test))) matched = true;
                }
                if (!matched) continue;
                foreach (var s in c.Body) Exec(s);
            }
        }
        catch (JsBreakSignal)
        {
        }
    }

    private void ExecTry(JsTry t)
    {
        try
        {
            Exec(t.Body);
        }
        catch (Exception ex) when (ex is JsThrowValue or JsRuntimeException)
        {
            if (t.Catch == null) throw;
            var saved = t.CatchName != null && _globals.TryGetValue(t.CatchName, out var old) ? old : null;
            var had = t.CatchName != null && _globals.ContainsKey(t.CatchName);
            if (t.CatchName != null)
                _globals[t.CatchName] = ex is JsThrowValue tv ? tv.Value : ex.Message;
            try { Exec(t.Catch); }
            finally
            {
                if (t.CatchName != null)
                {
                    if (had) _globals[t.CatchName] = saved;
                    else _globals.Remove(t.CatchName);
                }
            }
        }
        finally
        {
            if (t.Finally != null) Exec(t.Finally);
        }
    }

    private object? Eval(JsExpr expr)
    {
        Tick();
        RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (expr)
        {
            case JsNumber n: return n.Value;
            case JsString s: return s.Value;
            case JsLiteral l: return l.Value;
            case JsThis: return _host?.This ?? JsUndefined.Value;
            case JsName name: return GetName(name.Name);
            case JsUnary u: return EvalUnary(u);
            case JsUpdate up: return EvalUpdate(up);
            case JsBinary b: return EvalBinary(b);
            case JsLogical lg: return EvalLogical(lg);
            case JsAssign a: return EvalAssign(a);
            case JsConditional c:
                return JsConvert.ToBoolean(Eval(c.Test)) ? Eval(c.Then) : Eval(c.Else);
            case JsMember m:
                return GetProperty(Eval(m.Target), m.Name);
            case JsIndex ix:
                return GetProperty(Eval(ix.Target), JsConvert.ToJsString(Eval(ix.Index)));
            case JsCall call:
                return EvalCall(call);
            case JsNew n:
                return EvalNew(n);
            case JsArray arr:
                return EvalArray(arr);
            case JsObject obj:
                return EvalObject(obj);
            case JsSequence seq:
                Eval(seq.Left);
                return Eval(seq.Right);
            default:
                throw new JsRuntimeException("Unknown expression");
        }
    }

    private object? EvalUnary(JsUnary u)
    {
        if (u.Op == "typeof" && u.Operand is JsName n && !HasBinding(n.Name))
            return "undefined";
        var v = Eval(u.Operand);
        return u.Op switch
        {
            "+" => JsConvert.ToNumber(v),
            "-" => -JsConvert.ToNumber(v),
            "!" => !JsConvert.ToBoolean(v),
            "~" => (double)~ToInt32(v),
            "typeof" => JsConvert.TypeOf(v),
            _ => throw new JsRuntimeException("Unknown unary operator"),
        };
    }

    private object? EvalUpdate(JsUpdate up)
    {
        var current = JsConvert.ToNumber(ReadTarget(up.Target));
        var next = up.Op == "++" ? current + 1 : current - 1;
        WriteTarget(up.Target, next);
        return up.Prefix ? next : current;
    }

    private object? EvalLogical(JsLogical lg)
    {
        var left = Eval(lg.Left);
        if (lg.Op == "&&") return JsConvert.ToBoolean(left) ? Eval(lg.Right) : left;
        return JsConvert.ToBoolean(left) ? left : Eval(lg.Right);
    }

    private object? EvalBinary(JsBinary b)
    {
        var left = Eval(b.Left);
        var right = Eval(b.Right);
        switch (b.Op)
        {
            case "+":
                if (left is string || right is string)
                {
                    var s = JsConvert.ToJsString(left) + JsConvert.ToJsString(right);
                    ChargeString(s);
                    return s;
                }
                return JsConvert.ToNumber(left) + JsConvert.ToNumber(right);
            case "-": return JsConvert.ToNumber(left) - JsConvert.ToNumber(right);
            case "*": return JsConvert.ToNumber(left) * JsConvert.ToNumber(right);
            case "/": return JsConvert.ToNumber(left) / JsConvert.ToNumber(right);
            case "%": return JsConvert.ToNumber(left) % JsConvert.ToNumber(right);
            case "==": return JsConvert.LooseEquals(left, right);
            case "!=": return !JsConvert.LooseEquals(left, right);
            case "===": return JsConvert.StrictEquals(left, right);
            case "!==": return !JsConvert.StrictEquals(left, right);
            case "<": return Rel(left, right) is < 0;
            case ">": return Rel(left, right) is > 0;
            case "<=": return Rel(left, right) is 0 or < 0;
            case ">=": return Rel(left, right) is 0 or > 0;
            case "&": return (double)(ToInt32(left) & ToInt32(right));
            case "|": return (double)(ToInt32(left) | ToInt32(right));
            case "^": return (double)(ToInt32(left) ^ ToInt32(right));
            case "<<": return (double)(ToInt32(left) << (int)(ToUint32(right) & 31));
            case ">>": return (double)(ToInt32(left) >> (int)(ToUint32(right) & 31));
            case ">>>": return (double)(ToUint32(left) >> (int)(ToUint32(right) & 31));
            case "instanceof":
                throw new JsRefuseException("instanceof");
            case "in":
                return HasProperty(right, JsConvert.ToJsString(left));
            default:
                throw new JsRuntimeException("Unknown operator");
        }
    }

    private object? EvalAssign(JsAssign a)
    {
        object? value;
        if (a.Op == "=") value = Eval(a.Value);
        else
        {
            var current = ReadTarget(a.Target);
            var right = Eval(a.Value);
            value = a.Op switch
            {
                "+=" when current is string || right is string => Concat(current, right),
                "+=" => JsConvert.ToNumber(current) + JsConvert.ToNumber(right),
                "-=" => JsConvert.ToNumber(current) - JsConvert.ToNumber(right),
                "*=" => JsConvert.ToNumber(current) * JsConvert.ToNumber(right),
                "/=" => JsConvert.ToNumber(current) / JsConvert.ToNumber(right),
                "%=" => JsConvert.ToNumber(current) % JsConvert.ToNumber(right),
                _ => throw new JsRuntimeException("Unknown assignment"),
            };
        }
        WriteTarget(a.Target, value);
        return value;
    }

    private object? Concat(object? a, object? b)
    {
        var s = JsConvert.ToJsString(a) + JsConvert.ToJsString(b);
        ChargeString(s);
        return s;
    }

    private object? EvalCall(JsCall call)
    {
        if (++_callDepth > _limits.MaxCallDepth)
            throw new JsRefuseException($"call depth over {_limits.MaxCallDepth}");
        try
        {
            if (call.Callee is JsMember m)
            {
                var target = Eval(m.Target);
                var args = call.Arguments.Select(Eval).ToList();
                return CallMethod(target, m.Name, args);
            }
            if (call.Callee is JsIndex ix)
            {
                var target = Eval(ix.Target);
                var name = JsConvert.ToJsString(Eval(ix.Index));
                var args = call.Arguments.Select(Eval).ToList();
                return CallMethod(target, name, args);
            }
            if (call.Callee is JsName n)
            {
                var args = call.Arguments.Select(Eval).ToList();
                if (TryCallGlobal(n.Name, args, out var result)) return result;
                throw new JsRuntimeException($"'{n.Name}' is not a function");
            }
            Eval(call.Callee);
            foreach (var arg in call.Arguments) Eval(arg);
            throw new JsRuntimeException("This value cannot be called");
        }
        finally { _callDepth--; }
    }

    private object? EvalNew(JsNew n)
    {
        var callee = Eval(n.Callee);
        var args = n.Arguments.Select(Eval).ToList();
        var name = callee is JsBuiltin builtin ? builtin.Name
            : n.Callee is JsName id ? id.Name
            : n.Callee is JsMember m ? m.Name : "";
        if (name is "Date") throw new JsRefuseException("date");
        if (name is "RegExp") throw new JsRefuseException("pattern");
        if (name is "Function" or "eval") throw new JsRefuseException("function");
        if (name is "Array")
        {
            ChargeObject();
            if (args.Count == 1 && args[0] is double len)
            {
                if (len < 0 || len > _limits.MaxObjects || len != Math.Floor(len))
                    throw new JsRuntimeException("Bad array length");
                var sized = new JsArrayValue();
                GrowArray(sized, (int)len);
                return sized;
            }
            return new JsArrayValue(args);
        }
        if (name is "Object")
        {
            ChargeObject();
            return args.Count == 1 && args[0] is JsPlainObject or IJsObject ? args[0] : new JsPlainObject();
        }
        if (name is "String") return args.Count == 0 ? "" : JsConvert.ToJsString(args[0]);
        if (name is "Number") return args.Count == 0 ? 0d : JsConvert.ToNumber(args[0]);
        if (name is "Boolean") return args.Count != 0 && JsConvert.ToBoolean(args[0]);
        if (callee is IJsObject obj && obj.TryConstruct(args, out var made))
        {
            ChargeObject();
            return made;
        }
        throw new JsRefuseException("constructor");
    }

    private JsArrayValue EvalArray(JsArray arr)
    {
        ChargeObject();
        var value = new JsArrayValue();
        foreach (var e in arr.Elements)
            value.Add(e == null ? JsUndefined.Value : Eval(e));
        return value;
    }

    private JsPlainObject EvalObject(JsObject obj)
    {
        ChargeObject();
        var value = new JsPlainObject();
        foreach (var (key, expr) in obj.Properties)
            value.TrySet(key, Eval(expr));
        return value;
    }

    private object? GetName(string name)
    {
        if (_globals.TryGetValue(name, out var local)) return local;
        if (name == "NaN") return double.NaN;
        if (name == "Infinity") return double.PositiveInfinity;
        if (name == "undefined") return JsUndefined.Value;
        if (name == "Math") return JsMath.Value;
        if (name is "String" or "Number" or "Boolean" or "Array" or "Object") return JsBuiltin.Named(name);
        if (_host != null && _host.TryGetGlobal(name, out var host)) return host;
        throw new JsRuntimeException($"'{name}' is not defined");
    }

    private bool HasBinding(string name) =>
        _globals.ContainsKey(name) || name is "NaN" or "Infinity" or "undefined" or "Math"
            or "String" or "Number" or "Boolean" or "Array" or "Object"
        || (_host != null && _host.TryGetGlobal(name, out _));

    private static object? GetProperty(object? target, string name)
    {
        if (JsConvert.IsNullish(target))
            throw new JsRuntimeException($"Cannot read '{name}' of {JsConvert.ToJsString(target)}");
        if (target is string s)
        {
            if (name == "length") return (double)s.Length;
            if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)
                && i >= 0 && i < s.Length)
                return s[i].ToString();
            return JsUndefined.Value;
        }
        if (target is JsArrayValue arr)
        {
            if (name == "length") return (double)arr.Count;
            if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)
                && i >= 0 && i < arr.Count)
                return arr[i];
            return JsUndefined.Value;
        }
        if (target is IJsObject obj && obj.TryGet(name, out var value)) return value;
        return JsUndefined.Value;
    }

    private static bool HasProperty(object? target, string name)
    {
        if (JsConvert.IsNullish(target)) return false;
        if (target is string s) return name == "length" || (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i >= 0 && i < s.Length);
        if (target is JsArrayValue arr) return name == "length" || (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i >= 0 && i < arr.Count);
        if (target is IJsObject obj && obj.TryGet(name, out _)) return true;
        return false;
    }

    private object? CallMethod(object? target, string name, IReadOnlyList<object?> args)
    {
        if (target is string s) return CallString(s, name, args);
        if (target is JsArrayValue arr) return CallArray(arr, name, args);
        if (target is double or bool)
        {
            if (name is "toString" or "valueOf") return name == "valueOf" ? target : JsConvert.ToJsString(target);
            throw new JsRuntimeException($"'{name}' is not a function");
        }
        if (target is JsBuiltin builtin)
        {
            if (builtin.TryCall(name, args, out var builtinResult)) return builtinResult;
            throw new JsRuntimeException($"'{name}' is not a function");
        }
        if (target is IJsObject obj && obj.TryCall(name, args, out var result)) return result;
        if (name is "toString" or "valueOf") return name == "valueOf" ? target : JsConvert.ToJsString(target);
        throw new JsRuntimeException($"'{name}' is not a function");
    }

    private object? CallString(string s, string name, IReadOnlyList<object?> args)
    {
        string Need(int i) => i < args.Count ? JsConvert.ToJsString(args[i]) : "";
        int Index(int i, int fallback)
        {
            if (i >= args.Count) return fallback;
            var n = JsConvert.ToNumber(args[i]);
            if (double.IsNaN(n) || double.IsInfinity(n)) return fallback;
            return (int)n;
        }

        switch (name)
        {
            case "toString":
            case "valueOf":
                return s;
            case "toUpperCase":
                ChargeString(s);
                return s.ToUpperInvariant();
            case "toLowerCase":
                ChargeString(s);
                return s.ToLowerInvariant();
            case "charAt":
                {
                    var i = Index(0, 0);
                    return i >= 0 && i < s.Length ? s[i].ToString() : "";
                }
            case "charCodeAt":
                {
                    var i = Index(0, 0);
                    return i >= 0 && i < s.Length ? (double)s[i] : double.NaN;
                }
            case "indexOf":
                {
                    var needle = Need(0);
                    var from = Math.Clamp(Index(1, 0), 0, s.Length);
                    return (double)s.IndexOf(needle, from, StringComparison.Ordinal);
                }
            case "lastIndexOf":
                return (double)s.LastIndexOf(Need(0), StringComparison.Ordinal);
            case "substring":
                {
                    var a = Math.Clamp(Index(0, 0), 0, s.Length);
                    var b = args.Count > 1 ? Math.Clamp(Index(1, s.Length), 0, s.Length) : s.Length;
                    if (a > b) (a, b) = (b, a);
                    var part = s[a..b];
                    ChargeString(part);
                    return part;
                }
            case "substr":
                {
                    var start = Index(0, 0);
                    if (start < 0) start = Math.Max(s.Length + start, 0);
                    start = Math.Clamp(start, 0, s.Length);
                    var len = args.Count > 1 ? Math.Max(Index(1, s.Length), 0) : s.Length - start;
                    len = Math.Min(len, s.Length - start);
                    var part = s.Substring(start, len);
                    ChargeString(part);
                    return part;
                }
            case "slice":
                {
                    var a = Index(0, 0);
                    var b = args.Count > 1 ? Index(1, s.Length) : s.Length;
                    if (a < 0) a = Math.Max(s.Length + a, 0);
                    if (b < 0) b = Math.Max(s.Length + b, 0);
                    a = Math.Clamp(a, 0, s.Length);
                    b = Math.Clamp(b, 0, s.Length);
                    if (b < a) b = a;
                    var part = s[a..b];
                    ChargeString(part);
                    return part;
                }
            case "trim":
                {
                    var part = s.Trim();
                    ChargeString(part);
                    return part;
                }
            case "split":
                {
                    ChargeObject();
                    if (args.Count == 0) return new JsArrayValue([s]);
                    var sep = Need(0);
                    if (sep.Length == 0)
                    {
                        var chars = new JsArrayValue();
                        foreach (var ch in s) chars.Add(ch.ToString());
                        return chars;
                    }
                    return new JsArrayValue(s.Split(sep).Cast<object?>());
                }
            case "concat":
                {
                    var part = s + string.Concat(args.Select(JsConvert.ToJsString));
                    ChargeString(part);
                    return part;
                }
            case "replace":
                {
                    var needle = Need(0);
                    var repl = args.Count > 1 ? JsConvert.ToJsString(args[1]) : "undefined";
                    string part;
                    if (needle.Length == 0) part = repl + s;
                    else
                    {
                        var at = s.IndexOf(needle, StringComparison.Ordinal);
                        part = at < 0 ? s : string.Concat(s.AsSpan(0, at), repl, s.AsSpan(at + needle.Length));
                    }
                    ChargeString(part);
                    return part;
                }
            case "match":
            case "search":
                throw new JsRefuseException("pattern");
            default:
                throw new JsRuntimeException($"'{name}' is not a function");
        }
    }

    private object? CallArray(JsArrayValue arr, string name, IReadOnlyList<object?> args)
    {
        switch (name)
        {
            case "toString":
            case "join":
                {
                    var sep = name == "join" && args.Count > 0 ? JsConvert.ToJsString(args[0]) : ",";
                    var part = string.Join(sep, arr.Select(JsConvert.ToJsString));
                    ChargeString(part);
                    return part;
                }
            case "push":
                foreach (var a in args)
                {
                    GrowArray(arr, arr.Count + 1);
                    arr[^1] = a;
                }
                return (double)arr.Count;
            case "pop":
                if (arr.Count == 0) return JsUndefined.Value;
                var last = arr[^1];
                arr.RemoveAt(arr.Count - 1);
                return last;
            case "item":
                {
                    var i = args.Count == 0 ? 0 : (int)JsConvert.ToNumber(args[0]);
                    return i >= 0 && i < arr.Count ? arr[i] : JsUndefined.Value;
                }
            default:
                throw new JsRuntimeException($"'{name}' is not a function");
        }
    }

    private bool TryCallGlobal(string name, IReadOnlyList<object?> args, out object? result)
    {
        result = null;
        switch (name)
        {
            case "String":
                result = args.Count == 0 ? "" : JsConvert.ToJsString(args[0]);
                return true;
            case "Number":
                result = args.Count == 0 ? 0d : JsConvert.ToNumber(args[0]);
                return true;
            case "Boolean":
                result = args.Count != 0 && JsConvert.ToBoolean(args[0]);
                return true;
            case "parseInt":
                result = ParseInt(args);
                return true;
            case "parseFloat":
                result = args.Count == 0 ? double.NaN : JsConvert.ToNumber(args[0]);
                return true;
            case "isNaN":
                result = double.IsNaN(args.Count == 0 ? double.NaN : JsConvert.ToNumber(args[0]));
                return true;
            case "isFinite":
                {
                    var n = args.Count == 0 ? double.NaN : JsConvert.ToNumber(args[0]);
                    result = !double.IsNaN(n) && !double.IsInfinity(n);
                    return true;
                }
        }
        if (_globals.TryGetValue(name, out var local) && local is IJsObject localObj && localObj.TryCall("", args, out result))
            return true;
        if (_host != null && _host.TryGetGlobal(name, out var host) && host is IJsObject hostObj && hostObj.TryCall("", args, out result))
            return true;
        return false;
    }

    private static double ParseInt(IReadOnlyList<object?> args)
    {
        if (args.Count == 0) return double.NaN;
        var s = JsConvert.ToJsString(args[0]).Trim();
        var radix = args.Count > 1 ? (int)JsConvert.ToNumber(args[1]) : 10;
        if (radix == 0) radix = 10;
        if (radix < 2 || radix > 36) return double.NaN;
        var sign = 1;
        var i = 0;
        if (i < s.Length && s[i] is '+' or '-') { if (s[i] == '-') sign = -1; i++; }
        if (radix == 16 && i + 1 < s.Length && s[i] == '0' && s[i + 1] is 'x' or 'X') i += 2;
        var start = i;
        long value = 0;
        while (i < s.Length)
        {
            var d = Digit(s[i]);
            if (d < 0 || d >= radix) break;
            value = value * radix + d;
            i++;
        }
        return i == start ? double.NaN : sign * value;
    }

    private static int Digit(char c) =>
        c is >= '0' and <= '9' ? c - '0' :
        c is >= 'a' and <= 'z' ? c - 'a' + 10 :
        c is >= 'A' and <= 'Z' ? c - 'A' + 10 : -1;

    private object? ReadTarget(JsExpr target) => target switch
    {
        JsName n => GetNameAllowMissing(n.Name),
        JsMember m => GetProperty(Eval(m.Target), m.Name),
        JsIndex ix => GetProperty(Eval(ix.Target), JsConvert.ToJsString(Eval(ix.Index))),
        _ => throw new JsRuntimeException("Invalid assignment target"),
    };

    private object? GetNameAllowMissing(string name)
    {
        try { return GetName(name); }
        catch (JsRuntimeException) { return JsUndefined.Value; }
    }

    private void WriteTarget(JsExpr target, object? value)
    {
        switch (target)
        {
            case JsName n:
                if (_globals.ContainsKey(n.Name)) { _globals[n.Name] = value; return; }
                if (_host != null && _host.TryGetGlobal(n.Name, out var host) && host is IJsObject obj
                    && obj.TrySet("", value))
                    return;
                _globals[n.Name] = value;
                return;
            case JsMember m:
                SetProperty(Eval(m.Target), m.Name, value);
                return;
            case JsIndex ix:
                SetProperty(Eval(ix.Target), JsConvert.ToJsString(Eval(ix.Index)), value);
                return;
            default:
                throw new JsRuntimeException("Invalid assignment target");
        }
    }

    private void SetProperty(object? target, string name, object? value)
    {
        if (JsConvert.IsNullish(target))
            throw new JsRuntimeException($"Cannot write '{name}' of {JsConvert.ToJsString(target)}");
        if (target is JsArrayValue arr)
        {
            if (name == "length")
            {
                var n = (int)JsConvert.ToNumber(value);
                if (n < 0) throw new JsRuntimeException("Bad array length");
                GrowArray(arr, n);
                return;
            }
            if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i >= 0)
            {
                GrowArray(arr, i + 1);
                arr[i] = value;
                return;
            }
        }
        if (target is IJsObject obj)
        {
            if (!obj.TrySet(name, value))
                throw new JsRuntimeException($"Cannot write '{name}'");
            return;
        }
        throw new JsRuntimeException($"Cannot write '{name}'");
    }

    private static int? Rel(object? left, object? right)
    {
        var c = Compare(left, right);
        return c == int.MinValue ? null : c;
    }

    private static int Compare(object? left, object? right)
    {
        if (left is string a && right is string b) return string.CompareOrdinal(a, b);
        var x = JsConvert.ToNumber(left);
        var y = JsConvert.ToNumber(right);
        if (double.IsNaN(x) || double.IsNaN(y)) return int.MinValue;
        return x < y ? -1 : x > y ? 1 : 0;
    }

    private static int ToInt32(object? value)
    {
        var n = JsConvert.ToNumber(value);
        if (double.IsNaN(n) || double.IsInfinity(n)) return 0;
        return (int)(uint)(long)n;
    }

    private static uint ToUint32(object? value) => (uint)ToInt32(value);

    private void Tick()
    {
        if (++_steps > _limits.MaxSteps)
            throw new JsRefuseException($"step count over {_limits.MaxSteps}");
        if ((_steps & 0xFF) == 0) CheckTime();
    }

    private void CheckTime()
    {
        _cancellation.ThrowIfCancellationRequested();
        if (_clock.Elapsed > _limits.TimeLimit)
            throw new JsRefuseException($"time over {_limits.TimeLimit.TotalSeconds:0.#} s");
    }

    private void ChargeString(string s)
    {
        if (s.Length > _limits.MaxStringLength)
            throw new JsRefuseException($"string length over {_limits.MaxStringLength}");
        _stringChars += s.Length;
        if (_stringChars > _limits.MaxTotalStringChars)
            throw new JsRefuseException($"string total over {_limits.MaxTotalStringChars} characters");
    }

    private void ChargeObject()
    {
        if (++_objects > _limits.MaxObjects)
            throw new JsRefuseException($"object count over {_limits.MaxObjects}");
    }

    private void GrowArray(JsArrayValue arr, int length)
    {
        if (length < 0) throw new JsRuntimeException("Bad array length");
        if (length > _limits.MaxObjects)
            throw new JsRefuseException($"object count over {_limits.MaxObjects}");
        var added = length - arr.Count;
        if (added > 0)
        {
            if (_objects + added > _limits.MaxObjects)
                throw new JsRefuseException($"object count over {_limits.MaxObjects}");
            _objects += added;
        }
        while (arr.Count > length) arr.RemoveAt(arr.Count - 1);
        while (arr.Count < length) arr.Add(JsUndefined.Value);
    }
}
