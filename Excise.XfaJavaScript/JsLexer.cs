using System.Globalization;
using System.Text;

namespace Excise.XfaJavaScript;

internal enum JsTokenKind
{
    Eof, Number, String, Identifier,
    True, False, Null, Undefined,
    Var, Let, Const, If, Else, Switch, Case, Default,
    Try, Catch, Finally, Throw, Break,
    New, Typeof, Instanceof, In, This, Void, Delete,
    For, While, Do, Function, Return, Continue,
    Class, With, Debugger, Reserved,
    Plus, Minus, Star, Slash, Percent,
    PlusPlus, MinusMinus,
    Assign, OperatorAssign,
    Eq, Ne, EqEq, NeEq, Lt, Le, Gt, Ge,
    AndAnd, OrOr, Bang, Amp, Pipe, Caret, Tilde,
    Shl, Shr, UShr,
    Question, Colon, Dot, Comma, Semicolon,
    LeftParen, RightParen, LeftBracket, RightBracket, LeftBrace, RightBrace,
}

internal readonly record struct JsToken(JsTokenKind Kind, string Text, double Number, int Position, bool NewlineBefore);

internal sealed class JsSyntaxException : Exception
{
    public JsSyntaxException(string message, int position) : base(message) => Position = position;
    public int Position { get; }
}

internal sealed class JsRefuseException : Exception
{
    public JsRefuseException(string construct, JsLimit limit = JsLimit.None) : base(construct) => (Construct, Limit) = (construct, limit);
    public string Construct { get; }
    public JsLimit Limit { get; }
}

/// <summary>
/// Tokenizer. A slash is always division here. Only the parser knows where a
/// value has to start, and there it has the slash read as a pattern.
/// </summary>
internal sealed class JsLexer
{
    private static readonly Dictionary<string, JsTokenKind> Keywords = new(StringComparer.Ordinal)
    {
        ["true"] = JsTokenKind.True,
        ["false"] = JsTokenKind.False,
        ["null"] = JsTokenKind.Null,
        ["undefined"] = JsTokenKind.Undefined,
        ["var"] = JsTokenKind.Var,
        ["let"] = JsTokenKind.Let,
        ["const"] = JsTokenKind.Const,
        ["if"] = JsTokenKind.If,
        ["else"] = JsTokenKind.Else,
        ["switch"] = JsTokenKind.Switch,
        ["case"] = JsTokenKind.Case,
        ["default"] = JsTokenKind.Default,
        ["try"] = JsTokenKind.Try,
        ["catch"] = JsTokenKind.Catch,
        ["finally"] = JsTokenKind.Finally,
        ["throw"] = JsTokenKind.Throw,
        ["break"] = JsTokenKind.Break,
        ["new"] = JsTokenKind.New,
        ["typeof"] = JsTokenKind.Typeof,
        ["instanceof"] = JsTokenKind.Instanceof,
        ["in"] = JsTokenKind.In,
        ["this"] = JsTokenKind.This,
        ["for"] = JsTokenKind.For,
        ["while"] = JsTokenKind.While,
        ["do"] = JsTokenKind.Do,
        ["function"] = JsTokenKind.Function,
        ["return"] = JsTokenKind.Return,
        ["continue"] = JsTokenKind.Continue,
        ["class"] = JsTokenKind.Class,
        ["with"] = JsTokenKind.With,
        ["debugger"] = JsTokenKind.Debugger,
        ["void"] = JsTokenKind.Void,
        ["delete"] = JsTokenKind.Delete,
        ["enum"] = JsTokenKind.Reserved,
        ["export"] = JsTokenKind.Reserved,
        ["extends"] = JsTokenKind.Reserved,
        ["import"] = JsTokenKind.Reserved,
        ["super"] = JsTokenKind.Reserved,
    };

    /// <summary>Longest first, so that &gt;&gt;&gt;= is not read as &gt;&gt; and more.</summary>
    private static readonly (string Text, JsTokenKind Kind)[] Punctuators =
    [
        (">>>=", JsTokenKind.OperatorAssign),
        ("===", JsTokenKind.EqEq), ("!==", JsTokenKind.NeEq), (">>>", JsTokenKind.UShr),
        ("<<=", JsTokenKind.OperatorAssign), (">>=", JsTokenKind.OperatorAssign),
        ("=>", JsTokenKind.Reserved),
        ("==", JsTokenKind.Eq), ("!=", JsTokenKind.Ne), ("<=", JsTokenKind.Le), (">=", JsTokenKind.Ge),
        ("&&", JsTokenKind.AndAnd), ("||", JsTokenKind.OrOr),
        ("++", JsTokenKind.PlusPlus), ("--", JsTokenKind.MinusMinus),
        ("<<", JsTokenKind.Shl), (">>", JsTokenKind.Shr),
        ("+=", JsTokenKind.OperatorAssign), ("-=", JsTokenKind.OperatorAssign), ("*=", JsTokenKind.OperatorAssign),
        ("/=", JsTokenKind.OperatorAssign), ("%=", JsTokenKind.OperatorAssign), ("&=", JsTokenKind.OperatorAssign),
        ("|=", JsTokenKind.OperatorAssign), ("^=", JsTokenKind.OperatorAssign),
        ("+", JsTokenKind.Plus), ("-", JsTokenKind.Minus), ("*", JsTokenKind.Star), ("/", JsTokenKind.Slash),
        ("%", JsTokenKind.Percent), ("=", JsTokenKind.Assign), ("!", JsTokenKind.Bang),
        ("<", JsTokenKind.Lt), (">", JsTokenKind.Gt),
        ("&", JsTokenKind.Amp), ("|", JsTokenKind.Pipe), ("^", JsTokenKind.Caret), ("~", JsTokenKind.Tilde),
        ("?", JsTokenKind.Question), (":", JsTokenKind.Colon), (".", JsTokenKind.Dot), (",", JsTokenKind.Comma),
        (";", JsTokenKind.Semicolon),
        ("(", JsTokenKind.LeftParen), (")", JsTokenKind.RightParen),
        ("[", JsTokenKind.LeftBracket), ("]", JsTokenKind.RightBracket),
        ("{", JsTokenKind.LeftBrace), ("}", JsTokenKind.RightBrace),
    ];

