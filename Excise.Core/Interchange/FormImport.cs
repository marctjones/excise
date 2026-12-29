using Excise.Core.Document;
using Excise.Core.Forms;
using Excise.Core.Primitives;

namespace Excise.Core.Interchange;

/// <summary>One field an import changed.</summary>
/// <param name="Index">Which of the fields with that name: a damaged form may have several.</param>
internal sealed record FieldChange(string FullName, int Index, string? Before, string? After);

/// <summary>What importing form values did.</summary>
/// <param name="Changes">In the order made. A total the form calculated again is one too.</param>
/// <param name="Filled">How many fields of the file are now in the form, those that already had the value too.</param>
/// <param name="Problems">What was not imported and why, in sentences for the user.</param>
internal sealed record FormImportResult(IReadOnlyList<FieldChange> Changes, int Filled, IReadOnlyList<string> Problems);

/// <summary>Puts the form values of a data file into a PDF's form, by field name.</summary>
internal static class FormImport
{
    internal static FormImportResult Apply(PdfDocument document, FormsDataFile file) =>
        ApplyInSteps(document, file).Last()!;

    /// <summary>One field a step, so that a window can stay in use between them (#2896). Only the last step has the result.</summary>
    internal static IEnumerable<FormImportResult?> ApplyInSteps(PdfDocument document, FormsDataFile file)
    {
        if (document.XfaFillSession != null)
        {
            yield return new([], 0, ["This is a dynamic XFA form. FDF and XFDF files cannot fill it."]);
            yield break;
        }
        var fields = document.GetAcroForm()?.Fields ?? [];
        if (fields.Count == 0)
        {
            yield return new([], 0, ["This PDF has no form fields."]);
            yield break;
        }

        var byName = fields.Where(f => f.FullName.Length > 0).ToLookup(f => f.FullName, StringComparer.Ordinal);
        var problems = new List<string>();
        var unknown = new List<string>();
        var before = new List<(PdfField Field, string? Value)>();
        var calculated = new List<(PdfField Field, string Wanted)>();
        var filled = 0;
        foreach (var entry in file.Fields)
        {
            var targets = byName[entry.FullName].Where(f => !f.IsPushButton).ToList();
            if (targets.Count == 0)
            {
                // A blank value for a field that is not there loses nothing.
                if (!byName.Contains(entry.FullName) && entry.Values.Any(v => v.Length > 0))
                    unknown.Add(Shown(entry.FullName));
                continue;
            }

            var taken = true;
            foreach (var field in targets)
            {
                var problem = Fill(document, field, entry, before, calculated);
                if (problem != null)
                    problems.Add($"'{Shown(field.FullName)}': {problem}");
                taken &= problem == null;
            }
            if (taken)
                filled++;
            yield return null;
        }

        // Once, when every value is in: a total made after each field would use old numbers.
        before.AddRange(FormCalculation.Recalculate(document, problems).Select(c => (c.Field, c.OldValue)));
        foreach (var (field, wanted) in calculated)
            if (!Same(field, wanted))
            {
                filled--;
                problems.Add($"'{Shown(field.FullName)}': the form calculates this field, and its result is not the value in the file.");
            }
        if (unknown.Count > 0)
            problems.Insert(0, (unknown.Count == 1 ? "This PDF has no field named " : "This PDF has no fields named ")
                + string.Join(", ", unknown.Distinct().Select(n => $"'{n}'")) + ".");

        var changes = before
            .GroupBy(c => c.Field.RawDictionary, ReferenceEqualityComparer.Instance)
            .Select(g => g.First())
            .Where(c => !string.Equals(c.Field.Value, c.Value, StringComparison.Ordinal))
            .Select(c => new FieldChange(c.Field.FullName, byName[c.Field.FullName].ToList().FindIndex(
                f => ReferenceEquals(f.RawDictionary, c.Field.RawDictionary)), c.Value, c.Field.Value))
            .ToList();
        yield return new(changes, filled, problems);
    }

