using System.Globalization;

namespace Excise.XfaJavaScript;

/// <summary>Acrobat's <c>util</c> object. Only <c>printd</c> and <c>scand</c> are here.</summary>
internal sealed class JsAcrobatUtil
{
    public static readonly JsAcrobatUtil Value = new();

    public static object Member(string name) => name is "printd" or "scand"
        ? new JsFunctionValue("util", name)
        : throw new JsRefuseException("util." + name);
}

/// <summary>
/// <c>util.printd</c> and <c>util.scand</c>, which write and read a date by a pattern such as <c>yyyy/mm/dd</c>, as
/// far as Adobe's JavaScript reference describes them. What it leaves open ends the script: names of months and days,
/// whose language is Acrobat's own, and a text that has digits but doesn't fit the pattern.
/// </summary>
internal sealed class JsAcrobatDates(JsConvert convert, JsDateMethods dates, JsBudget budget)
{
    /// <summary>A run of one pattern letter, or one other character (<see cref="Count"/> 0).</summary>
    private readonly record struct Token(char Letter, int Count)
    {
        public bool IsPart => Count > 0;

        /// <summary>Where the value stands in the seven parts of a date; 7 for the half of the day.</summary>
        public int Part => Letter switch { 'y' => 0, 'm' => 1, 'd' => 2, 'H' or 'h' => 3, 'M' => 4, 's' => 5, _ => 7 };
    }

    public object? Call(string name, IReadOnlyList<object?> args)
    {
        if (args.Count > 2 && JsConvert.ToBoolean(args[2])) throw new JsRefuseException($"util.{name} with a pattern of the form");
        if (args.Count < 2) throw new JsRefuseException($"util.{name} without a pattern and a date");
        return name == "printd" ? Print(args[0], args[1]) : Scan(args[0], args[1]);
    }

    private string Print(object? format, object? value)
    {
        var pattern = format switch
        {
            string text => text,
            0d => @"\D:yyyymmddHHMMss",
            1d => "yyyy.mm.dd HH:MM:ss",
            _ => throw new JsRefuseException("util.printd with this pattern"),   // 2 is written as the computer's language has it
        };
        if (value is not JsDateValue date || double.IsNaN(date.Time)) throw new JsRefuseException("util.printd without a date");
        budget.ReserveString(pattern.Length * 2L);
        var parts = dates.LocalParts(date.Time);
        return string.Concat(Read(pattern, "printd").Select(t => t switch
        {
            { IsPart: false } => t.Letter.ToString(),
            { Letter: 't' } => throw new JsRefuseException("util.printd with 't'"),
            { Letter: 'y', Count: 2 } => Digits(parts[0] % 100, 2),
            { Letter: 'm' } => Digits(parts[1] + 1, t.Count),
            { Letter: 'h' } => Digits((parts[3] + 11) % 12 + 1, t.Count),
            _ => Digits(parts[t.Part], t.Count),
        }));

        static string Digits(double number, int count) => ((int)number).ToString(new string('0', count), CultureInfo.InvariantCulture);
    }

    private JsDateValue? Scan(object? format, object? value)
    {
        if (format is not string pattern) throw new JsRefuseException("util.scand with this pattern");
        var tokens = Read(pattern, "scand");
        var text = JsConvert.IsNullish(value) ? "" : convert.ToText(value).Trim();
        budget.Work(text.Length);
        budget.ReserveObjects(1);
        if (!text.AsSpan().ContainsAnyInRange('0', '9')) return null;   // no date at all

        double[] parts = [double.NaN, double.NaN, double.NaN, 0, 0, 0, 0, double.NaN];
        var at = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (!token.IsPart)
            {
                if (at >= text.Length || text[at++] != token.Letter) throw Unclear(text, pattern);
                continue;
            }
            // Two parts with nothing between them can only be told apart by their length.
            var isFixed = i + 1 < tokens.Count && tokens[i + 1].IsPart;
            parts[token.Part] = token.Letter == 't' ? Half(text, ref at, token.Count) : Number(text, ref at, token, isFixed);
            if (double.IsNaN(parts[token.Part])) throw Unclear(text, pattern);
        }
        if (at != text.Length) throw Unclear(text, pattern);

        var isTwelve = tokens.Any(t => t.Letter == 'h' && t.IsPart);
        if (isTwelve == double.IsNaN(parts[7]) || double.IsNaN(parts[0]) && double.IsNaN(parts[1]) && double.IsNaN(parts[2]))
            throw new JsRefuseException($"util.scand with the pattern '{Short(pattern)}'");
        if (isTwelve)
        {
            if (parts[3] is < 1 or > 12) return null;
            parts[3] = parts[3] % 12 + parts[7];
        }
        // The reference doesn't say what a year, month or day that the pattern leaves out becomes. Such a date can be
        // told from none, and that is all.
        var isVague = parts.Take(3).Any(double.IsNaN);
        if (double.IsNaN(parts[0])) parts[0] = 2000;
        if (double.IsNaN(parts[1])) parts[1] = 1;
        if (double.IsNaN(parts[2])) parts[2] = 1;
        return dates.FromLocal(parts.AsSpan(0, 7)) is { } time ? new JsDateValue(time) { IsVague = isVague } : null;
    }

    private static double Number(string text, ref int at, Token token, bool isFixed)
    {
        var most = token.Letter == 'y' ? 4 : 2;
        var start = at;
        while (at < text.Length && at - start < (isFixed ? token.Count : most) && char.IsAsciiDigit(text[at])) at++;
        var length = at - start;
        if (length == 0 || (isFixed && length != token.Count) || (token.Letter == 'y' && length is not (2 or 4))) return double.NaN;
        var number = int.Parse(text.AsSpan(start, length), CultureInfo.InvariantCulture);
        // The "Date Horizon" of the reference.
        return token.Letter == 'y' && length == 2 ? number + (number < 50 ? 2000 : 1900) : number;
    }

    private static double Half(string text, ref int at, int count)
    {
        var half = at + count <= text.Length ? text.Substring(at, count).ToLowerInvariant() : "";
        at += count;
        return half switch { "a" or "am" => 0, "p" or "pm" => 12, _ => double.NaN };
    }

    private static List<Token> Read(string pattern, string function)
    {
        if (pattern.Length > 100) throw new JsRefuseException($"util.{function} with a long pattern");
        var tokens = new List<Token>();
        for (var i = 0; i < pattern.Length;)
        {
            var letter = pattern[i];
            if (letter == '\\' && i + 1 < pattern.Length)
            {
                tokens.Add(new Token(pattern[i + 1], 0));
                i += 2;
                continue;
            }
            var count = 1;
            if (char.IsAsciiLetter(letter))
            {
                while (i + count < pattern.Length && pattern[i + count] == letter) count++;
                if (!(letter == 'y' ? count is 2 or 4 : letter is 'm' or 'd' or 'H' or 'h' or 'M' or 's' or 't' && count <= 2))
                    throw new JsRefuseException($"util.{function} with '{new string(letter, Math.Min(count, 10))}'");
                tokens.Add(new Token(letter, count));
            }
            else
            {
                tokens.Add(new Token(letter, 0));
            }
            i += count;
        }
        return tokens;
    }

    private static JsRefuseException Unclear(string text, string pattern) =>
        new($"reading '{Short(text)}' as a date like '{Short(pattern)}'");

    private static string Short(string text) => text.Length > 40 ? text[..40] + "…" : text;
}