    private readonly string _text;
    private readonly JsLimits _limits;
    private int _pos;
    private int _tokens;

    public JsLexer(string text, JsLimits limits)
    {
        if (text.Length > limits.MaxScriptLength)
            throw new JsRefuseException($"script length over {limits.MaxScriptLength} characters");
        _text = text;
        _limits = limits;
    }

    /// <summary>The line a position is on, from 1.</summary>
    public int LineOf(int position) => _text.AsSpan(0, position).Count('\n') + 1;

    /// <summary>Read the pattern that starts with the slash at <paramref name="start"/>, flags included.</summary>
    public JsPattern ReadPattern(int start)
    {
        var inClass = false;
        for (_pos = start + 1; _pos < _text.Length && !IsLineEnd(_text[_pos]); _pos++)
        {
            var c = _text[_pos];
            if (c == '\\') _pos++;
            else if (c == '[') inClass = true;
            else if (c == ']') inClass = false;
            else if (c == '/' && !inClass)
            {
                var end = _pos++;
                while (_pos < _text.Length && (char.IsAsciiLetterOrDigit(_text[_pos]) || _text[_pos] == '_')) _pos++;
                return JsPattern.Read(_text[(start + 1)..end], _text[(end + 1).._pos]);
            }
        }
        throw new JsSyntaxException($"A pattern without an end (at {start})", start);
    }

    /// <summary>Whether the <c>&lt;</c> there starts an element's name.</summary>
    public bool IsXml(int position) => position + 1 < _text.Length && char.IsLetter(_text[position + 1]);

    /// <summary>
    /// Go past the XML element that starts at <paramref name="start"/>. Acrobat's JavaScript takes one as a value (E4X);
    /// real forms have it in functions for sending data.
    /// </summary>
    public void SkipXml(int start)
    {
        var depth = 0;
        _pos = start;
        do
        {
            var open = _text.IndexOf('<', _pos);
            var close = open < 0 ? -1 : _text.IndexOf('>', open);
            if (close < 0 || _text.AsSpan(_pos, close - _pos).Contains('{'))
                throw new JsSyntaxException($"XML that excise can't read (at {start})", start);
            _pos = close + 1;
            if (_text[open + 1] == '/') depth--;
            else if (_text[close - 1] != '/') depth++;
        }
        while (depth > 0);
    }

    public JsToken Next()
    {
        var newline = _pos == 0;
        while (_pos < _text.Length)
        {
            var c = _text[_pos];
            if (IsLineEnd(c)) { newline = true; _pos++; continue; }
            if (JsNumberText.IsSpace(c)) { _pos++; continue; }
            if ((c == '/' && Peek(1) == '/') || StartsHtmlComment(newline))
            {
                _pos += 2;
                while (_pos < _text.Length && !IsLineEnd(_text[_pos])) _pos++;
                continue;
            }
            if (c == '/' && Peek(1) == '*')
            {
                _pos += 2;
                var closed = false;
                while (_pos + 1 < _text.Length)
                {
                    if (IsLineEnd(_text[_pos])) newline = true;
                    if (_text[_pos] == '*' && _text[_pos + 1] == '/') { _pos += 2; closed = true; break; }
                    _pos++;
                }
                if (!closed) throw new JsSyntaxException("Unclosed comment", _pos);
                continue;
            }
            break;
        }

        if (++_tokens > _limits.MaxTokens)
            throw new JsRefuseException($"token count over {_limits.MaxTokens}");

        if (_pos >= _text.Length)
            return new JsToken(JsTokenKind.Eof, "", 0, _text.Length, newline);

        var start = _pos;
        var ch = _text[_pos++];

        if (char.IsAsciiDigit(ch) || (ch == '.' && char.IsAsciiDigit(Peek())))
        {
            _pos = start;
            return ReadNumber(start, newline);
        }
        if (IsIdentStart(ch))
        {
            _pos = start;
            return ReadIdentifier(start, newline);
        }
        if (ch is '"' or '\'') return ReadString(ch, start, newline);
        if (ch == '`') throw new JsRefuseException("template literal");

        foreach (var (text, kind) in Punctuators)
        {
            if (string.CompareOrdinal(_text, start, text, 0, text.Length) != 0) continue;
            if (text == "=>") throw new JsRefuseException("function");
            _pos = start + text.Length;
            return new JsToken(kind, text, 0, start, newline);
        }
        throw new JsSyntaxException($"Unexpected character '{ch}'", start);
    }

