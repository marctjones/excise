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
            ? UiText.Format(Strings.AtLeast, section.Min)
            : section.Min == section.Max ? UiText.Format(Strings.Exactly, section.Min) : UiText.Format(Strings.To, section.Min, section.Max);
        var rowsText = UiText.Plural(nameof(Strings.Rows_Other), section.Count);
        var refusal = section.Refusal == null ? null : UnicodeTextSafety.EscapeForDisplay(section.Refusal);
        var summary = refusal == null ? $"{rowsText} ({limits})" : UiText.Format(Strings.RowsCannotBeChanged, rowsText, refusal);

        string removeTip = refusal != null
            ? UiText.Format(Strings.RowsOfThisSectionCannotBe, refusal)
            : section.CanRemove
                ? Strings.RemoveThisRowAndItsValues
                : UiText.Plural(nameof(Strings.ThisSectionNeedsAtLeastRows_Other), section.Min);
        var rows = section.Instances
            .Select(i => new XfaRow(
                i.PageIndex >= 0 ? UiText.Format(Strings.RowPage, i.Index + 1, i.PageIndex + 1) : UiText.Format(Strings.Row, i.Index + 1),
                i.SomPath, section.CanRemove, removeTip, title, i.Area))
            .ToList();
        string addTip = refusal != null
            ? UiText.Format(Strings.RowsOfThisSectionCannotBeAdded, refusal)
            : section.CanAdd
                ? Strings.AddARowAfterTheLast
                : UiText.Plural(nameof(Strings.ThisSectionTakesAtMostRows_Other), section.Max);
        return new XfaRowSection(title, summary, section.Expression, section.CanAdd, rows) { AddToolTip = addTip };
    }
}
