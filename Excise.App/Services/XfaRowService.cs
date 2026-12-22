using System.Collections.Generic;
using System.Linq;
using Excise.App.Models;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Xfa;

namespace Excise.App.Services;

/// <summary>
/// The repeating sections of a dynamic XFA form for the Form rows panel (#2032): what the panel lists,
/// and adding and removing a row through the engine's instance manager
/// (<see cref="XfaDynamicFill.AddInstance"/>, <see cref="XfaDynamicFill.RemoveInstance"/>, the calls
/// behind <c>excise fill-form --add-instance/--remove-instance</c>). Each change returns the form data
/// before and after it, which undo and redo restore exactly (<see cref="XfaDynamicFill.RestoreData"/>):
/// adding a row back could not return a removed row's values or its place.
/// </summary>
internal static class XfaRowService
{
    /// <summary>The form data before and after one row change.</summary>
    internal sealed record Change(XfaDataSnapshot Before, XfaDataSnapshot After);

    /// <summary>The sections the panel lists; empty when the document is not a form this session can fill.</summary>
    public static IReadOnlyList<XfaRowSection> Describe(PdfDocument? document)
    {
        if (document?.XfaFillSession == null)
            return [];
        return XfaDynamicFill.RepeatingSections(document).Select(ToItem).ToList();
    }

    private static XfaRowSection ToItem(XfaRepeatingSection section)
    {
        var title = UnicodeTextSafety.EscapeForDisplay(section.Name);
        var limits = section.Max < 0
            ? $"at least {section.Min}"
            : section.Min == section.Max ? $"exactly {section.Min}" : $"{section.Min} to {section.Max}";
        var rowsText = section.Count == 1 ? "1 row" : $"{section.Count} rows";
        var refusal = section.Refusal == null ? null : UnicodeTextSafety.EscapeForDisplay(section.Refusal);
        var summary = refusal == null ? $"{rowsText} ({limits})" : $"{rowsText}; rows cannot be changed: {refusal}";

        string removeTip = refusal != null
            ? $"Rows of this section cannot be removed: {refusal}"
            : section.CanRemove
                ? "Remove this row and its values"
                : $"This section needs at least {section.Min} row{(section.Min == 1 ? "" : "s")}";
        var rows = section.Instances
            .Select(i => new XfaRow(
                i.PageIndex >= 0 ? $"Row {i.Index + 1} (page {i.PageIndex + 1})" : $"Row {i.Index + 1}",
                i.SomPath, section.CanRemove, removeTip, title, i.Area))
            .ToList();
        string addTip = refusal != null
            ? $"Rows of this section cannot be added: {refusal}"
            : section.CanAdd
                ? "Add a row after the last one"
                : $"This section takes at most {section.Max} row{(section.Max == 1 ? "" : "s")}";
        return new XfaRowSection(title, summary, section.Expression, section.CanAdd, rows) { AddToolTip = addTip };
    }

    /// <summary>Add a row after the last one and lay the form out once. Throws <see cref="System.InvalidOperationException"/> when the engine refuses; the document is then unchanged.</summary>
    public static Change AddRow(PdfDocument document, string expression)
    {
        var before = XfaDynamicFill.CaptureData(document);
        XfaDynamicFill.AddInstance(document, expression);
        return new Change(before, XfaDynamicFill.CaptureData(document));
    }

    /// <summary>Remove the row <paramref name="somPath"/> names and lay the form out once; as <see cref="AddRow"/>.</summary>
    public static Change RemoveRow(PdfDocument document, string somPath)
    {
        var before = XfaDynamicFill.CaptureData(document);
        XfaDynamicFill.RemoveInstance(document, somPath);
        return new Change(before, XfaDynamicFill.CaptureData(document));
    }

    /// <summary>Put the form data back as <paramref name="snapshot"/> holds it and lay the form out once (undo and redo).</summary>
    public static void Restore(PdfDocument document, XfaDataSnapshot snapshot) => XfaDynamicFill.RestoreData(document, snapshot);
}
