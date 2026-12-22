using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Forms;

/// <summary>
/// What a field's additional actions (<c>/AA</c>, ISO 32000-2 §12.6.3 Table 199) ask for, as far as excise
/// carries it out (#2369): format (<c>/F</c>), keystroke (<c>/K</c>), validate (<c>/V</c>) and calculate
/// (<c>/C</c>), each when its script is one call to a standard form function, or for a calculation also a
/// formula in simplified field notation (<see cref="FieldFormula"/>). No script is ever run; one that
/// is anything else is named in <see cref="NotRun"/>.
/// </summary>
internal sealed class FormFieldScripts
{
    private static readonly FormFieldScripts None = new();

    /// <summary>How the value is shown; null when it is shown as stored.</summary>
    internal FormFieldFormat? Format { get; private init; }

    /// <summary>What may be typed; null when anything may.</summary>
    internal FormFieldFormat? Input { get; private init; }

    internal FormRange? Range { get; private init; }

    internal FormCalculation? Calculation { get; private init; }

    /// <summary>The triggers (F, K, V, C) whose script excise does not carry out.</summary>
    internal string NotRun { get; private init; } = "";

    internal static FormFieldScripts Read(PdfDocument document, PdfField field)
    {
        if (field.FieldType is not (PdfFieldType.Text or PdfFieldType.Choice))
            return None;

        var notRun = "";
        var format = Find("F") is { } f ? Known("F", f, Call(FormFieldFormat.Create)) : null;
        var input = Find("K") is { } k ? Known("K", k, Call(FormFieldFormat.Create)) : null;
        var range = Find("V") is { } v ? Known("V", v, Call(FormRange.Create)) : null;
        var calculation = Find("C") is { } c ? Known("C", c, FormCalculation.Read) : null;
        if (format == null && input == null && range == null && calculation == null && notRun.Length == 0)
            return None;
        return new FormFieldScripts
        {
            Format = format,
            // A format without a keystroke script still says what the field holds.
            Input = input ?? format,
            Range = range,
            Calculation = calculation,
            NotRun = notRun,
        };

        static Func<string, T?> Call<T>(Func<FormScriptCall, T?> create) where T : class =>
            script => FormScriptCall.TryParse(script) is { } call ? create(call) : null;

        T? Known<T>(string trigger, PdfAction action, Func<string, T?> read) where T : class
        {
            if (action is { Type: "JavaScript", JavaScriptSource: { } script, Next: null })
            {
                if (FormScriptCall.IsEmpty(script))
                    return null;
                if (read(script) is { } known)
                    return known;
            }
            notRun += trigger;
            return null;
        }

        // On the field, an ancestor, or (producers do this) its widget.
        PdfAction? Find(string trigger)
        {
            var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            for (var at = field.RawDictionary; at != null && visited.Add(at); at = Resolve(at.GetOptional("Parent")))
                if (Action(at, trigger) is { } action)
                    return action;
            return field.WidgetDictionaries.Count > 0 ? Action(field.WidgetDictionaries[0], trigger) : null;
        }

        PdfAction? Action(PdfDictionary holder, string trigger) =>
            Resolve(holder.GetOptional("AA"))?.GetOptional(trigger) is { } action ? PdfActionParser.Parse(document, action) : null;

        PdfDictionary? Resolve(PdfObject? obj) => obj == null ? null : document.Resolve(obj) as PdfDictionary;
    }

    /// <summary>
    /// The fields of <paramref name="document"/> whose scripts excise does not carry out: those that would
    /// calculate their value, and the number of others (custom formats and checks).
    /// </summary>
    internal static (IReadOnlyList<PdfField> Calculated, int Others) FindNotRun(PdfDocument document)
    {
        var calculated = new List<PdfField>();
        var others = 0;
        var fields = document.GetAcroForm()?.Fields ?? [];
        HashSet<string>? names = null;
        foreach (var field in fields)
        {
            var scripts = field.Scripts;
            var notRun = scripts.NotRun;
            if (notRun.Contains('C') || (scripts.Calculation is FieldFormula formula
                    && !formula.Fields.All((names ??= fields.Select(f => f.FullName).ToHashSet(StringComparer.Ordinal)).Contains)))
                calculated.Add(field);
            else if (notRun.Length > 0)
                others++;
        }
        return (calculated, others);
    }

    /// <summary>
    /// What a person filling the form must know about <see cref="FindNotRun"/>; null when there is nothing.
    /// </summary>
    internal static string? DescribeNotRun(IReadOnlyList<PdfField> calculated, int others)
    {
        const int Named = 3;
        if (calculated.Count > 0)
        {
            var names = calculated.Take(Named)
                .Select(f => UnicodeTextSafety.EscapeForDisplay(string.IsNullOrWhiteSpace(f.Tooltip) ? f.FullName : f.Tooltip.Trim()));
            var more = calculated.Count > Named ? $" and {calculated.Count - Named} more" : "";
            return $"These fields won't update by themselves: {string.Join(", ", names)}{more}. Check them before you rely on the form.";
        }
        return others > 0
            ? "Some fields format or check what you type with custom scripts. Your text is kept exactly as you type it."
            : null;
    }

    /// <summary>
    /// The value to store for what a person typed.
    /// </summary>
    /// <exception cref="ArgumentException">The text does not fit the field's format or range; the message says what does.</exception>
    internal string? Accept(string? typed)
    {
        if (string.IsNullOrWhiteSpace(typed))
            return typed;
        var value = Input?.Accept(typed);
        if (value == null && Input != null)
            throw new ArgumentException($"Enter {Input.Expected}.");
        value ??= typed;
        if (Range?.Problem(value) is { } problem)
            throw new ArgumentException(problem);
        return value;
    }
}

/// <summary><c>AFRange_Validate(bGreaterThan, nGreaterThan, bLessThan, nLessThan)</c>; both ends are allowed values.</summary>
internal sealed record FormRange(double? Least, double? Most)
{
    internal static FormRange? Create(FormScriptCall call)
    {
        var a = call.Arguments;
        if (call.Function != "AFRange_Validate" || a.Count != 4)
            return null;
        var least = FormFieldFormat.IsTrue(a[0]) ? FormFieldFormat.Number(a[1]) : null;
        var most = FormFieldFormat.IsTrue(a[2]) ? FormFieldFormat.Number(a[3]) : null;
        return new FormRange(least, most);
    }

    /// <summary>Why <paramref name="value"/> is out of range; null when it is in range or not a number.</summary>
    internal string? Problem(string value)
    {
        if (FormNumbers.Read(value) is not { } number || !(number < Least || number > Most))
            return null;
        return (Least, Most) switch
        {
            ({ } least, { } most) => $"The value must be between {FormNumbers.ToText(least)} and {FormNumbers.ToText(most)}.",
            ({ } least, null) => $"The value must be {FormNumbers.ToText(least)} or more.",
            _ => $"The value must be {FormNumbers.ToText(Most!.Value)} or less.",
        };
    }
}
