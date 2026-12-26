using System.Globalization;
using System.Text;

namespace Excise.XfaJavaScript;

internal enum JsTokenKind
{
    Eof, Number, String, Identifier,
    True, False, Null, Undefined,
    Var, Let, Const, If, Else, Switch, Case, Default,
    Try, Catch, Finally, Throw, Break,
    New, Typeof, Instanceof, In, This,
    For, While, Do, Function, Return, Continue,
    Class, With, Debugger,
    Plus, Minus, Star, Slash, Percent,
    PlusPlus, MinusMinus,
    Assign, PlusAssign, MinusAssign, StarAssign, SlashAssign, PercentAssign,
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
    public JsRefuseException(string construct) : base(construct) => Construct = construct;
    public string Construct { get; }
}

/// <summary>
/// Tokenizer for the stage 1 subset. A regular-expression literal is recognised
/// so it can be refused by name rather than misread as division.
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
    };

    private readonly string _text;
    private readonly JsLimits _limits;
    private int _pos;
    private int _tokens;
    private JsTokenKind _previous = JsTokenKind.Semicolon;

    public JsLexer(string text, JsLimits limits)
    {
        if (text.Length > limits.MaxScriptLength)
            throw new JsRefuseException($"script length over {limits.MaxScriptLength} characters");
        _text = text;
        _limits = limits;
    }

    public JsToken Next()
    {
        var newline = false;
        while (_pos < _text.Length)
        {
            var c = _text[_pos];
            if (c is ' ' or '\t' or '\v' or '\f') { _pos++; continue; }
            if (c is '\n' or '\r')
            {
                newline = true;
                _pos++;
                if (c == '\r' && _pos < _text.Length && _text[_pos] == '\n') _pos++;
                continue;
            }
            if (c == '/' && Peek(1) == '/')
            {
                _pos += 2;
                while (_pos < _text.Length && _text[_pos] is not ('\n' or '\r')) _pos++;
                continue;
            }
            if (c == '/' && Peek(1) == '*')
            {
                _pos += 2;
                var closed = false;
                while (_pos + 1 < _text.Length)
                {
                    if (_text[_pos] is '\n' or '\r') newline = true;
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
            return Remember(new JsToken(JsTokenKind.Eof, "", 0, _text.Length, newline));

        var start = _pos;
        var ch = _text[_pos++];

        if (char.IsAsciiDigit(ch) || (ch == '.' && char.IsAsciiDigit(Peek())))
        {
            _pos = start;
            return Remember(ReadNumber(start, newline));
        }
        if (IsIdentStart(ch))
        {
            _pos = start;
            return Remember(ReadIdentifier(start, newline));
        }
        if (ch is '"' or '\'') return Remember(ReadString(ch, start, newline));
        if (ch == '`') throw new JsRefuseException("template literal");
        if (ch == '/' && CanStartRegex()) return Remember(ReadRegex(start, newline));

        return Remember(ch switch
        {
            '+' when Peek() == '+' => Take(JsTokenKind.PlusPlus, "++", start, newline),
            '+' when Peek() == '=' => Take(JsTokenKind.PlusAssign, "+=", start, newline),
            '+' => new JsToken(JsTokenKind.Plus, "+", 0, start, newline),
            '-' when Peek() == '-' => Take(JsTokenKind.MinusMinus, "--", start, newline),
            '-' when Peek() == '=' => Take(JsTokenKind.MinusAssign, "-=", start, newline),
            '-' => new JsToken(JsTokenKind.Minus, "-", 0, start, newline),
            '*' when Peek() == '=' => Take(JsTokenKind.StarAssign, "*=", start, newline),
            '*' => new JsToken(JsTokenKind.Star, "*", 0, start, newline),
            '/' when Peek() == '=' => Take(JsTokenKind.SlashAssign, "/=", start, newline),
            '/' => new JsToken(JsTokenKind.Slash, "/", 0, start, newline),
            '%' when Peek() == '=' => Take(JsTokenKind.PercentAssign, "%=", start, newline),
            '%' => new JsToken(JsTokenKind.Percent, "%", 0, start, newline),
            '=' when Peek() == '=' && Peek(1) == '=' => Take2(JsTokenKind.EqEq, "===", start, newline),
            '=' when Peek() == '=' => Take(JsTokenKind.Eq, "==", start, newline),
            '=' when Peek() == '>' => throw new JsRefuseException("function"),
            '=' => new JsToken(JsTokenKind.Assign, "=", 0, start, newline),
            '!' when Peek() == '=' && Peek(1) == '=' => Take2(JsTokenKind.NeEq, "!==", start, newline),
            '!' when Peek() == '=' => Take(JsTokenKind.Ne, "!=", start, newline),
            '!' => new JsToken(JsTokenKind.Bang, "!", 0, start, newline),
            '<' when Peek() == '<' => Take(JsTokenKind.Shl, "<<", start, newline),
            '<' when Peek() == '=' => Take(JsTokenKind.Le, "<=", start, newline),
            '<' => new JsToken(JsTokenKind.Lt, "<", 0, start, newline),
            '>' when Peek() == '>' && Peek(1) == '>' => Take2(JsTokenKind.UShr, ">>>", start, newline),
            '>' when Peek() == '>' => Take(JsTokenKind.Shr, ">>", start, newline),
            '>' when Peek() == '=' => Take(JsTokenKind.Ge, ">=", start, newline),
            '>' => new JsToken(JsTokenKind.Gt, ">", 0, start, newline),
            '&' when Peek() == '&' => Take(JsTokenKind.AndAnd, "&&", start, newline),
            '&' => new JsToken(JsTokenKind.Amp, "&", 0, start, newline),
            '|' when Peek() == '|' => Take(JsTokenKind.OrOr, "||", start, newline),
            '|' => new JsToken(JsTokenKind.Pipe, "|", 0, start, newline),
            '^' => new JsToken(JsTokenKind.Caret, "^", 0, start, newline),
            '~' => new JsToken(JsTokenKind.Tilde, "~", 0, start, newline),
            '?' => new JsToken(JsTokenKind.Question, "?", 0, start, newline),
            ':' => new JsToken(JsTokenKind.Colon, ":", 0, start, newline),
            '.' => new JsToken(JsTokenKind.Dot, ".", 0, start, newline),
            ',' => new JsToken(JsTokenKind.Comma, ",", 0, start, newline),
            ';' => new JsToken(JsTokenKind.Semicolon, ";", 0, start, newline),
            '(' => new JsToken(JsTokenKind.LeftParen, "(", 0, start, newline),
            ')' => new JsToken(JsTokenKind.RightParen, ")", 0, start, newline),
            '[' => new JsToken(JsTokenKind.LeftBracket, "[", 0, start, newline),
            ']' => new JsToken(JsTokenKind.RightBracket, "]", 0, start, newline),
            '{' => new JsToken(JsTokenKind.LeftBrace, "{", 0, start, newline),
            '}' => new JsToken(JsTokenKind.RightBrace, "}", 0, start, newline),
            _ => throw new JsSyntaxException($"Unexpected character '{ch}'", start),
        });
    }

    private JsToken Remember(JsToken token)
    {
        _previous = token.Kind;
        return token;
    }

    private JsToken Take(JsTokenKind kind, string text, int start, bool newline)
    {
        _pos++;
        return new JsToken(kind, text, 0, start, newline);
    }

    private JsToken Take2(JsTokenKind kind, string text, int start, bool newline)
    {
        _pos += 2;
        return new JsToken(kind, text, 0, start, newline);
    }

    private bool CanStartRegex() => _previous is
        JsTokenKind.Eof or JsTokenKind.Semicolon or JsTokenKind.Comma or JsTokenKind.LeftParen
        or JsTokenKind.LeftBracket or JsTokenKind.LeftBrace or JsTokenKind.RightBrace
        or JsTokenKind.Colon or JsTokenKind.Question or JsTokenKind.Assign
        or JsTokenKind.PlusAssign or JsTokenKind.MinusAssign or JsTokenKind.StarAssign
        or JsTokenKind.SlashAssign or JsTokenKind.PercentAssign
        or JsTokenKind.Eq or JsTokenKind.Ne or JsTokenKind.EqEq or JsTokenKind.NeEq
        or JsTokenKind.Lt or JsTokenKind.Le or JsTokenKind.Gt or JsTokenKind.Ge
        or JsTokenKind.AndAnd or JsTokenKind.OrOr or JsTokenKind.Bang
        or JsTokenKind.Amp or JsTokenKind.Pipe or JsTokenKind.Caret or JsTokenKind.Tilde
        or JsTokenKind.Shl or JsTokenKind.Shr or JsTokenKind.UShr
        or JsTokenKind.Plus or JsTokenKind.Minus or JsTokenKind.Star or JsTokenKind.Slash
        or JsTokenKind.Percent or JsTokenKind.PlusPlus or JsTokenKind.MinusMinus
        or JsTokenKind.Return or JsTokenKind.Throw or JsTokenKind.Case or JsTokenKind.New
        or JsTokenKind.Typeof or JsTokenKind.Instanceof or JsTokenKind.In
        or JsTokenKind.Else or JsTokenKind.Do;

    private JsToken ReadRegex(int start, bool newline)
    {
        // The leading slash is already... wait, Next() consumed '/'. _pos is after '/'.
        var inClass = false;
        while (_pos < _text.Length)
        {
            var c = _text[_pos++];
            if (c is '\n' or '\r') throw new JsSyntaxException("Unclosed pattern", start);
            if (c == '\\') { if (_pos < _text.Length) _pos++; continue; }
            if (c == '[') inClass = true;
            else if (c == ']') inClass = false;
            else if (c == '/' && !inClass)
            {
                while (_pos < _text.Length && char.IsAsciiLetter(_text[_pos])) _pos++;
                throw new JsRefuseException("pattern");
            }
        }
        throw new JsSyntaxException("Unclosed pattern", start);
    }

    private JsToken ReadNumber(int start, bool newline)
    {
        if (_text[_pos] == '0' && _pos + 1 < _text.Length && _text[_pos + 1] is 'x' or 'X')
        {
            _pos += 2;
            var hexStart = _pos;
            while (_pos < _text.Length && char.IsAsciiHexDigit(_text[_pos])) _pos++;
            if (_pos == hexStart) throw new JsSyntaxException("Bad hex number", start);
            var hex = _text[hexStart.._pos];
            if (!ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
                throw new JsSyntaxException("Bad hex number", start);
            return new JsToken(JsTokenKind.Number, _text[start.._pos], value, start, newline);
        }

        while (_pos < _text.Length && char.IsAsciiDigit(_text[_pos])) _pos++;
        if (_pos < _text.Length && _text[_pos] == '.')
        {
            _pos++;
            while (_pos < _text.Length && char.IsAsciiDigit(_text[_pos])) _pos++;
        }
        if (_pos < _text.Length && _text[_pos] is 'e' or 'E')
        {
            _pos++;
            if (_pos < _text.Length && _text[_pos] is '+' or '-') _pos++;
            var expStart = _pos;
            while (_pos < _text.Length && char.IsAsciiDigit(_text[_pos])) _pos++;
            if (_pos == expStart) throw new JsSyntaxException("Bad exponent", start);
        }
        var text = _text[start.._pos];
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            throw new JsSyntaxException("Bad number", start);
        return new JsToken(JsTokenKind.Number, text, number, start, newline);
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
            sb.Append(e switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                'b' => '\b',
                'f' => '\f',
                'v' => '\v',
                '0' => '\0',
                '\\' => '\\',
                '\'' => '\'',
                '"' => '"',
                'x' => ReadHex(2, start),
                'u' => ReadHex(4, start),
                '\n' => '\0',
                _ => e,
            });
            if (e == '\n') sb.Length--;
            if (e == '\r')
            {
                if (_pos < _text.Length && _text[_pos] == '\n') _pos++;
            }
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

    private static bool IsIdentStart(char c) => char.IsAsciiLetter(c) || c is '_' or '$';
    private static bool IsIdentPart(char c) => IsIdentStart(c) || char.IsAsciiDigit(c);
}
