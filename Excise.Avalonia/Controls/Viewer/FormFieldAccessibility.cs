using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Localization;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>The tooltip, accessible name and help text of a form-field input.</summary>
internal static partial class FormFieldAccessibility
{
    /// <summary>
    /// The field's name, then (#2030, generated XFA fields) why it is read-only or what the form asks
    /// of its value. Every line is document text and is escaped.
    /// </summary>
    /// <summary>
    /// The tooltip: the field's label (<c>/TU</c>) when the document gives one, then its
    /// fully-qualified name, then for a dynamic XFA field why it is read-only and what the form asks, and
    /// for a field a signature locks who signed (#2616).
    /// </summary>
    internal static string? FieldTooltip(PdfField field, Excise.Core.Document.XfaFieldEditInfo? xfa)
    {
        var lines = new List<string>();
        if (Label(field) is { } label)
            lines.Add(label);
        lines.AddRange(Notes(field, xfa));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>
    /// #2405: the field's accessible name. The PDF's own label for assistive technology, the
    /// alternate field name <c>/TU</c> (ISO 32000-2 §12.7.4.1), when it has one; otherwise the
    /// field's partial name without its <c>[0]</c> indices, never the whole dotted path.
    /// </summary>
    internal static string AccessibleName(PdfField field)
    {
        if (Label(field) is { } label)
            return label;
        var name = string.IsNullOrWhiteSpace(field.PartialName) ? field.FullName : field.PartialName;
        var readable = ArrayIndex().Replace(name, string.Empty).Trim();
        return UnicodeTextSafety.EscapeForDisplay(readable.Length > 0 ? readable : name);
    }

    /// <summary>The name of one circle of a radio group: the field's, then the circle's own label or value.</summary>
    internal static string AccessibleName(PdfField field, FormFieldInputFactory.Member? member) => member == null
        ? AccessibleName(field)
        : AccessibleName(field) + ": " + UnicodeTextSafety.EscapeForDisplay(
            string.IsNullOrWhiteSpace(member.Label) ? member.State : member.Label.Trim());

    /// <summary>The read-only reasons and hints the tooltip shows, as help text; null for a field with none.</summary>
    internal static string? AccessibleHelpText(PdfField field, Excise.Core.Document.XfaFieldEditInfo? xfa)
    {
        var notes = Notes(field, xfa).ToList();
        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    private static string? Label(PdfField field) =>
        string.IsNullOrWhiteSpace(field.Tooltip) ? null : UnicodeTextSafety.EscapeForDisplay(field.Tooltip.Trim());

    private static IEnumerable<string> Notes(PdfField field, Excise.Core.Document.XfaFieldEditInfo? xfa)
    {
        string? locked = null;
        try { locked = field.SigningLock; }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex)) { /* A damaged signature must not cost the field its input. */ }
        if (locked != null)
            yield return UnicodeTextSafety.EscapeForDisplay(locked);
        if (xfa == null)
            yield break;
        if (!xfa.Editable)
            yield return MessageText.Format(Messages.ReadOnly, string.Join("; ", xfa.ReadOnlyReasons.Select(UnicodeTextSafety.EscapeForDisplay)));
        foreach (var hint in xfa.Hints)
            yield return UnicodeTextSafety.EscapeForDisplay(hint);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\[\d+\]")]
    private static partial System.Text.RegularExpressions.Regex ArrayIndex();

}
