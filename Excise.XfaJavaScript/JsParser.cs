using System.Runtime.CompilerServices;
using static Excise.XfaJavaScript.JsTokenKind;

namespace Excise.XfaJavaScript;

internal sealed class JsParser
{
    private readonly JsLexer _lexer;
    private readonly JsLimits _limits;
    private JsToken _current;
    private int _depth;
    private int _switchDepth;
    private readonly HashSet<string> _variables = new(StringComparer.Ordinal);
    private readonly HashSet<string> _leftOut = new(StringComparer.Ordinal);

    private JsParser(string text, JsLimits limits)
    {
        _limits = limits;
        _lexer = new JsLexer(text, limits);
        _current = _lexer.Next();
    }

    public static JsScript Parse(string text, JsLimits limits) => new JsParser(text, limits).ParseScript();

    private JsScript ParseScript()
    {
        var body = ParseStatementList(RightBrace, Eof);
        if (_current.Kind != Eof) throw Error($"Unexpected '{TokenText()}'");
        // A script may have a variable of its own by one of these names, declared further down.
        if (_leftOut.FirstOrDefault(n => !_variables.Contains(n)) is { } leftOut) throw Refuse(leftOut);
        return new JsScript(_variables, body);
    }

    private List<JsStmt> ParseStatementList(params JsTokenKind[] ends)
    {
        var list = new List<JsStmt>();
        while (!ends.Contains(_current.Kind) && _current.Kind != Eof)
        {
            if (_current.Kind == Semicolon) { Advance(); continue; }
            list.Add(ParseStatement());
        }
        return list;
    }

    private JsStmt ParseStatement()
    {
        Enter();
        try
        {
            switch (_current.Kind)
            {
                case Semicolon:
                    Advance();
                    return new JsEmpty();
                case LeftBrace:
                    return ParseBlock();
                case Var:
                    return ParseVar();
                case Let:
                    throw Refuse("let");
                case Const:
                    throw Refuse("const");
                case If:
                    return ParseIf();
                case Switch:
                    return ParseSwitch();
                case Try:
                    return ParseTry();
                case Throw:
                    return ParseThrow();
                case Break:
                    return ParseBreak();
                case For:
                case While:
                case Do:
                    throw Refuse("loop");
                case Function:
                    throw Refuse("function");
                case Class:
                    throw Refuse("class");
                case With:
                    throw Refuse("with");
                case Return:
                    throw Refuse("return");
                case Continue:
                    throw Refuse("loop");
                case Debugger:
                    throw Refuse("debugger");
                default:
                    return ParseExpressionStatement();
            }
        }
        finally { _depth--; }
    }

    private JsStmt ParseBlock()
    {
        Expect(LeftBrace);
        var body = ParseStatementList(RightBrace);
        Expect(RightBrace);
        return new JsBlock(body);
    }

    private JsStmt ParseVar()
    {
        Advance();
        var bindings = new List<(string, JsExpr?)>();
        while (true)
        {
            if (_current.Kind != Identifier) throw Error("Expected a name");
            var name = _current.Text;
            RefuseName(name);
            _variables.Add(name);
            Advance();
            JsExpr? init = null;
            if (_current.Kind == Assign)
            {
                Advance();
                init = ParseAssignment();
            }
            bindings.Add((name, init));
            if (_current.Kind != Comma) break;
            Advance();
        }
        EndStatement();
        return new JsVar(bindings);
    }

    private JsStmt ParseIf()
    {
        var branches = new List<(JsExpr, JsStmt)>();
        while (true)
        {
            Expect(If);
            Expect(LeftParen);
            var test = ParseExpression();
            Expect(RightParen);
            branches.Add((test, ParseStatement()));
            if (_current.Kind != Else) return new JsIf(branches, null);
            Advance();
            if (_current.Kind != If) return new JsIf(branches, ParseStatement());
        }
    }

