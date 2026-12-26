using System.Runtime.CompilerServices;

namespace Excise.XfaJavaScript;

/// <summary>Runs one parsed script.</summary>
internal sealed class JsInterpreter
{
    private readonly IJsHost? _host;
    private readonly JsBudget _budget;
    private readonly JsConvert _convert;
    private readonly JsGlobals _globals;
    private readonly JsMembers _members;
    private readonly Dictionary<string, object?> _variables = new(StringComparer.Ordinal);
    private object? _last = JsUndefined.Value;

    public JsInterpreter(IJsHost? host, JsBudget budget)
    {
        _host = host;
        _budget = budget;
        _convert = new JsConvert(budget);
        _globals = new JsGlobals(_convert, budget);
        _members = new JsMembers(_convert, budget, _globals);
    }

    /// <summary>How a statement ended.</summary>
    private enum Flow { Next, Break }

    /// <summary>Runs the script and gives the value of its last expression statement.</summary>
    /// <remarks>
    /// As in ECMAScript 5.1, an <c>if</c> or <c>switch</c> that runs nothing leaves the earlier value. Later
    /// editions make it <c>undefined</c>.
    /// </remarks>
    public object? Run(JsScript script)
    {
        // JavaScript declares every var before the first statement.
        foreach (var name in script.Variables) _variables[name] = JsUndefined.Value;
        ExecAll(script.Body);
        _budget.CheckTime();
        return JsConvert.ToHost(_last);
    }

    private Flow ExecAll(IReadOnlyList<JsStmt> body)
    {
        foreach (var stmt in body)
            if (Exec(stmt) == Flow.Break) return Flow.Break;
        return Flow.Next;
    }

    private Flow Exec(JsStmt stmt)
    {
        _budget.Step();
        RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (stmt)
        {
            case JsEmpty:
                return Flow.Next;
            case JsExprStmt e:
                _last = Eval(e.Expr);
                return Flow.Next;
            case JsVar v:
                foreach (var (name, init) in v.Bindings)
                    if (init != null) _variables[name] = Eval(init);
                return Flow.Next;
            case JsBlock b:
                return ExecAll(b.Body);
            case JsIf i:
                foreach (var (test, then) in i.Branches)
                    if (JsConvert.ToBoolean(Eval(test))) return Exec(then);
                return i.Else == null ? Flow.Next : Exec(i.Else);
            case JsSwitch s:
                ExecSwitch(s);
                return Flow.Next;
            case JsTry t:
                return ExecTry(t);
            case JsThrow t:
                throw new JsThrownException(Eval(t.Value));
            case JsBreak:
                return Flow.Break;
            default:
                throw new InvalidOperationException($"No statement {stmt.GetType().Name}");
        }
    }

    private void ExecSwitch(JsSwitch s)
    {
        var value = Eval(s.Test);
        // Every case is tried before default, wherever default stands.
        var start = -1;
        for (var i = 0; i < s.Cases.Count && start < 0; i++)
            if (s.Cases[i].Test is { } test && JsConvert.StrictEquals(value, Eval(test))) start = i;
        for (var i = 0; i < s.Cases.Count && start < 0; i++)
            if (s.Cases[i].Test == null) start = i;
        if (start < 0) return;

        for (var i = start; i < s.Cases.Count; i++)
            if (ExecAll(s.Cases[i].Body) == Flow.Break) return;
    }

    /// <summary>Only the script's own errors are caught. A limit or a missing part stops the script past any catch or finally.</summary>
    private Flow ExecTry(JsTry t)
    {
        var flow = Flow.Next;
        JsThrownException? pending = null;
        try
        {
            flow = Exec(t.Body);
        }
        catch (JsThrownException ex)
        {
            pending = ex;
        }

        if (pending != null && t.Catch != null)
        {
            var thrown = pending.Value;
            pending = null;
            try
            {
                flow = ExecCatch(t.CatchName, thrown, t.Catch);
            }
            catch (JsThrownException ex)
            {
                pending = ex;
            }
        }

        // A break in finally replaces an error on its way out.
        if (t.Finally != null && Exec(t.Finally) == Flow.Break) return Flow.Break;
        return pending == null ? flow : throw pending;
    }

