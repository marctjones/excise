namespace Excise.Forms.Calculation;

/// <summary>
/// A total written in Acrobat's "simplified field notation" (#2538): <c>A * 0.08 - B</c>, which Acrobat stores as
/// <c>event.value = AFMakeNumber(getField("A").value) * 0.08 - AFMakeNumber(getField("B").value)</c>.
/// </summary>
/// <remarks>
/// Read as arithmetic, never run: numbers, field values read through <c>AFMakeNumber</c>, + - * / and
/// parentheses. Text with anything else in it is refused, and the caller reports the script as not run.
/// </remarks>
internal sealed record FieldFormula(IReadOnlyList<string> Fields, Func<IReadOnlyDictionary<string, double>, double> Arithmetic)
    : FormCalculation(Fields)
{
    /// <summary>Text can nest parentheses without end, and each level is a call here.</summary>
    private const int MaxDepth = 100;

    /// <summary>
    /// The result to 15 digits, which drops the binary tail of 0.1 + 0.2 and no digit a form holds. Null, as in
    /// other readers, when the arithmetic has none (a division by a field still blank).
    /// </summary>
    internal override double? Evaluate(Func<string, IReadOnlyList<double>> valuesOf)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var name in Fields)
            values[name] = valuesOf(name) is [var value, ..] ? value : 0;
        var result = Arithmetic(values);
        return double.IsFinite(result)
            ? double.Parse(result.ToString("G15", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture)
            : null;
    }

    internal static FieldFormula? TryParse(string script)
    {
        if (script.Length > FormScriptCall.MaxLength)
            return null;
        var at = 0;
        if (!Word(script, ref at, "event") || !FormScriptCall.Take(script, ref at, '.') || !Word(script, ref at, "value")
            || !FormScriptCall.Take(script, ref at, '='))
            return null;
        var fields = new List<string>();
        if (Sum(script, ref at, fields, 0) is not { } arithmetic)
            return null;
        FormScriptCall.Take(script, ref at, ';');
        return FormScriptCall.SkipBlank(script, ref at) && at >= script.Length && fields.Count > 0
            ? new FieldFormula(fields.Distinct(StringComparer.Ordinal).ToList(), arithmetic)
            : null;
    }

    private static Func<IReadOnlyDictionary<string, double>, double>? Sum(string s, ref int at, List<string> fields, int depth)
    {
        var left = Product(s, ref at, fields, depth);
        while (left != null)
        {
            var a = left;
            var plus = Operator(s, ref at, '+');
            if (!plus && !Operator(s, ref at, '-'))
                return left;
            if (Product(s, ref at, fields, depth) is not { } b)
                return null;
            left = plus ? v => a(v) + b(v) : v => a(v) - b(v);
        }
        return null;
    }

    private static Func<IReadOnlyDictionary<string, double>, double>? Product(string s, ref int at, List<string> fields, int depth)
    {
        var left = Operand(s, ref at, fields, depth);
        while (left != null)
        {
            var a = left;
            var times = Operator(s, ref at, '*');
            if (!times && !Operator(s, ref at, '/'))
                return left;
            if (Operand(s, ref at, fields, depth) is not { } b)
                return null;
            left = times ? v => a(v) * b(v) : v => a(v) / b(v);
        }
        return null;
    }

    private static Func<IReadOnlyDictionary<string, double>, double>? Operand(string s, ref int at, List<string> fields, int depth)
    {
        if (depth > MaxDepth || !FormScriptCall.SkipBlank(s, ref at) || at >= s.Length)
            return null;
        if (Operator(s, ref at, '-'))
            return Operand(s, ref at, fields, depth + 1) is { } negated ? v => -negated(v) : null;
        if (FormScriptCall.Take(s, ref at, '('))
            return Sum(s, ref at, fields, depth + 1) is { } inner && FormScriptCall.Take(s, ref at, ')') ? inner : null;
        if (char.IsAsciiDigit(s[at]) || s[at] == '.')
        {
            // 010 is eight in a script.
            var octal = s[at] == '0' && at + 1 < s.Length && char.IsAsciiDigit(s[at + 1]);
            return !octal && FormScriptCall.ReadNumber(s, ref at) is double number && !IsWordAt(s, at) ? _ => number : null;
        }
        if (!Word(s, ref at, "AFMakeNumber") || !FormScriptCall.Take(s, ref at, '('))
            return null;
        if (Word(s, ref at, "this") && !FormScriptCall.Take(s, ref at, '.'))
            return null;
        if (!Word(s, ref at, "getField") || !FormScriptCall.Take(s, ref at, '(')
            || !FormScriptCall.SkipBlank(s, ref at) || at >= s.Length || s[at] is not ('"' or '\'')
            || FormScriptCall.ReadString(s, ref at) is not { } name
            || !FormScriptCall.Take(s, ref at, ')') || !FormScriptCall.Take(s, ref at, '.') || !Word(s, ref at, "value")
            || !FormScriptCall.Take(s, ref at, ')'))
            return null;
        fields.Add(name);
        return v => v[name];
    }

    /// <summary>One operator, and not the first half of <c>--</c>, <c>++</c>, <c>**</c> or an assignment.</summary>
    private static bool Operator(string s, ref int at, char expected)
    {
        var next = at;
        if (!FormScriptCall.Take(s, ref next, expected) || (next < s.Length && (s[next] == expected || s[next] == '=')))
            return false;
        at = next;
        return true;
    }

    private static bool Word(string s, ref int at, string expected)
    {
        var next = at;
        if (!FormScriptCall.SkipBlank(s, ref next) || FormScriptCall.ReadIdentifier(s, ref next) != expected)
            return false;
        at = next;
        return true;
    }

    private static bool IsWordAt(string s, int at) => at < s.Length && (char.IsLetterOrDigit(s[at]) || s[at] is '_' or '$' or '.');
}