    private JsStmt ParseSwitch()
    {
        Advance();
        Expect(LeftParen);
        var test = ParseExpression();
        Expect(RightParen);
        Expect(LeftBrace);
        var cases = new List<JsSwitchCase>();
        _switchDepth++;
        try
        {
            while (_current.Kind is Case or Default)
            {
                JsExpr? match = null;
                if (_current.Kind == Case)
                {
                    Advance();
                    match = ParseExpression();
                }
                else
                {
                    if (cases.Exists(c => c.Test == null)) throw Error("A second default");
                    Advance();
                }
                Expect(Colon);
                var body = new List<JsStmt>();
                while (_current.Kind is not (Case or Default or RightBrace or Eof))
                {
                    if (_current.Kind == Semicolon) { Advance(); continue; }
                    body.Add(ParseStatement());
                }
                cases.Add(new JsSwitchCase(match, body));
            }
        }
        finally { _switchDepth--; }
        Expect(RightBrace);
        return new JsSwitch(test, cases);
    }

    private JsStmt ParseTry()
    {
        Advance();
        if (_current.Kind != LeftBrace) throw Error("Expected a try block");
        var body = ParseBlock();
        string? catchName = null;
        JsStmt? catchBody = null;
        JsStmt? finallyBody = null;
        if (_current.Kind == Catch)
        {
            Advance();
            if (_current.Kind == LeftParen)
            {
                Advance();
                if (_current.Kind != Identifier) throw Error("Expected a catch name");
                catchName = _current.Text;
                Advance();
                Expect(RightParen);
            }
            if (_current.Kind != LeftBrace) throw Error("Expected a catch block");
            catchBody = ParseBlock();
        }
        if (_current.Kind == Finally)
        {
            Advance();
            if (_current.Kind != LeftBrace) throw Error("Expected a finally block");
            finallyBody = ParseBlock();
        }
        if (catchBody == null && finallyBody == null) throw Error("Expected catch or finally");
        return new JsTry(body, catchName, catchBody, finallyBody);
    }

    private JsStmt ParseThrow()
    {
        Advance();
        if (_current.NewlineBefore || _current.Kind is Semicolon or RightBrace or Eof)
            throw Error("throw needs a value");
        var value = ParseExpression();
        EndStatement();
        return new JsThrow(value);
    }

    private JsStmt ParseBreak()
    {
        Advance();
        if (_current.Kind == Identifier && !_current.NewlineBefore)
            throw Refuse("labelled break");
        if (_switchDepth == 0) throw Refuse("break outside switch");
        EndStatement();
        return new JsBreak();
    }

    private JsStmt ParseExpressionStatement()
    {
        var expr = ParseExpression();
        if (expr is JsName && _current.Kind == Colon) throw Refuse("label");
        EndStatement();
        return new JsExprStmt(expr);
    }

    private JsExpr ParseExpression()
    {
        var left = ParseAssignment();
        while (_current.Kind == Comma)
        {
            Advance();
            left = new JsSequence(left, ParseAssignment());
        }
        return left;
    }

    private JsExpr ParseAssignment()
    {
        Enter();
        try
        {
            var left = ParseConditional();
            if (_current.Kind is not (Assign or OperatorAssign)) return left;
            var op = _current.Text;
            RequireTarget(left);
            Advance();
            return new JsAssign(op, left, ParseAssignment());
        }
        finally { _depth--; }
    }

    private JsExpr ParseConditional()
    {
        var test = ParseOr();
        if (_current.Kind != Question) return test;
        Advance();
        var then = ParseAssignment();
        Expect(Colon);
        var otherwise = ParseAssignment();
        return new JsConditional(test, then, otherwise);
    }

    private JsExpr ParseOr() => ParseBinary(ParseAnd, OrOr, "||", logical: true);
    private JsExpr ParseAnd() => ParseBinary(ParseBitOr, AndAnd, "&&", logical: true);
    private JsExpr ParseBitOr() => ParseBinary(ParseBitXor, Pipe, "|");
    private JsExpr ParseBitXor() => ParseBinary(ParseBitAnd, Caret, "^");
    private JsExpr ParseBitAnd() => ParseBinary(ParseEquality, Amp, "&");

    private JsExpr ParseEquality()
    {
        var left = ParseRelational();
        while (_current.Kind is Eq or Ne or EqEq or NeEq)
        {
            var op = _current.Text;
            Advance();
            left = new JsBinary(op, left, ParseRelational());
        }
        return left;
    }

    private JsExpr ParseRelational()
    {
        var left = ParseShift();
        while (_current.Kind is Lt or Le or Gt or Ge or Instanceof or In)
        {
            if (_current.Kind == Instanceof) throw Refuse("instanceof");
            var op = _current.Kind == In ? "in" : _current.Text;
            Advance();
            left = new JsBinary(op, left, ParseShift());
        }
        return left;
    }