    private Flow ExecCatch(string? name, object? thrown, JsStmt body)
    {
        if (name == null) return Exec(body);
        var existed = _variables.TryGetValue(name, out var outer);
        _variables[name] = thrown;
        try
        {
            return Exec(body);
        }
        finally
        {
            if (existed) _variables[name] = outer;
            else _variables.Remove(name);
        }
    }

    private object? Eval(JsExpr expr)
    {
        _budget.Step();
        RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (expr)
        {
            case JsNumber n: return n.Value;
            case JsString s: return s.Value;
            case JsLiteral l: return l.Value;
            case JsThis: return _host == null ? JsUndefined.Value : _convert.FromHost(_host.This);
            case JsName or JsMember or JsIndex: return Read(Resolve(expr));
            case JsUnary u: return EvalUnary(u);
            case JsUpdate u: return EvalUpdate(u);
            case JsBinary b:
                {
                    var left = Eval(b.Left);
                    return Operate(b.Op, left, Eval(b.Right));
                }
            case JsLogical l:
                {
                    var left = Eval(l.Left);
                    return JsConvert.ToBoolean(left) == (l.Op == "&&") ? Eval(l.Right) : left;
                }
            case JsAssign a: return EvalAssign(a);
            case JsConditional c: return JsConvert.ToBoolean(Eval(c.Test)) ? Eval(c.Then) : Eval(c.Else);
            case JsCall call: return EvalCall(call);
            case JsNew n: return EvalNew(n);
            case JsArray a:
                _budget.ReserveObjects(a.Elements.Count + 1L);
                return new JsArrayValue(a.Elements.Select(e => e == null ? JsUndefined.Value : Eval(e)));
            case JsObject o:
                _budget.ReserveObjects(o.Properties.Count + 1L);
                var made = new JsPlainObject();
                foreach (var (key, value) in o.Properties) made[key] = Eval(value);
                return made;
            case JsSequence s:
                Eval(s.Left);
                return Eval(s.Right);
            default:
                throw new InvalidOperationException($"No expression {expr.GetType().Name}");
        }
    }

    private object? EvalUnary(JsUnary u)
    {
        if (u.Op == "typeof" && u.Operand is JsName n)
            return JsConvert.TypeOf(TryReadName(n.Name, out var named) ? named : JsUndefined.Value);
        var value = Eval(u.Operand);
        return u.Op switch
        {
            "+" => _convert.ToNumber(value),
            "-" => -_convert.ToNumber(value),
            "!" => !JsConvert.ToBoolean(value),
            "~" => (double)~_convert.ToInt32(value),
            "typeof" => JsConvert.TypeOf(value),
            "void" => JsUndefined.Value,
            _ => throw new InvalidOperationException($"No operator {u.Op}"),
        };
    }

    private object? EvalUpdate(JsUpdate u)
    {
        var target = Resolve(u.Target);
        var current = _convert.ToNumber(Read(target));
        var next = u.Op == "++" ? current + 1 : current - 1;
        Write(target, next);
        return u.Prefix ? next : current;
    }

    private object? EvalAssign(JsAssign a)
    {
        // The target is worked out before the value, and only once: a[i++] += 1 moves i by one.
        var target = Resolve(a.Target);
        object? value;
        if (a.Op == "=") value = Eval(a.Value);
        else
        {
            var current = Read(target);
            value = Operate(a.Op[..^1], current, Eval(a.Value));
        }
        Write(target, value);
        return value;
    }

    private object? Operate(string op, object? left, object? right)
    {
        switch (op)
        {
            case "+":
                {
                    left = _convert.ToPrimitive(left);
                    right = _convert.ToPrimitive(right);
                    if (left is not string && right is not string) return _convert.ToNumber(left) + _convert.ToNumber(right);
                    var a = _convert.ToText(left);
                    var b = _convert.ToText(right);
                    _budget.ReserveString((long)a.Length + b.Length);
                    return a + b;
                }
            case "==": return _convert.LooseEquals(left, right);
            case "!=": return !_convert.LooseEquals(left, right);
            case "===": return JsConvert.StrictEquals(left, right);
            case "!==": return !JsConvert.StrictEquals(left, right);
            case "<" or ">" or "<=" or ">=": return Compare(op, left, right);
            case "in": return _members.Has(right, _convert.ToText(left));
            case "-" or "*" or "/" or "%":
                {
                    var a = _convert.ToNumber(left);
                    var b = _convert.ToNumber(right);
                    return op switch { "-" => a - b, "*" => a * b, "/" => a / b, _ => a % b };
                }
            default:
                {
                    var a = _convert.ToInt32(left);
                    var b = _convert.ToInt32(right);
                    return op switch
                    {
                        "&" => (double)(a & b),
                        "|" => (double)(a | b),
                        "^" => (double)(a ^ b),
                        "<<" => (double)(a << (b & 31)),
                        ">>" => (double)(a >> (b & 31)),
                        ">>>" => (double)((uint)a >> (b & 31)),
                        _ => throw new InvalidOperationException($"No operator {op}"),
                    };
                }
        }
    }

