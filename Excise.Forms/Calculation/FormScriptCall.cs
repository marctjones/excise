using System.Globalization;
using System.Text;

namespace Excise.Forms.Calculation;

/// <summary>
/// One call to a named function with literal arguments, read from a form field's script:
/// <c>AFNumber_Format(2, 0, 0, 0, "$", true);</c>. Arguments are <see cref="double"/>,
/// <see cref="string"/>, <see cref="bool"/> or <see cref="IReadOnlyList{T}"/> of string.
/// </summary>
/// <remarks>
/// Not a JavaScript parser and nothing is executed (#2369): text is accepted only when the whole of it
/// is a single call with literal arguments, comments and one trailing semicolon aside. Anything else,
/// a second statement included, is refused, and the caller reports the script as not run.
/// </remarks>
internal sealed record FormScriptCall(string Function, IReadOnlyList<object> Arguments)
{
    /// <summary>A form's script is a line; a longer text is a program, not one call.</summary>
    internal const int MaxLength = 64 * 1024;

    /// <summary>True when the script holds no code at all: blank, or comments only.</summary>
    internal static bool IsEmpty(string script)
    {
        var position = 0;
        return SkipBlank(script, ref position) && position >= script.Length;
    }

    internal static FormScriptCall? TryParse(string script)
    {
        if (script.Length > MaxLength)
            return null;
        var at = 0;
        if (!SkipBlank(script, ref at) || ReadIdentifier(script, ref at) is not { } function || !Take(script, ref at, '('))
            return null;

        var arguments = new List<object>();
        if (!Take(script, ref at, ')'))
        {
            do
            {
                if (ReadArgument(script, ref at) is not { } argument)
                    return null;
                arguments.Add(argument);
            } while (Take(script, ref at, ','));
            if (!Take(script, ref at, ')'))
                return null;
        }
        Take(script, ref at, ';');
        return SkipBlank(script, ref at) && at >= script.Length ? new FormScriptCall(function, arguments) : null;
    }

    private static object? ReadArgument(string s, ref int at)
    {
        if (!SkipBlank(s, ref at) || at >= s.Length)
            return null;
        if (s[at] is '"' or '\'')
            return ReadString(s, ref at);
        if (s[at] == '[')
        {
            at++;
            return ReadStrings(s, ref at, ']');
        }
        if (char.IsAsciiDigit(s[at]) || s[at] is '.' or '-' or '+')
            return ReadNumber(s, ref at);
        switch (ReadIdentifier(s, ref at))
        {
            case "true": return true;
            case "false": return false;
            case "new":
                return SkipBlank(s, ref at) && ReadIdentifier(s, ref at) == "Array" && Take(s, ref at, '(')
                    ? ReadStrings(s, ref at, ')')
                    : null;
            default: return null;
        }
    }

    private static List<string>? ReadStrings(string s, ref int at, char close)
    {
        var items = new List<string>();
        if (Take(s, ref at, close))
            return items;
        do
        {
            if (!SkipBlank(s, ref at) || at >= s.Length || s[at] is not ('"' or '\'') || ReadString(s, ref at) is not { } item)
                return null;
            items.Add(item);
        } while (Take(s, ref at, ','));
        return Take(s, ref at, close) ? items : null;
    }

    internal static object? ReadNumber(string s, ref int at)
    {
        var start = at;
        if (s[at] is '-' or '+') at++;
        while (at < s.Length && (char.IsAsciiDigit(s[at]) || s[at] == '.')) at++;
        return double.TryParse(s.AsSpan(start, at - start), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }

    internal static string? ReadString(string s, ref int at)
    {
        var quote = s[at++];
        var text = new StringBuilder();
        while (at < s.Length)
        {
            var c = s[at++];
            if (c == quote)
                return text.ToString();
            if (c is '\r' or '\n')
                return null;
            if (c != '\\')
            {
                text.Append(c);
                continue;
            }
            if (at >= s.Length)
                return null;
            c = s[at++];
            switch (c)
            {
                case 'n': text.Append('\n'); break;
                case 'r': text.Append('\r'); break;
                case 't': text.Append('\t'); break;
                case 'u' or 'x':
                    var digits = c == 'u' ? 4 : 2;
                    if (at + digits > s.Length
                        || !ushort.TryParse(s.AsSpan(at, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                        return null;
                    text.Append((char)code);
                    at += digits;
                    break;
                // Octal escapes and line continuations: no form tool writes them here.
                case '\r' or '\n' or (>= '0' and <= '9'): return null;
                default: text.Append(c); break;
            }
        }
        return null;
    }

    internal static string? ReadIdentifier(string s, ref int at)
    {
        var start = at;
        while (at < s.Length && (char.IsAsciiLetterOrDigit(s[at]) || s[at] is '_' or '$')) at++;
        return at > start && !char.IsAsciiDigit(s[start]) ? s[start..at] : null;
    }

    internal static bool Take(string s, ref int at, char expected)
    {
        if (!SkipBlank(s, ref at) || at >= s.Length || s[at] != expected)
            return false;
        at++;
        return true;
    }

    /// <summary>Skip white space and comments; false for a comment that never ends.</summary>
    internal static bool SkipBlank(string s, ref int at)
    {
        while (at < s.Length)
        {
            if (char.IsWhiteSpace(s[at]) || s[at] is '\uFEFF' or '\0')
            {
                at++;
            }
            else if (s[at] == '/' && at + 1 < s.Length && s[at + 1] == '/')
            {
                while (at < s.Length && s[at] is not ('\r' or '\n')) at++;
            }
            else if (s[at] == '/' && at + 1 < s.Length && s[at + 1] == '*')
            {
                var end = s.IndexOf("*/", at + 2, StringComparison.Ordinal);
                if (end < 0)
                    return false;
                at = end + 2;
            }
            else
            {
                break;
            }
        }
        return true;
    }
}