    private JsExpr ParseShift()
    {
        var left = ParseAdd();
        while (_current.Kind is Shl or Shr or UShr)
        {
            var op = _current.Text;
            Advance();
            left = new JsBinary(op, left, ParseAdd());
        }
        return left;
    }

    private JsExpr ParseAdd()
    {
        var left = ParseMul();
        while (_current.Kind is Plus or Minus)
        {
            var op = _current.Text;
            Advance();
            left = new JsBinary(op, left, ParseMul());
        }
        return left;
    }

    private JsExpr ParseMul()
    {
        var left = ParseUnary();
        while (_current.Kind is Star or Slash or Percent)
        {
            var op = _current.Text;
            Advance();
            left = new JsBinary(op, left, ParseUnary());
        }
        return left;
    }

    private JsExpr ParseUnary()
    {
        Enter();
        try
        {
            switch (_current.Kind)
            {
                case Plus: Advance(); return new JsUnary("+", ParseUnary());
                case Minus: Advance(); return new JsUnary("-", ParseUnary());
                case Bang: Advance(); return new JsUnary("!", ParseUnary());
                case Tilde: Advance(); return new JsUnary("~", ParseUnary());
                case Typeof: Advance(); return new JsUnary("typeof", ParseUnary());
                case JsTokenKind.Void: Advance(); return new JsUnary("void", ParseUnary());
                case Delete: throw Refuse("delete");
                case PlusPlus: Advance(); return new JsUpdate("++", RequireTarget(ParseUnary()), Prefix: true);
                case MinusMinus: Advance(); return new JsUpdate("--", RequireTarget(ParseUnary()), Prefix: true);
                default: return ParsePostfix();
            }
        }
        finally { _depth--; }
    }

    private JsExpr ParsePostfix()
    {
        var expr = ParseCallMember(ParsePrimary());
        if (_current.Kind is PlusPlus or MinusMinus && !_current.NewlineBefore)
        {
            var op = _current.Text;
            RequireTarget(expr);
            Advance();
            return new JsUpdate(op, expr, Prefix: false);
        }
        return expr;
    }

    private JsExpr ParseCallMember(JsExpr expr)
    {
        while (true)
        {
            if (_current.Kind == Dot)
            {
                Advance();
                if (_current.Kind != Identifier && !IsKeywordName(_current.Kind))
                    throw Error("Expected a property name");
                var name = _current.Text;
                Advance();
                expr = new JsMember(expr, name);
                continue;
            }
            if (_current.Kind == LeftBracket)
            {
                Advance();
                var index = ParseExpression();
                Expect(RightBracket);
                expr = new JsIndex(expr, index);
                continue;
            }
            if (_current.Kind == LeftParen)
            {
                if (expr is JsMember { Name: "match" or "search" })
                    throw Refuse("pattern");
                expr = new JsCall(expr, ParseArguments());
                continue;
            }
            break;
        }
        return expr;
    }

    private JsExpr ParsePrimary()
    {
        switch (_current.Kind)
        {
            case Number:
                {
                    var n = _current.Number;
                    Advance();
                    return new JsNumber(n);
                }
            case JsTokenKind.String:
                {
                    var s = _current.Text;
                    Advance();
                    return new JsString(s);
                }
            case True: Advance(); return new JsLiteral(true);
            case False: Advance(); return new JsLiteral(false);
            case Null: Advance(); return new JsLiteral(null);
            case Undefined: Advance(); return new JsLiteral(JsUndefined.Value);
            case This: Advance(); return new JsThis();
            case Identifier:
                {
                    var name = _current.Text;
                    RefuseName(name);
                    if (JsGlobals.IsLeftOut(name)) _leftOut.Add(name);
                    Advance();
                    return new JsName(name);
                }
            case LeftParen:
                Advance();
                if (_current.Kind == RightParen) throw Refuse("function"); // () => ...
                var inner = ParseExpression();
                Expect(RightParen);
                return inner;
            case LeftBracket:
                return ParseArray();
            case LeftBrace:
                return ParseObject();
            case New:
                return ParseNew();
            case Function:
                throw Refuse("function");
            case Slash:
            case OperatorAssign when _current.Text == "/=":
                throw Refuse("pattern");
            default:
                throw Error($"Unexpected '{TokenText()}'");
        }
    }