    /// <summary>Put back what the fields held before an import, or what it gave them.</summary>
    internal static void Restore(PdfDocument document, IReadOnlyList<FieldChange> changes, bool before)
    {
        var fields = (document.GetAcroForm()?.Fields ?? []).ToLookup(f => f.FullName, StringComparer.Ordinal);
        foreach (var change in changes)
            fields[change.FullName].ElementAtOrDefault(Math.Max(0, change.Index))?.RestoreValue(before ? change.Before : change.After);
    }

    /// <returns>Why the field did not take the value; null when it did.</returns>
    private static string? Fill(
        PdfDocument document, PdfField field, FormsDataField entry,
        List<(PdfField, string?)> before, List<(PdfField, string)> calculated)
    {
        if (field.FieldType is PdfFieldType.Signature or PdfFieldType.Unknown)
            return "signatures are not imported.";
        if (entry.Values.Count > 1)
            return "it has several choices selected, which Excise cannot set.";
        var held = field.RawDictionary.GetOptional("V") is { } v ? document.Resolve(v) : null;
        if (held is PdfArray)
            return "several choices are selected in it, which Excise cannot change.";

        var value = entry.Values.Count == 0 ? "" : entry.Values[0];
        value = field.FieldType switch
        {
            PdfFieldType.Button => value.Length == 0 ? "Off" : StateOf(document, field, value),
            PdfFieldType.Choice => field.OptionShowing(value) ?? value,
            _ => value,
        };
        if (Same(field, value))
            return null;
        if (field.IsReadOnly)
        {
            if (field.SigningLock is { } locked)
                return locked;
            if (field.Scripts.Calculation == null)
                return "it is read-only.";
            calculated.Add((field, value));
            return null;
        }

        var old = field.Value;
        try
        {
            if (field.FieldType == PdfFieldType.Text && value.Length > 0)
            {
                if (MaxLength(document, field) is { } most && value.Length > most)
                    return $"the value is longer than the {most} characters the field takes.";
                // The file holds stored values; what a person types is checked, so it is checked in that form.
                value = field.Scripts.Accept(field.Scripts.Input?.Edit(value) ?? value) ?? value;
            }
            field.SetValue(value.Length == 0 ? null : value);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return $"{Shown(value)} was refused. {FirstLine(ex)}";
        }
        before.Add((field, old));
        before.AddRange(field.LinkedChanges.Select(c => (c.Field, c.OldValue)));
        return null;
    }

    private static bool Same(PdfField field, string value)
    {
        var held = field.Value ?? (field.FieldType == PdfFieldType.Button ? "Off" : "");
        return string.Equals(field.FieldType == PdfFieldType.Choice ? field.OptionShowing(held) : held, value, StringComparison.Ordinal);
    }

    /// <summary>A button whose states are numbered has its export values in <c>/Opt</c>, one a widget (§12.7.5.2.3).</summary>
    private static string StateOf(PdfDocument document, PdfField field, string value)
    {
        if (value == "Off" || field.ButtonExportValues.Contains(value)
            || field.RawDictionary.GetOptional("Opt") is not { } opt || document.Resolve(opt) is not PdfArray exports)
            return value;
        var index = exports.Select(document.Resolve).ToList().FindIndex(e => (e as PdfString)?.Value == value);
        return index >= 0 && index < field.Widgets.Count && field.Widgets[index].ExportValue is { } state ? state : value;
    }

    private static int? MaxLength(PdfDocument document, PdfField field)
    {
        PdfDictionary? at = field.RawDictionary;
        for (var depth = 0; at != null && depth < 32; depth++)
        {
            if (at.GetOptional("MaxLen") is { } most)
                return document.Resolve(most) is PdfInteger { Value: > 0 and <= int.MaxValue } number ? (int)number.Value : null;
            at = at.GetOptional("Parent") is { } parent ? document.Resolve(parent) as PdfDictionary : null;
        }
        return null;
    }

    private static string FirstLine(Exception ex) => ex is ArgumentException { ParamName: { } name }
        ? ex.Message.Replace($" (Parameter '{name}')", "", StringComparison.Ordinal)
        : ex.Message;

    private static string Shown(string text) => UnicodeTextSafety.EscapeForDisplay(text.Length > 80 ? text[..80] + "…" : text);
}
