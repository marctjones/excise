using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Where each field input goes on a page, and the Tab order a person reads
/// the form in. Shared by the single-page overlay and the continuous slots.
/// Nested types stay on <see cref="FormFieldInputFactory"/> so existing callers
/// keep the same names.
/// </summary>
internal static class FormFieldPlacement
{
    internal static List<FormFieldInputFactory.Placement> Placements(IEnumerable<PdfField> fields, int pageNumber)
    {
        var placements = new List<FormFieldInputFactory.Placement>();
        foreach (var field in fields)
        {
            if (field.FieldType == PdfFieldType.Button && !field.IsPushButton && field.Widgets.Count > 1
                && field.Widgets.All(w => w.ExportValue != null))
            {
                var group = new FormFieldInputFactory.MemberGroup();
                foreach (var widget in field.Widgets)
                {
                    var flags = (PdfAnnotationFlags)(widget.Dictionary?.GetInt("F", 0) ?? 0);
                    if ((widget.PageNumber ?? field.PageNumber) != pageNumber
                        || (flags & (PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)) != 0)
                        continue;
                    var label = ReferenceEquals(widget.Dictionary, field.RawDictionary) ? null : widget.Dictionary?.GetStringOrNull("TU");
                    placements.Add(new FormFieldInputFactory.Placement(field, widget.Rect, new FormFieldInputFactory.Member(widget.ExportValue!, label, group)));
                }
            }
            else if (FormFieldInputFactory.InputRect(field) is { } rect)
            {
                placements.Add(new FormFieldInputFactory.Placement(field, rect, null));
            }
        }
        // The rows are read from the whole field, caption included, as OrderFormFieldsForTabbing does.
        return OrderForTabbing(placements, p => p.Member != null ? p.Rect : p.Field.Rect ?? p.Rect, p => p.Field.FullName);
    }

    /// <summary>
    /// Order fields the way a person reads a form: top to bottom, then left to right.
    /// </summary>
    /// <remarks>
    /// "Top to bottom" is by ROW, not by the exact top edge: two fields on one printed row whose
    /// tops differ by a few hundredths of a point (every real form has them) were visited right to
    /// left, Middle name before First name (#2056). A field joins the row of the highest field in
    /// it when the two overlap vertically by at least half of the smaller height; a row is then
    /// walked left to right. Measured against the order the form's author listed the widgets in
    /// (/Annots), this follows it on the passport forms where the exact-top sort followed a third.
    /// </remarks>
    internal static List<PdfField> OrderFormFieldsForTabbing(IEnumerable<PdfField> fields) =>
        OrderForTabbing(fields.Where(f => f.Rect.HasValue), f => f.Rect!.Value, f => f.FullName);

    private static List<T> OrderForTabbing<T>(IEnumerable<T> items, Func<T, PdfRectangle> rectOf, Func<T, string> nameOf)
    {
        var rows = new List<List<T>>();
        foreach (var item in items
                     .OrderByDescending(i => rectOf(i).Top)
                     .ThenBy(i => rectOf(i).Left)
                     .ThenBy(nameOf, StringComparer.Ordinal))
        {
            var rect = rectOf(item);
            var row = rows.FirstOrDefault(r =>
            {
                var anchor = rectOf(r[0]);
                var overlap = Math.Min(rect.Top, anchor.Top) - Math.Max(rect.Bottom, anchor.Bottom);
                return overlap >= 0.5 * Math.Min(rect.Height, anchor.Height);
            });
            if (row == null) rows.Add(new List<T> { item });
            else row.Add(item);
        }

        return rows
            .SelectMany(r => r
                .OrderBy(i => rectOf(i).Left)
                .ThenByDescending(i => rectOf(i).Top)
                .ThenBy(nameOf, StringComparer.Ordinal))
            .ToList();
    }

    /// <summary>
    /// Names, rectangles and field dictionaries: a typed value must not look like a changed page, but
    /// a field whose dictionary was replaced must (#2030: an XFA fill lays the form out again and
    /// replaces every generated field, keeping names and often rectangles, so inputs built on the old
    /// fields would set stale ones).
    /// </summary>
    internal static int FormFieldSetSignature(IEnumerable<PdfField> fields)
    {
        var hash = new HashCode();
        foreach (var field in fields)
        {
            hash.Add(field.FullName, StringComparer.Ordinal);
            hash.Add(field.Rect);
            hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(field.RawDictionary));
        }
        return hash.ToHashCode();
    }

}
