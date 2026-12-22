using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Forms;

/// <summary><c>AFSimple_Calculate(cFunction, cFields)</c>: the sum, product, average, least or greatest of other fields (#2369).</summary>
internal sealed record FormCalculation(string Function, IReadOnlyList<string> Fields)
{
    internal static FormCalculation? Create(FormScriptCall call)
    {
        if (call is not { Function: "AFSimple_Calculate", Arguments: [string function, var fields] }
            || function is not ("SUM" or "PRD" or "AVG" or "MIN" or "MAX"))
            return null;
        return fields switch
        {
            IReadOnlyList<string> names => new FormCalculation(function, names),
            string list => new FormCalculation(function, list.Split(',', StringSplitOptions.TrimEntries)),
            _ => null,
        };
    }

    /// <summary>The result, to six decimals. A blank field counts as 0, in an average and a product too, as in every reader.</summary>
    internal double Evaluate(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
            return 0;
        var result = Function switch
        {
            "SUM" => FormNumbers.Sum(values),
            "AVG" => FormNumbers.Sum(values) / values.Count,
            "PRD" => values.Aggregate(1.0, (product, value) => product * value),
            "MIN" => values.Min(),
            _ => values.Max(),
        };
        var rounded = Math.Floor(result * 1e6 + 0.5) / 1e6;
        return double.IsFinite(rounded) ? rounded : 0;
    }

    /// <summary>
    /// Set every calculated field again, in the form's calculation order (<c>/CO</c>, ISO 32000-2 Table 224).
    /// A field with a calculation that <c>/CO</c> does not list is not calculated: no reader runs it.
    /// </summary>
    /// <returns>The fields whose value changed, and what each held before.</returns>
    internal static IReadOnlyList<PdfFieldLinkedChange> Recalculate(PdfDocument document, List<string> problems)
    {
        if (document.Catalog.GetOptional("AcroForm") is not { } formObject
            || document.Resolve(formObject) is not PdfDictionary formDictionary
            || formDictionary.GetOptional("CO") is not { } orderObject
            || document.Resolve(orderObject) is not PdfArray { Count: > 0 } order
            || document.GetAcroForm() is not { } form)
            return [];

        var byDictionary = new Dictionary<PdfDictionary, PdfField>(ReferenceEqualityComparer.Instance);
        foreach (var field in form.Fields)
        {
            byDictionary.TryAdd(field.RawDictionary, field);
            foreach (var widget in field.WidgetDictionaries)
                byDictionary.TryAdd(widget, field);
        }

        var calculable = form.Fields
            .Where(f => f.FieldType is not (PdfFieldType.Signature or PdfFieldType.Unknown) && !f.IsPushButton)
            .ToLookup(f => f.FullName, StringComparer.Ordinal);

        var changes = new List<PdfFieldLinkedChange>();
        foreach (var item in order)
        {
            if (document.Resolve(item) is not PdfDictionary dictionary || !byDictionary.TryGetValue(dictionary, out var target))
                continue;
            var scripts = FormFieldScripts.Read(document, target);
            if (scripts.Calculation is not { } calculation)
                continue;

            var values = calculation.Fields
                // The field of that name or, for the name of a group, each field in it.
                .SelectMany(name => calculable.Contains(name)
                    ? calculable[name]
                    : calculable.Where(g => g.Key.StartsWith(name + ".", StringComparison.Ordinal)).SelectMany(g => g))
                .Select(f => FormNumbers.Read(f.Value) ?? 0)
                .ToList();
            var result = FormNumbers.ToText(calculation.Evaluate(values));
            var old = target.Value;
            if (string.Equals(old, result, StringComparison.Ordinal))
                continue;
            if (scripts.Range?.Problem(result) is { } problem)
            {
                problems.Add($"'{UnicodeTextSafety.EscapeForDisplay(target.FullName)}' was not updated to {result}. {problem}");
                continue;
            }
            try
            {
                target.SetCalculatedValue(result);
                changes.Add(new PdfFieldLinkedChange(target, old));
            }
            catch (ArgumentException ex)
            {
                // A choice field without the result among its options, or a font that cannot draw it.
                problems.Add($"'{UnicodeTextSafety.EscapeForDisplay(target.FullName)}' was not updated to {result}. {ex.Message}");
            }
        }
        return changes;
    }
}