    private bool Compare(string op, object? left, object? right)
    {
        left = _convert.ToPrimitive(left);
        right = _convert.ToPrimitive(right);
        if (left is string a && right is string b)
        {
            var order = string.CompareOrdinal(a, b);
            return op switch { "<" => order < 0, ">" => order > 0, "<=" => order <= 0, _ => order >= 0 };
        }
        var x = _convert.ToNumber(left);
        var y = _convert.ToNumber(right);
        return op switch { "<" => x < y, ">" => x > y, "<=" => x <= y, _ => x >= y };
    }

    private object? EvalCall(JsCall call)
    {
        if (call.Callee is JsMember or JsIndex)
        {
            var target = Resolve(call.Callee);
            if (JsConvert.IsNullish(target.Object)) return Read(target);
            return _members.Call(target.Object, target.Name, EvalAll(call.Arguments));
        }
        var callee = Eval(call.Callee);
        return _members.CallValue(callee, call.Callee is JsName n ? n.Name : "", EvalAll(call.Arguments));
    }

    private object? EvalNew(JsNew n)
    {
        var callee = Eval(n.Callee);
        var args = EvalAll(n.Arguments);
        if (callee is JsFunctionValue function) return _globals.Construct(function, args);
        if (callee is IJsObject host && host.TryConstruct(args.Select(JsConvert.ToHost).ToList(), out var made))
        {
            _budget.ReserveObjects(1);
            return _convert.FromHost(made);
        }
        throw JsThrownException.TypeError("This value is not a constructor");
    }

    private List<object?> EvalAll(IReadOnlyList<JsExpr> expressions)
    {
        var values = new List<object?>(expressions.Count);
        foreach (var expr in expressions) values.Add(Eval(expr));
        return values;
    }

    /// <summary>Something that can be read or written: a member of <see cref="Object"/>, or a name when <see cref="IsMember"/> is false.</summary>
    private readonly record struct Target(bool IsMember, object? Object, string Name);

    private Target Resolve(JsExpr expr)
    {
        switch (expr)
        {
            case JsName n:
                return new Target(false, null, n.Name);
            case JsMember m:
                return new Target(true, Eval(m.Target), m.Name);
            case JsIndex i:
                {
                    var target = Eval(i.Target);
                    return new Target(true, target, _convert.ToText(Eval(i.Index)));
                }
            default:
                throw new InvalidOperationException($"No target {expr.GetType().Name}");
        }
    }

    private object? Read(Target target)
    {
        if (target.IsMember) return _members.Get(target.Object, target.Name);
        return TryReadName(target.Name, out var value)
            ? value
            : throw JsThrownException.ReferenceError($"'{target.Name}' is not defined");
    }

    private void Write(Target target, object? value)
    {
        if (target.IsMember)
        {
            _members.Set(target.Object, target.Name, value);
            return;
        }
        if (!_variables.ContainsKey(target.Name))
        {
            if (target.Name is "NaN" or "Infinity") return; // JavaScript ignores this.
            if (JsGlobals.TryGet(target.Name, out _))
                throw new JsRefuseException($"assigning to '{target.Name}'");
            if (_host != null && _host.TrySetGlobal(target.Name, JsConvert.ToHost(value))) return;
        }
        _variables[target.Name] = value;
    }

    private bool TryReadName(string name, out object? value)
    {
        if (_variables.TryGetValue(name, out value) || JsGlobals.TryGet(name, out value)) return true;
        if (_host == null || !_host.TryGetGlobal(name, out value)) return false;
        value = _convert.FromHost(value);
        return true;
    }
}
