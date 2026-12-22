using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// A form field that stores one text and draws another (#2277): an XFA picture draws a stored
/// <c>4321.5</c> as <c>$4,321.50</c>.
/// </summary>
/// <param name="Widget">The widget that draws it.</param>
/// <param name="Name">The field's name.</param>
/// <param name="Page">The page the widget is on.</param>
/// <param name="Stored">The field's value.</param>
/// <param name="Shown">The text the widget's appearance draws.</param>
internal sealed record RestatedFieldValue(PdfDictionary Widget, string Name, int Page, string Stored, string Shown);

/// <summary>
/// Redacting the stored text removes the stored value, and no search for it finds the drawn one. The page
/// then still shows the value, so the report must say so instead of reading clean. It names the field and not
/// the text: a report is often kept beside the redacted file.
/// </summary>
internal static class RestatedFieldValues
{
    /// <summary>
    /// The shown fields of an XFA form whose widget draws another text than the value. Not for a plain AcroForm:
    /// there a widget of a shared field can draw text that has nothing to do with the value.
    /// </summary>
    internal static List<RestatedFieldValue> Read(PdfDocument document)
    {
        var found = new List<RestatedFieldValue>();
        foreach (var field in document.GetAcroForm()?.Fields ?? [])
        {
            if (field.FieldType is not (PdfFieldType.Text or PdfFieldType.Choice)
                || field.Value is not { Length: > 0 } value)
                continue;
            for (var i = 0; i < field.WidgetDictionaries.Count; i++)
            {
                var widget = field.WidgetDictionaries[i];
                if (field.WidgetPageNumbers[i] is { } page && page >= 1 && page <= document.PageCount
                    && CarrierTextRecovery.TextDrawnByWidget(document, page, widget) is { } shown
                    && !string.IsNullOrWhiteSpace(shown) && !Same(shown, value))
                    found.Add(new RestatedFieldValue(widget, field.FullName, page, value, shown));
            }
        }
        return found;
    }

    /// <summary>One row per field in <paramref name="values"/> that stored the term and whose other text a page still shows.</summary>
    internal static IEnumerable<CarrierResult> StillShown(
        PdfDocument document, IEnumerable<RestatedFieldValue> values, string term, RedactionOptions options)
    {
        var reported = new HashSet<(string, int)>();
        foreach (var value in values)
        {
            if (TermMatch.Holds(value.Stored, [term], options.CaseSensitive, options.WholeWord, options.Separators)
                && !TermMatch.Holds(value.Shown, [term], options.CaseSensitive, options.WholeWord, options.Separators)
                && IsShown(document, value)
                && reported.Add((value.Name, value.Page)))
            {
                yield return new CarrierResult(
                    $"form field '{UnicodeTextSafety.EscapeForDisplay(value.Name)}' on page {value.Page}", false,
                    "the field stored the term and the page still shows its value written another way (a formatted " +
                    "number or date, for example); redact the text as the page shows it too (#2277)");
            }
        }
    }

    private static bool IsShown(PdfDocument document, RestatedFieldValue value)
    {
        if (value.Page > document.PageCount)
            return false;
        // The widget itself, or the page it was flattened into.
        if (CarrierTextRecovery.TextDrawnByWidget(document, value.Page, value.Widget) is { } drawn && !Same(drawn, value.Shown))
            return false;
        return WithoutSpace(string.Concat(document.GetPage(value.Page).Letters.Select(l => l.Value)))
            .Contains(WithoutSpace(value.Shown), StringComparison.Ordinal);
    }

    private static bool Same(string a, string b) => WithoutSpace(a) == WithoutSpace(b);

    private static string WithoutSpace(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
}