    private JsToken ReadNumber(int start, bool newline)
    {
        double value;
        if (_text[_pos] == '0' && Peek(1) is 'x' or 'X')
        {
            _pos += 2;
            var digits = Digits(char.IsAsciiHexDigit);
            if (digits.IsEmpty) throw new JsSyntaxException("Bad hex number", start);
            value = JsNumberText.ParseDigits(digits, 16);
        }
        else if (_text[_pos] == '0' && char.IsAsciiDigit(Peek(1)))
        {
            // 010 is 8, but 08 and 09 are 8 and 9. In forms such a number is a mistake either way.
            throw new JsRefuseException("number with a leading zero");
        }
        else
        {
            Digits(char.IsAsciiDigit);
            if (Peek() == '.')
            {
                _pos++;
                Digits(char.IsAsciiDigit);
            }
            if (Peek() is 'e' or 'E')
            {
                _pos++;
                if (Peek() is '+' or '-') _pos++;
                if (Digits(char.IsAsciiDigit).IsEmpty) throw new JsSyntaxException("Bad exponent", start);
            }
            value = double.Parse(_text.AsSpan(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        if (IsIdentPart(Peek())) throw new JsSyntaxException("A name directly after a number", start);
        return new JsToken(JsTokenKind.Number, _text[start.._pos], value, start, newline);
    }

    private ReadOnlySpan<char> Digits(Func<char, bool> isDigit)
    {
        var from = _pos;
        while (_pos < _text.Length && isDigit(_text[_pos])) _pos++;
        return _text.AsSpan(from, _pos - from);
    }

    private JsToken ReadIdentifier(int start, bool newline)
    {
        _pos++;
        while (_pos < _text.Length && IsIdentPart(_text[_pos])) _pos++;
        var text = _text[start.._pos];
        var kind = Keywords.GetValueOrDefault(text, JsTokenKind.Identifier);
        return new JsToken(kind, text, 0, start, newline);
    }

    private JsToken ReadString(char quote, int start, bool newline)
    {
        var sb = new StringBuilder();
        while (_pos < _text.Length)
        {
            var c = _text[_pos++];
            if (c == quote) return new JsToken(JsTokenKind.String, sb.ToString(), 0, start, newline);
            if (c is '\n' or '\r') throw new JsSyntaxException("Unclosed string", start);
            if (c != '\\') { sb.Append(c); continue; }
            if (_pos >= _text.Length) throw new JsSyntaxException("Unclosed string", start);
            var e = _text[_pos++];
            if (IsLineEnd(e))
            {
                // A backslash at the end of a line continues the string without the line end.
                if (e == '\r' && Peek() == '\n') _pos++;
                continue;
            }
            if (char.IsAsciiDigit(e) && (e != '0' || char.IsAsciiDigit(Peek())))
                throw new JsRefuseException("octal escape");
            sb.Append(e switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                'b' => '\b',
                'f' => '\f',
                'v' => '\v',
                '0' => '\0',
                'x' => ReadHex(2, start),
                'u' => ReadHex(4, start),
                _ => e,
            });
        }
        throw new JsSyntaxException("Unclosed string", start);
    }

    private char ReadHex(int digits, int start)
    {
        if (_pos + digits > _text.Length) throw new JsSyntaxException("Bad escape", start);
        var slice = _text.Substring(_pos, digits);
        _pos += digits;
        if (!ushort.TryParse(slice, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            throw new JsSyntaxException("Bad escape", start);
        return (char)value;
    }

    private char Peek(int ahead = 0) => _pos + ahead < _text.Length ? _text[_pos + ahead] : '\0';

    internal static bool IsLineEnd(char c) => c is '\n' or '\r' or '\u2028' or '\u2029';

    /// <summary>
    /// <c>&lt;!--</c> anywhere, and <c>--&gt;</c> at the start of a line, begin a comment. Scripts were once
    /// written this way to hide them from old web browsers.
    /// </summary>
    private bool StartsHtmlComment(bool lineStart) =>
        string.CompareOrdinal(_text, _pos, "<!--", 0, 4) == 0
        || (lineStart && string.CompareOrdinal(_text, _pos, "-->", 0, 3) == 0);

    private static bool IsIdentStart(char c) => char.IsAsciiLetter(c) || c is '_' or '$' || (c > 127 && char.IsLetter(c));

    private static bool IsIdentPart(char c) => IsIdentStart(c) || char.IsAsciiDigit(c)
        || (c > 127 && char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation);
}
