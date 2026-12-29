using System.Runtime.CompilerServices;

namespace Excise.XfaJavaScript;

/// <summary>Runs one parsed script.</summary>
internal sealed class JsInterpreter
{
    private IJsHost? _host;
    private readonly JsBudget _budget;
    private readonly JsConvert _convert;
    private readonly JsGlobals _globals;
    private readonly JsMembers _members;
    private readonly JsLibraries _libraries;
    private JsScope _scope = new(null);
    /// <summary>Null in a function that was not called on an object.</summary>
    private object? _this;
    private readonly JsScriptGlobals _globalThis = new();
    private int _callDepth;
    private int _scriptDepth;
    private object? _returned;
    private object? _last = JsUndefined.Value;

    public JsInterpreter(IJsHost? host, JsBudget budget)
    {
        _host = host;
        _budget = budget;
        _convert = new JsConvert(budget);
        var patterns = new JsPatternMethods(_convert, budget)
        {
            Invoke = (function, args) => Invoke(function, null, args),
            Changing = regExp =>
            {
                if (regExp.KeptIndex != null) _members!.Changed.Add(regExp);
            },
        };
        var dates = new JsDateMethods(_convert, budget);
        _convert.DateText = time =>
        {
            budget.ReserveString(40);
            return dates.Text(time);
        };
        _globals = new JsGlobals(_convert, budget, patterns, dates);
        _members = new JsMembers(_convert, budget, _globals, patterns, dates) { Open = OpenLibrary, RunScript = RunScript };
        _libraries = new JsLibraries(budget, _members.Changed);
    }

    /// <summary>How a statement ended.</summary>
    private enum Flow { Next, Break, Continue, Return }

    /// <summary>Runs the script and gives the value of its last expression statement.</summary>
    /// <remarks>
    /// As in ECMAScript 5.1, an <c>if</c> or <c>switch</c> that runs nothing leaves the earlier value. Later
    /// editions make it <c>undefined</c>.
    /// </remarks>
    public object? Run(JsScript script)
    {
        return Whole(() =>
        {
            _this = _host == null ? JsUndefined.Value : _convert.FromHost(_host.This);
            Declare(script);
            ExecAll(script.Body);
            _budget.CheckTime();
            return JsConvert.ToHost(_last);
        });
    }

    /// <summary>Run another script of the form inside this one. It has its own variables, and shares the libraries and limits.</summary>
    private void RunScript(JsScriptCall call)
    {
        var host = _host;
        try
        {
            if (call.Program.Script is not { } script) throw new JsRefuseException($"{call.What}: {call.Program.Reason}");
            if (++_scriptDepth > _budget.Limits.MaxScriptDepth)
                throw new JsRefuseException($"the form's scripts start each other without end, the last one {call.What}", JsLimit.Rounds);
            _budget.Step();
            _host = call.Host;
            Inside(new JsScope(null), _convert.FromHost(call.Host.This), () =>
            {
                _last = JsUndefined.Value;
                Declare(script);
                ExecAll(script.Body);
                call.Finished?.Invoke(JsConvert.ToHost(_last));
            });
            _scriptDepth--;
        }
        catch (JsThrownException ex)
        {
            throw new JsRefuseException($"{call.What}: {ex.Describe()}");
        }
        finally
        {
            _host = host;
            call.Left?.Invoke();
        }
    }

    /// <summary>Start a library and do nothing else.</summary>
    public object? Start(JsLibrary library) => Whole(() =>
    {
        OpenLibrary(library);
        return JsUndefined.Value;
    });

    private object? Whole(Func<object?> run)
    {
        var finished = false;
        try
        {
            var value = run();
            _libraries.Commit();
            finished = true;
            return value;
        }
        finally
        {
            if (!finished) _libraries.Abandon();
        }
    }

    /// <summary>JavaScript declares every function and every var before the first statement.</summary>
    private void Declare(JsScript script)
    {
        foreach (var code in script.Functions) _scope.Variables[code.Name] = Close(code);
        foreach (var name in script.Variables) _scope.Variables.TryAdd(name, JsUndefined.Value);
    }

    private JsClosure Close(JsFunctionCode code)
    {
        _budget.ReserveObjects(1);
        return new JsClosure(code, _scope);
    }

    private JsScope OpenLibrary(JsLibrary library) => _libraries.Open(library, (opened, scope) =>
        Inside(scope, opened, () =>
        {
            Declare(opened.Script!);
            ExecAll(opened.Script!.Body);
        }));