    private JsExpr ParseNew()
    {
        Advance();
        var callee = ParsePrimary();
        callee = ParseMemberOnly(callee);
        IReadOnlyList<JsExpr> args = _current.Kind == LeftParen ? ParseArguments() : [];
        return new JsNew(callee, args);
    }

    private JsExpr ParseMemberOnly(JsExpr expr)
    {
        while (_current.Kind is Dot or LeftBracket)
        {
            if (_current.Kind == Dot)
            {
                Advance();
                if (_current.Kind != Identifier && !IsKeywordName(_current.Kind))
                    throw Error("Expected a property name");
                var name = _current.Text;
                Advance();
                expr = new JsMember(expr, name);
            }
            else
            {
                Advance();
                var index = ParseExpression();
                Expect(RightBracket);
                expr = new JsIndex(expr, index);
            }
        }
        return expr;
    }

    private List<JsExpr> ParseArguments()
    {
        Expect(LeftParen);
        var args = new List<JsExpr>();
        if (_current.Kind != RightParen)
        {
            while (true)
            {
                args.Add(ParseAssignment());
                if (_current.Kind != Comma) break;
                Advance();
            }
        }
        Expect(RightParen);
        return args;
    }

    private JsExpr ParseArray()
    {
        Expect(LeftBracket);
        var items = new List<JsExpr?>();
        while (_current.Kind != RightBracket)
        {
            if (_current.Kind == Comma) { items.Add(null); Advance(); continue; }
            items.Add(ParseAssignment());
            if (_current.Kind == Comma) Advance();
            else break;
        }
        Expect(RightBracket);
        return new JsArray(items);
    }

    private JsExpr ParseObject()
    {
        Expect(LeftBrace);
        var props = new List<(string, JsExpr)>();
        while (_current.Kind != RightBrace)
        {
            string key;
            if (_current.Kind is JsTokenKind.String or Number) key = _current.Kind == Number ? JsNumberText.Format(_current.Number) : _current.Text;
            else if (_current.Kind == Identifier || IsKeywordName(_current.Kind)) key = _current.Text;
            else throw Error("Expected a property name");
            if (key == "__proto__") throw Refuse("__proto__");
            Advance();
            Expect(Colon);
            props.Add((key, ParseAssignment()));
            if (_current.Kind == Comma) Advance();
            else break;
        }
        Expect(RightBrace);
        return new JsObject(props);
    }

    private JsExpr ParseBinary(Func<JsExpr> next, JsTokenKind kind, string op, bool logical = false)
    {
        var left = next();
        while (_current.Kind == kind)
        {
            Advance();
            var right = next();
            left = logical ? new JsLogical(op, left, right) : new JsBinary(op, left, right);
        }
        return left;
    }

    private JsExpr RequireTarget(JsExpr expr) =>
        expr is JsName or JsMember or JsIndex ? expr : throw Error("Invalid assignment target");

    private void EndStatement()
    {
        if (_current.Kind == Semicolon) { Advance(); return; }
        if (_current.Kind is Eof or RightBrace || _current.NewlineBefore) return;
        throw Error($"Unexpected '{TokenText()}'");
    }

    private void Expect(JsTokenKind kind)
    {
        if (_current.Kind != kind) throw Error($"Expected '{kind}'");
        Advance();
    }

    private void Advance() => _current = _lexer.Next();

    private void Enter()
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        if (++_depth > _limits.MaxDepth)
            throw Refuse($"nesting over {_limits.MaxDepth}");
    }

    private static void RefuseName(string name)
    {
        if (name is "Date") throw Refuse("date");
        if (name is "RegExp") throw Refuse("pattern");
        if (name is "eval" or "Function") throw Refuse("function");
    }

    private static bool IsKeywordName(JsTokenKind kind) => kind is
        True or False or Null or Undefined or Var or Let or Const or If or Else
        or Switch or Case or Default or Try or Catch or Finally or Throw or Break
        or New or Typeof or Instanceof or In or This or For or While or Do
        or Function or Return or Continue or Class or With or Debugger
        or JsTokenKind.Void or Delete or Reserved;

    private JsSyntaxException Error(string message) => new($"{message} (at {_current.Position})", _current.Position);

    private static JsRefuseException Refuse(string construct) => new(construct);

    private string TokenText() => _current.Kind == Eof ? "end of script" : _current.Text;
}
