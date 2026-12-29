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
    private int _loopDepth;
    /// <summary>In the first part of a <c>for</c>, where <c>in</c> is not an operator.</summary>
    private bool _noIn;
    private int _blockDepth;
    private Declared _declared = new();
    private readonly HashSet<string> _leftOut = new(StringComparer.Ordinal);
    private readonly string? _library;

    /// <summary>What the script or function being read declares.</summary>
    private sealed class Declared
    {
        public HashSet<string> Variables { get; } = new(StringComparer.Ordinal);
        public List<JsFunctionCode> Functions { get; } = [];
        public bool InFunction { get; init; }
    }

    private JsParser(string text, JsLimits limits, string? library)
    {
        _limits = limits;
        _library = library;
        _lexer = new JsLexer(text, limits);
        _current = _lexer.Next();
    }

    /// <param name="library">The name of the script when it is one others call, for messages.</param>
    public static JsScript Parse(string text, JsLimits limits, string? library = null) => new JsParser(text, limits, library).ParseScript();

    private JsScript ParseScript()
    {
        var body = ParseStatementList(RightBrace, Eof);
        if (_current.Kind != Eof) throw Error($"Unexpected '{TokenText()}'");
        // A script may have a variable of its own by one of these names, declared further down.
        if (_leftOut.FirstOrDefault(n => !_declared.Variables.Contains(n) && !_declared.Functions.Exists(f => f.Name == n)) is { } leftOut) throw Refuse(leftOut);
        return new JsScript(_declared.Variables, _declared.Functions, body);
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
                    return ParseFor();
                case While:
                    return ParseWhile();
                case Do:
                    return ParseDo();
                case Function:
                    return ParseFunctionDeclaration();
                case Class:
                    throw Refuse("class");
                case With:
                    throw Refuse("with");
                case Return:
                    return ParseReturn();
                case Continue:
                    Advance();
                    if (_current.Kind == Identifier && !_current.NewlineBefore) throw Refuse("label");
                    if (_loopDepth == 0) throw Error("continue outside a loop");
                    EndStatement();
                    return new JsContinue();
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
        _blockDepth++;
        var body = ParseStatementList(RightBrace);
        _blockDepth--;
        Expect(RightBrace);
        return new JsBlock(body);
    }

    private string Place(int position) =>
        $"line {_lexer.LineOf(position)}{(_library == null ? "" : $" of '{_library}'")}";

    private JsStmt ParseLoopBody()
    {
        _loopDepth++;
        try { return ParseStatement(); }
        finally { _loopDepth--; }
    }

    private JsStmt ParseWhile()
    {
        var place = Place(_current.Position);
        Advance();
        Expect(LeftParen);
        var test = ParseExpression();
        Expect(RightParen);
        return new JsLoop(place, null, test, null, ParseLoopBody(), TestFirst: true);
    }

    private JsStmt ParseDo()
    {
        var place = Place(_current.Position);
        Advance();
        var body = ParseLoopBody();
        Expect(While);
        Expect(LeftParen);
        var test = ParseExpression();
        Expect(RightParen);
        if (_current.Kind == Semicolon) Advance();
        return new JsLoop(place, null, test, null, body, TestFirst: false);
    }

    private JsStmt ParseFor()
    {
        var place = Place(_current.Position);
        Advance();
        Expect(LeftParen);
        JsStmt? init = null;
        JsExpr? target = null;
        _noIn = true;
        try
        {
            if (_current.Kind is Let or Const) throw Refuse(_current.Text);
            if (_current.Kind == Var)
            {
                var declare = ParseBindings();
                init = declare;
                if (declare.Bindings is [var (name, _)]) target = new JsName(name);
            }
            else if (_current.Kind != Semicolon)
            {
                target = ParseExpression();
                init = new JsExprStmt(target);
            }
        }
        finally { _noIn = false; }

        if (_current.Kind == In && target != null)
        {
            RequireTarget(target);
            Advance();
            var over = ParseExpression();
            Expect(RightParen);
            return new JsForIn(place, init as JsVar, target, over, ParseLoopBody());
        }
        if (_current is { Kind: Identifier, Text: "of" }) throw Refuse("for of");

        Expect(Semicolon);
        var test = _current.Kind == Semicolon ? null : ParseExpression();
        Expect(Semicolon);
        var step = _current.Kind == RightParen ? null : ParseExpression();
        Expect(RightParen);
        return new JsLoop(place, init, test, step, ParseLoopBody(), TestFirst: true);
    }

    private JsStmt ParseReturn()
    {
        if (!_declared.InFunction) throw Error("return outside a function");
        Advance();
        var value = _current.NewlineBefore || _current.Kind is Semicolon or RightBrace or Eof ? null : ParseExpression();
        EndStatement();
        return new JsReturn(value);
    }

    private JsStmt ParseFunctionDeclaration()
    {
        // Browsers and Acrobat disagree on when such a function exists.
        if (_blockDepth + _loopDepth + _switchDepth > 0) throw Refuse("function inside a block");
        var code = ParseFunction(expression: false);
        _declared.Functions.Add(code);
        return new JsEmpty();
    }

    private JsFunctionCode ParseFunction(bool expression)
    {
        var place = Place(_current.Position);
        Advance();
        var name = "";
        if (_current.Kind == Identifier)
        {
            name = _current.Text;
            RefuseName(name);
            Advance();
        }
        else if (!expression) throw Error("Expected a name");

        Expect(LeftParen);
        var parameters = new List<string>();
        while (_current.Kind != RightParen)
        {
            if (_current.Kind != Identifier) throw Error("Expected a parameter name");
            RefuseName(_current.Text);
            parameters.Add(_current.Text);
            Advance();
            if (_current.Kind != Comma) break;
            Advance();
        }
        Expect(RightParen);

        var (outer, switches, loops, blocks, noIn) = (_declared, _switchDepth, _loopDepth, _blockDepth, _noIn);
        _declared = new Declared { InFunction = true };
        (_switchDepth, _loopDepth, _blockDepth, _noIn) = (0, 0, 0, false);
        Expect(LeftBrace);
        var body = ParseStatementList(RightBrace);
        var script = new JsScript(_declared.Variables, _declared.Functions, body);
        (_declared, _switchDepth, _loopDepth, _blockDepth, _noIn) = (outer, switches, loops, blocks, noIn);
        Expect(RightBrace);
        return new JsFunctionCode(name, place, parameters, script) { IsExpression = expression };
    }

    /// <summary>Refuse the script, or inside a function only the moment that gets there: most forms never call half of theirs.</summary>
    private JsLeftOut LeftOut(string construct) => _declared.InFunction ? new JsLeftOut(construct) : throw Refuse(construct);

    private JsStmt ParseVar()
    {
        var declare = ParseBindings();
        EndStatement();
        return declare;
    }

    private JsVar ParseBindings()
    {
        Advance();
        var bindings = new List<(string, JsExpr?)>();
        while (true)
        {
            if (_current.Kind != Identifier) throw Error("Expected a name");
            var name = _current.Text;
            RefuseName(name);
            _declared.Variables.Add(name);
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
        if (_switchDepth == 0 && _loopDepth == 0) throw Error("break outside a loop or switch");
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
        while (_current.Kind is Lt or Le or Gt or Ge or Instanceof || (_current.Kind == In && !_noIn))
        {
            if (_current.Kind == Instanceof)
            {
                left = LeftOut("instanceof");
                Advance();
                ParseShift();
                continue;
            }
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
                case Delete:
                    var delete = LeftOut("delete");
                    Advance();
                    ParseUnary();
                    return delete;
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
                var pattern = expr is JsMember { Name: "match" or "search" } ? LeftOut("pattern") : null;
                var arguments = ParseArguments();
                expr = pattern ?? (JsExpr)new JsCall(expr, arguments);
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
                    var construct = LeftOutName(name);
                    var refused = construct == null ? null : LeftOut(construct);
                    // In a function, reading the name says so.
                    if (!_declared.InFunction && JsGlobals.IsLeftOut(name)) _leftOut.Add(name);
                    Advance();
                    return refused ?? (JsExpr)new JsName(name);
                }
            case LeftParen:
                Advance();
                if (_current.Kind == RightParen) throw Refuse("function"); // () => ...
                var noIn = _noIn;
                _noIn = false;
                var inner = ParseExpression();
                _noIn = noIn;
                Expect(RightParen);
                return inner;
            case LeftBracket:
                return ParseArray();
            case LeftBrace:
                return ParseObject();
            case New:
                return ParseNew();
            case Function:
                return new JsFunctionExpr(ParseFunction(expression: true));
            case Slash:
            case OperatorAssign when _current.Text == "/=":
                var pattern = LeftOut("pattern");
                _lexer.SkipPattern(_current.Position);
                Advance();
                return pattern;
            case Lt when _lexer.IsXml(_current.Position):
                var xml = LeftOut("XML in a script");
                _lexer.SkipXml(_current.Position);
                Advance();
                return xml;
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
        if (LeftOutName(name) is { } construct) throw Refuse(construct);
    }

    private static string? LeftOutName(string name) => name switch
    {
        "Date" => "date",
        "RegExp" => "pattern",
        "eval" or "Function" => "function from text",
        "arguments" => "arguments",
        _ => null,
    };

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