    private object? Invoke(JsClosure function, object? self, List<object?> args)
    {
        var code = function.Code;
        _budget.Call(code, _callDepth + 1);
        var scope = new JsScope(function.Scope);
        if (code is { IsExpression: true, Name.Length: > 0 }) scope.Variables[code.Name] = function;
        for (var i = 0; i < code.Parameters.Count; i++)
            scope.Variables[code.Parameters[i]] = i < args.Count ? args[i] : JsUndefined.Value;

        object? result = JsUndefined.Value;
        Inside(scope, self, () =>
        {
            Declare(code.Script);
            if (ExecAll(code.Script.Body) == Flow.Return) result = _returned;
        });
        return result;
    }

    private void Inside(JsScope scope, object? self, Action run)
    {
        var (outer, outerThis, last) = (_scope, _this, _last);
        (_scope, _this) = (scope, self);
        _callDepth++;
        try
        {
            run();
        }
        finally
        {
            (_scope, _this, _last) = (outer, outerThis, last);
            _callDepth--;
        }
    }

    private Flow ExecAll(IReadOnlyList<JsStmt> body)
    {
        foreach (var stmt in body)
            if (Exec(stmt) is var flow and not Flow.Next) return flow;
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
                    if (init != null) Write(new Target(false, null, name), Eval(init));
                return Flow.Next;
            case JsBlock b:
                return ExecAll(b.Body);
            case JsIf i:
                foreach (var (test, then) in i.Branches)
                    if (JsConvert.ToBoolean(Eval(test))) return Exec(then);
                return i.Else == null ? Flow.Next : Exec(i.Else);
            case JsSwitch s:
                return ExecSwitch(s);
            case JsLoop l:
                return ExecLoop(l);
            case JsForIn f:
                return ExecForIn(f);
            case JsTry t:
                return ExecTry(t);
            case JsThrow t:
                throw new JsThrownException(Eval(t.Value));
            case JsBreak:
                return Flow.Break;
            case JsContinue:
                return Flow.Continue;
            case JsReturn r:
                _returned = r.Value == null ? JsUndefined.Value : Eval(r.Value);
                return Flow.Return;
            default:
                throw new InvalidOperationException($"No statement {stmt.GetType().Name}");
        }
    }

    private Flow ExecLoop(JsLoop loop)
    {
        if (loop.Init != null) Exec(loop.Init);
        var watch = new JsLoopWatch(loop.Place, _budget);
        var visible = Visible;
        for (var first = true; ; first = false)
        {
            _budget.Step();
            watch.Round(visible, _host);
            if (!first && loop.Step != null) Eval(loop.Step);
            if ((loop.TestFirst || !first) && loop.Test != null && !JsConvert.ToBoolean(Eval(loop.Test))) return Flow.Next;
            var flow = Exec(loop.Body);
            if (flow == Flow.Break) return Flow.Next;
            if (flow == Flow.Return) return flow;
        }
    }

    /// <summary>All that the code running now can reach, but for the host.</summary>
    private IEnumerable<object?> Visible() => [_scope, _this, _globalThis, .. _libraries.Scopes];

    private Flow ExecForIn(JsForIn loop)
    {
        if (loop.Declare != null) Exec(loop.Declare);
        var over = Eval(loop.Over);
        foreach (var name in _members.Names(over))
        {
            _budget.Step();
            if (over is JsArrayValue && !_members.Has(over, name)) continue; // gone since
            Write(Resolve(loop.Target), name);
            var flow = Exec(loop.Body);
            if (flow == Flow.Break) return Flow.Next;
            if (flow == Flow.Return) return flow;
        }
        return Flow.Next;
    }

    private Flow ExecSwitch(JsSwitch s)
    {
        var value = Eval(s.Test);
        // Every case is tried before default, wherever default stands.
        var start = -1;
        for (var i = 0; i < s.Cases.Count && start < 0; i++)
            if (s.Cases[i].Test is { } test && JsConvert.StrictEquals(value, Eval(test))) start = i;
        for (var i = 0; i < s.Cases.Count && start < 0; i++)
            if (s.Cases[i].Test == null) start = i;
        if (start < 0) return Flow.Next;

        for (var i = start; i < s.Cases.Count; i++)
        {
            var flow = ExecAll(s.Cases[i].Body);
            if (flow == Flow.Break) return Flow.Next;
            if (flow != Flow.Next) return flow;
        }
        return Flow.Next;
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

        // A way out in finally replaces the error or the value on its way out.
        if (t.Finally != null)
        {
            var returned = _returned;
            if (Exec(t.Finally) is var last and not Flow.Next) return last;
            _returned = returned;
        }
        return pending == null ? flow : throw pending;
    }

    private Flow ExecCatch(string? name, object? thrown, JsStmt body)
    {
        if (name == null) return Exec(body);
        var outer = _scope;
        _scope = new JsScope(outer);
        _scope.Variables[name] = thrown;
        try
        {
            return Exec(body);
        }
        finally
        {
            _scope = outer;
        }
    }

    private object? Eval(JsExpr expr)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        _budget.Step();
        RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (expr)
        {
            case JsNumber n: return n.Value;
            case JsString s: return s.Value;
            case JsLiteral l: return l.Value;
            case JsThis: return _this ??= _globalThis;
            case JsFunctionExpr f: return Close(f.Code);
            case JsPatternExpr p:
                _budget.ReserveObjects(1);
                return new JsRegExp(p.Pattern);
            case JsLeftOut l: throw new JsRefuseException(l.Construct);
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
                    left = _convert.ToOperand(left);
                    right = _convert.ToOperand(right);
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
            if (target.Object is JsLibrary or JsPlainObject or JsArrayValue { Named: not null }
                && _members.Get(target.Object, target.Name) is JsClosure method)
                return Invoke(method, target.Object, EvalAll(call.Arguments));
            return _members.Call(target.Object, target.Name, EvalAll(call.Arguments));
        }
        var callee = Eval(call.Callee);
        if (callee is JsClosure function) return Invoke(function, null, EvalAll(call.Arguments));
        return _members.CallValue(callee, call.Callee is JsName n ? n.Name : "", EvalAll(call.Arguments));
    }

    private object? EvalNew(JsNew n)
    {
        var callee = Eval(n.Callee);
        var args = EvalAll(n.Arguments);
        // The form's own "Date" can't be made anew, so this is JavaScript's.
        if (n.Callee is JsName { Name: "Date" } && callee is (JsLibrary or IJsObject)) JsGlobals.TryGet("Date", out callee);
        if (callee is JsClosure) throw new JsRefuseException("new with a function of the script");
        if (callee is JsFunctionValue function) return _globals.Construct(function, args);
        if (callee is IJsObject) _budget.HostUses++;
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
        for (var scope = _scope; scope != null; scope = scope.Parent)
        {
            if (!scope.Variables.ContainsKey(target.Name)) continue;
            // The variables of a library itself are compared when the script ends.
            if (scope is { Kept: true, Parent: not null }) _members.Changed.Add(scope);
            scope.Variables[target.Name] = value;
            return;
        }

        if (target.Name is "NaN" or "Infinity") return; // JavaScript ignores this.
        if (JsGlobals.TryGet(target.Name, out _))
            throw new JsRefuseException($"assigning to '{target.Name}'");
        if (_host != null && value is not (JsClosure or JsLibrary))
        {
            _budget.HostUses++;
            if (_host.TrySetGlobal(target.Name, JsConvert.ToHost(value))) return;
        }
        _scope.Outermost.Variables[target.Name] = value;
    }

    private bool TryReadName(string name, out object? value)
    {
        for (var scope = _scope; scope != null; scope = scope.Parent)
        {
            if (!scope.Variables.TryGetValue(name, out value)) continue;
            JsMembers.Known(value, name, scope.Library);
            return true;
        }
        // Real forms have a script or a field of their own called Date, and use it by that name.
        if (name == "Date" && TryReadHost(name, out value)) return true;
        if (JsGlobals.TryGet(name, out value)) return true;
        if (JsGlobals.IsLeftOut(name)) throw new JsRefuseException(name);
        if (TryReadHost(name, out value) || _globalThis.TryGetValue(name, out value)) return true;
        // Acrobat's own, for the scripts of a form.
        if (name != "util" || _host == null) return false;
        value = JsAcrobatUtil.Value;
        return true;
    }

    private bool TryReadHost(string name, out object? value)
    {
        value = null;
        if (_host == null) return false;
        _budget.HostUses++;
        if (!(_scope.Library is { } library ? _host.TryGetGlobal(name, library, out value) : _host.TryGetGlobal(name, out value))) return false;
        if (value is JsLibrary) _budget.HostUses--; // always the same one
        value = _convert.FromHost(value);
        return true;
    }
}
