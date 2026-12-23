using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Excise.Core.Xfa;

/// <summary>
/// A canonical number (XFA 3.3 p1045-1046: optional sign, digits, "." as the radix, no grouping) kept as
/// digit strings, so no precision is lost to a binary float.
/// </summary>
internal readonly record struct XfaNumber(bool Negative, string Integer, string Fraction, bool HasRadix)
{
    private static readonly Regex Canonical = new(@"^\s*([+-])?([0-9]*)(?:(\.)([0-9]*))?\s*$", RegexOptions.CultureInvariant);

    /// <summary>True when every digit is zero.</summary>
    public bool IsZero => Integer.Length == 0 && Fraction.All(c => c == '0');

    /// <summary>Reads a canonical number; the integer part has no leading zeros ("" for zero).</summary>
    public static bool TryParseCanonical(string text, out XfaNumber number)
    {
        number = default;
        var m = Canonical.Match(text);
        if (!m.Success || m.Groups[2].Length + m.Groups[4].Length == 0)
            return false;
        number = new XfaNumber(m.Groups[1].Value == "-", m.Groups[2].Value.TrimStart('0'), m.Groups[4].Value, m.Groups[3].Success);
        if (number.IsZero)
            number = number with { Negative = false };
        return true;
    }

    /// <summary>The value times 100 (a percent picture's output, p1180).</summary>
    public XfaNumber TimesHundred()
    {
        var fraction = Fraction.PadRight(2, '0');
        return this with { Integer = (Integer + fraction[..2]).TrimStart('0'), Fraction = fraction[2..] };
    }

    /// <summary>The value divided by 100 (a percent picture's input, p1180).</summary>
    public XfaNumber DividedByHundred()
    {
        var integer = Integer.PadLeft(2, '0');
        return this with { Integer = integer[..^2].TrimStart('0'), Fraction = integer[^2..] + Fraction, HasRadix = true };
    }

    /// <summary>Rounded half away from zero to <paramref name="digits"/> fraction digits.</summary>
    public XfaNumber Round(int digits)
    {
        if (Fraction.Length <= digits)
            return this;
        var kept = (Integer + Fraction[..digits]).ToCharArray();
        if (Fraction[digits] >= '5')
        {
            int i = kept.Length - 1;
            for (; i >= 0; i--)
            {
                if (kept[i] == '9')
                {
                    kept[i] = '0';
                    continue;
                }
                kept[i]++;
                break;
            }
            var all = (i < 0 ? "1" : string.Empty) + new string(kept);
            return this with { Integer = all[..^digits].TrimStart('0'), Fraction = all[^digits..] };
        }
        return this with { Integer = Integer, Fraction = Fraction[..digits] };
    }

    /// <summary>The canonical text: "-" when negative, "0" for an empty integer part, "." only with a fraction.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        if (Negative && !IsZero)
            sb.Append('-');
        sb.Append(Integer.Length == 0 ? "0" : Integer);
        if (Fraction.Length > 0)
            sb.Append('.').Append(Fraction);
        return sb.ToString();
    }
}

/// <summary>Numeric picture clauses (XFA 3.3 p1177-1182), also the bodies of <c>null{}</c> and <c>zero{}</c> (p1184).</summary>
internal static class XfaNumberPicture
{
    internal enum TokenKind
    {
        Literal,
        Digit,      // 9 z Z 8
        Group,      // ,
        Radix,      // . V v
        Sign,       // s S ( ) CR cr DB db
        Currency,   // $ $$
        Percent,    // %
        Global,     // ? * +
    }

    internal readonly record struct Token(TokenKind Kind, string Text);

    /// <summary>Why <paramref name="body"/> cannot be applied; null when it can.</summary>
    public static string? Check(string body)
    {
        if (!TryTokenize(body, out var tokens))
            return $"the numeric picture '{body}' has a symbol excise does not apply (#2019)";
        if (tokens.Count(t => t.Kind == TokenKind.Radix) > 1)
            return $"the numeric picture '{body}' has two radix symbols";
        return null;
    }

