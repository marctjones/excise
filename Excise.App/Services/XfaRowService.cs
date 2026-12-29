using System.Collections.Generic;
using System.Linq;
using Excise.App.Models;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Xfa;

namespace Excise.App.Services;

/// <summary>
/// The repeating sections of a dynamic XFA form as the Form rows panel lists them (#2032). Adding and removing a
/// row goes through <see cref="XfaFormWork.ChangeRow"/>, as <c>excise fill-form --add-instance</c> and
/// <c>--remove-instance</c> do.
/// </summary>
internal static class XfaRowService
{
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
}
