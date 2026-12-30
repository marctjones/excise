using System.Text;
using System.Text.RegularExpressions;

namespace Excise.Core.Xfa;

/// <summary>
/// Text picture clauses (XFA 3.3 p1183-1184): <c>A</c> a letter, <c>X</c> any character, <c>O</c> and
/// <c>0</c> a letter or digit, <c>9</c> a digit; everything else is literal. Formatting consumes the
/// value one character per symbol and fails unless the value is used up exactly (p1159, Example 26.12:
/// a value that fits no alternative passes through unchanged). Parsing keeps only the characters the
/// symbols matched (Example 26.32).
/// </summary>
internal static class XfaTextPicture
{
    private const string Symbols = "AXO09";

    public static string? Check(string body)
        => XfaPictureToken.TryTokenize(body, string.Empty, Symbols, out _, out var bad)
            ? null
            : $"the text picture '{body}' has the symbol '{bad}', which excise does not apply (#2019)";

    public static bool TryFormat(string body, string value, out string text)
    {
        text = string.Empty;
        if (!XfaPictureToken.TryTokenize(body, string.Empty, Symbols, out var tokens, out _))
            return false;
        var sb = new StringBuilder();
        int next = 0;
        foreach (var token in tokens)
        {
            XfaPicture.Tick();
            if (token.IsLiteral)
            {
                sb.Append(token.Literal);
                continue;
            }
            if (token.Symbol is '?' or '*' or '+')
            {
                sb.Append(' ');
                continue;
            }
            if (next >= value.Length || !Fits(token.Symbol, value[next]))
                return false;
            sb.Append(value[next++]);
        }
        if (next != value.Length)
            return false;
        text = sb.ToString();
        return true;
    }

    private static bool Fits(char symbol, char c) => symbol switch
    {
        'A' => char.IsLetter(c),
        '9' => char.IsAsciiDigit(c),
        'X' => true,
        _ => char.IsLetterOrDigit(c),
    };

    public static string? ParsePattern(string body, string prefix)
    {
        if (!XfaPictureToken.TryTokenize(body, string.Empty, Symbols, out var tokens, out _))
            return null;
        var sb = new StringBuilder();
        var group = prefix + "t";
        foreach (var token in tokens)
        {
            XfaPicture.Tick();
            if (token.IsLiteral)
                sb.Append(Regex.Escape(token.Literal!));
            else if (token.Symbol is '?' or '*' or '+')
                sb.Append(XfaPictureToken.GlobalPattern(token.Symbol));
            else
                sb.Append(token.Symbol switch
                {
                    'A' => $"(?<{group}>\\p{{L}})",
                    '9' => $"(?<{group}>[0-9])",
                    'X' => $"(?<{group}>.)",
                    _ => $"(?<{group}>[\\p{{L}}\\p{{Nd}}])",
                });
        }
        return sb.ToString();
    }

    public static string Canonical(Match match, string prefix)
        => string.Concat(match.Groups[prefix + "t"].Captures.Select(c => c.Value));
}