    public static bool TryTokenize(string body, out List<Token> tokens)
    {
        tokens = new List<Token>();
        var literal = new StringBuilder();
        void Flush(List<Token> list)
        {
            if (literal.Length > 0)
            {
                list.Add(new Token(TokenKind.Literal, literal.ToString()));
                literal.Clear();
            }
        }
        for (int i = 0; i < body.Length;)
        {
            XfaPicture.Tick();
            char c = body[i];
            string two = i + 1 < body.Length ? body.Substring(i, 2) : string.Empty;
            TokenKind? kind = null;
            string text = c.ToString();
            switch (c)
            {
                case '\'':
                    i = XfaPicture.ReadQuoted(body, i, literal);
                    continue;
                case '9' or 'z' or 'Z' or '8':
                    kind = TokenKind.Digit;
                    break;
                case ',':
                    kind = TokenKind.Group;
                    break;
                case '.' or 'v' or 'V':
                    kind = TokenKind.Radix;
                    break;
                case 's' or 'S' or '(' or ')':
                    kind = TokenKind.Sign;
                    break;
                case '%':
                    kind = TokenKind.Percent;
                    break;
                case '?' or '*' or '+':
                    kind = TokenKind.Global;
                    break;
                case '$':
                    kind = TokenKind.Currency;
                    text = two == "$$" ? "$$" : "$";
                    break;
                default:
                    if (two is "CR" or "cr" or "DB" or "db")
                    {
                        kind = TokenKind.Sign;
                        text = two;
                    }
                    break;
            }
            if (kind == null)
            {
                // The exponent E, full-width symbols and any other letter (reserved, p1153) are not applied.
                if (char.IsLetter(c) || c > '\u007f' && !char.IsWhiteSpace(c))
                    return false;
                literal.Append(c);
                i++;
                continue;
            }
            Flush(tokens);
            tokens.Add(new Token(kind.Value, text));
            i += text.Length;
        }
        Flush(tokens);
        return true;
    }

    /// <summary>Output formatting of <paramref name="value"/>; false when it does not fit the picture.</summary>
    public static bool TryFormat(string body, XfaNumber value, XfaLocale locale, out string text)
    {
        text = string.Empty;
        if (!TryTokenize(body, out var tokens))
            return false;
        int radixAt = tokens.FindIndex(t => t.Kind == TokenKind.Radix);
        var integerDigits = tokens.Take(radixAt < 0 ? tokens.Count : radixAt).Where(t => t.Kind == TokenKind.Digit).ToList();
        var fractionDigits = radixAt < 0 ? new List<Token>() : tokens.Skip(radixAt + 1).Where(t => t.Kind == TokenKind.Digit).ToList();
        bool hasSign = tokens.Any(t => t.Kind == TokenKind.Sign);

        if (tokens.Any(t => t.Kind == TokenKind.Percent))
            value = value.TimesHundred();
        // An '8' at the end of the fraction keeps every digit the value has (p1180); otherwise round.
        bool keepAll = fractionDigits.Count > 0 && fractionDigits[^1].Text == "8";
        if (!keepAll)
            value = value.Round(fractionDigits.Count);
        if (value.Negative && !hasSign)
            return false;
        // A picture with a grouping symbol (every locale pattern, p1156) is open-ended: a longer integer is
        // written whole, grouped as the picture groups. A picture without one has a fixed width.
        int groupSize = GroupSize(tokens, radixAt);
        bool overflow = value.Integer.Length > integerDigits.Count;
        if (overflow && groupSize == 0)
            return false;

        var sb = new StringBuilder();
        int integerIndex = 0, fractionIndex = 0;
        int offset = integerDigits.Count - value.Integer.Length;
        bool started = false;      // a digit has been written to the left
        bool spaces = false;       // leading positions are written as spaces (Z)
        bool radixDone = false;
        for (int t = 0; t < tokens.Count; t++)
        {
            XfaPicture.Tick();
            var token = tokens[t];
            switch (token.Kind)
            {
                case TokenKind.Literal:
                    sb.Append(token.Text);
                    break;
                case TokenKind.Global:
                    sb.Append(' ');
                    break;
                case TokenKind.Currency:
                    sb.Append(token.Text == "$$" ? locale.CurrencyIsoName : locale.CurrencySymbol);
                    break;
                case TokenKind.Percent:
                    sb.Append(locale.Percent);
                    break;
                case TokenKind.Sign:
                    sb.Append(token.Text switch
                    {
                        "s" => value.Negative ? locale.Minus : string.Empty,
                        "S" => value.Negative ? locale.Minus : " ",
                        "(" => value.Negative ? "(" : " ",
                        ")" => value.Negative ? ")" : " ",
                        "CR" => value.Negative ? "CR" : "  ",
                        "cr" => value.Negative ? "CR" : string.Empty,
                        "DB" => value.Negative ? "DB" : "  ",
                        _ => value.Negative ? "DB" : string.Empty,
                    });
                    break;
                case TokenKind.Group when !radixDone && overflow:
                    break;
                case TokenKind.Digit when !radixDone && overflow:
                    if (integerIndex++ == 0)
                    {
                        for (int k = 0; k < value.Integer.Length; k++)
                        {
                            if (k > 0 && (value.Integer.Length - k) % groupSize == 0)
                                sb.Append(locale.Grouping);
                            sb.Append(value.Integer[k]);
                        }
                    }
                    break;
                case TokenKind.Group when !radixDone:
                    if (started)
                        sb.Append(locale.Grouping);
                    else if (spaces)
                        sb.Append(' ');
                    break;
                case TokenKind.Group:
                    break;
                case TokenKind.Radix:
                    {
                        radixDone = true;
                        if (token.Text == "v")
                            break;
                        // '9' and 'Z' always show the radix (p1179); 'z' shows it when the value has one; '8' and
                        // 'z' show it whenever a fraction digit follows.
                        bool forced = token.Text == "V" || fractionDigits.Any(d => d.Text is "9" or "Z");
                        bool written = fractionDigits.Count > 0 && value.Fraction.Length > 0;
                        bool kept = value.HasRadix && fractionDigits.Any(d => d.Text == "z");
                        if (forced || written || kept)
                            sb.Append(locale.Decimal);
                        break;
                    }
                case TokenKind.Digit when !radixDone:
                    {
                        int position = integerIndex++;
                        if (position >= offset)
                        {
                            sb.Append(value.Integer[position - offset]);
                            started = true;
                        }
                        else if (token.Text == "9")
                        {
                            sb.Append('0');
                            started = true;
                        }
                        else if (token.Text == "Z")
                        {
                            sb.Append(' ');
                            spaces = true;
                        }
                        break;
                    }
                case TokenKind.Digit:
                    {
                        int position = fractionIndex++;
                        if (position < value.Fraction.Length)
                            sb.Append(value.Fraction[position]);
                        else if (token.Text == "9")
                            sb.Append('0');
                        if (keepAll && position == fractionDigits.Count - 1 && value.Fraction.Length > fractionDigits.Count)
                            sb.Append(value.Fraction[fractionDigits.Count..]);
                        break;
                    }
            }
        }
        text = sb.ToString();
        return true;
    }

    /// <summary>
    /// The regular expression for input parsing, its groups prefixed with <paramref name="prefix"/>: i
    /// (integer digits), g (grouping), f (fraction digits), neg (a negative mark), r (the radix). A null clause matches
    /// its literals only.
    /// </summary>
    public static string? ParsePattern(string body, XfaLocale locale, string prefix, bool nullClause)
    {
        if (!TryTokenize(body, out var tokens))
            return null;
        int radixAt = tokens.FindIndex(t => t.Kind == TokenKind.Radix);
        var fraction = radixAt < 0 ? new List<Token>() : tokens.Skip(radixAt + 1).Where(t => t.Kind == TokenKind.Digit).ToList();
        string i = $"(?<{prefix}i>[0-9])", f = $"(?<{prefix}f>[0-9])", neg = $"{prefix}neg";
        string group = $"(?<{prefix}g>{Regex.Escape(locale.Grouping)})";
        var sb = new StringBuilder();
        bool radixDone = false, leadDone = false;
        int groupSize = GroupSize(tokens, radixAt);
        int fractionIndex = 0;
        foreach (var token in tokens)
        {
            XfaPicture.Tick();
            if (nullClause && token.Kind is not (TokenKind.Literal or TokenKind.Global))
                continue;
            switch (token.Kind)
            {
                case TokenKind.Literal:
                    sb.Append(Regex.Escape(token.Text));
                    break;
                case TokenKind.Global:
                    sb.Append(XfaPictureToken.GlobalPattern(token.Text[0]));
                    break;
                case TokenKind.Currency:
                    sb.Append(Regex.Escape(token.Text == "$$" ? locale.CurrencyIsoName : locale.CurrencySymbol));
                    break;
                case TokenKind.Percent:
                    sb.Append(CultureInfo.InvariantCulture, $"(?<{prefix}pct>{Regex.Escape(locale.Percent)})");
                    break;
                case TokenKind.Sign:
                    var minus = Regex.Escape(locale.Minus);
                    sb.Append(token.Text switch
                    {
                        "s" => $"(?:(?<{neg}>{minus})|\\+)?",
                        "S" => $"(?:(?<{neg}>{minus})|\\+| )?",
                        "(" => $"(?:(?<{neg}>\\()| )?",
                        ")" => @"(?:\)| )?",
                        "CR" or "cr" => $"(?:(?<{neg}>CR)|  )?",
                        _ => $"(?:(?<{neg}>DB)|  )?",
                    });
                    break;
                case TokenKind.Group when !radixDone:
                    sb.Append(CultureInfo.InvariantCulture, $"(?:{group})?");
                    break;
                case TokenKind.Group:
                    break;
                case TokenKind.Radix:
                    radixDone = true;
                    var radix = $"(?<{prefix}r>{Regex.Escape(locale.Decimal)})";
                    // A '.' before required fraction digits must be there; V and v may be implied (p1178).
                    bool required = token.Text == "." && fraction.Any(d => d.Text == "9");
                    sb.Append(required ? radix : radix + "?");
                    break;
                case TokenKind.Digit when !radixDone:
                    if (!leadDone && groupSize > 0)
                        sb.Append(CultureInfo.InvariantCulture, $"(?:{i}(?:{group})?)*?");
                    leadDone = true;
                    sb.Append(token.Text switch
                    {
                        "9" => i,
                        "Z" => $"(?:{i}| )?",
                        _ => i + "?",
                    });
                    break;
                case TokenKind.Digit:
                    fractionIndex++;
                    sb.Append(token.Text == "9" ? f : f + "?");
                    if (fractionIndex == fraction.Count && token.Text == "8")
                        sb.Append(f + "*");
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Digits between the last grouping symbol and the radix; 0 when the integer part has no grouping.</summary>
    private static int GroupSize(List<Token> tokens, int radixAt)
    {
        var integer = tokens.Take(radixAt < 0 ? tokens.Count : radixAt).ToList();
        int last = integer.FindLastIndex(t => t.Kind == TokenKind.Group);
        return last < 0 ? 0 : integer.Skip(last + 1).Count(t => t.Kind == TokenKind.Digit);
    }

    /// <summary>
    /// #2638: the match has no thousands separators, or has one at each place the picture (or, beyond it, its
    /// group size) puts one and nowhere else.
    /// </summary>
    public static bool GroupsAreWhole(Match match, string prefix, string body)
    {
        var marks = match.Groups[prefix + "g"].Captures.Where(c => c.Length > 0).Select(c => c.Index).ToList();
        if (marks.Count == 0 || !TryTokenize(body, out var tokens))
            return true;
        var digits = match.Groups[prefix + "i"].Captures.Select(c => c.Index).ToList();
        var found = marks.Select(m => digits.Count(d => d > m)).ToHashSet();
        if (found.Count != marks.Count || found.Contains(digits.Count))
            return false;

        int radixAt = tokens.FindIndex(t => t.Kind == TokenKind.Radix);
        var integer = tokens.Take(radixAt < 0 ? tokens.Count : radixAt).ToList();
        var drawn = Enumerable.Range(0, integer.Count).Where(k => integer[k].Kind == TokenKind.Group)
            .Select(k => integer.Skip(k).Count(t => t.Kind == TokenKind.Digit)).ToHashSet();
        int size = GroupSize(tokens, radixAt);
        if (size == 0)
            return false;
        // The picture's own places, then every group size beyond the leftmost; or the group size throughout.
        int last = drawn.Max();
        for (int at = last + size; at < digits.Count; at += size)
            drawn.Add(at);
        drawn.RemoveWhere(at => at >= digits.Count);
        return found.SetEquals(drawn)
            || found.SetEquals(Enumerable.Range(1, digits.Count).Select(k => k * size).Where(at => at < digits.Count));
    }

    /// <summary>The canonical number a parse matched.</summary>
    public static bool TryCanonical(Match match, string prefix, string body, out string canonical)
    {
        canonical = string.Empty;
        var integer = string.Concat(match.Groups[prefix + "i"].Captures.Select(c => c.Value));
        var fraction = string.Concat(match.Groups[prefix + "f"].Captures.Select(c => c.Value));
        if (integer.Length + fraction.Length == 0)
            return false;
        var number = new XfaNumber(match.Groups[prefix + "neg"].Success, integer.TrimStart('0'), fraction,
            match.Groups[prefix + "r"].Success || fraction.Length > 0);
        if (match.Groups[prefix + "pct"].Success)
            number = number.DividedByHundred();
        canonical = number.ToString();
        return true;
    }
}
