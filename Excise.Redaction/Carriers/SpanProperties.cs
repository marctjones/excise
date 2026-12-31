using Excise.Content;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Carriers;

/// <summary>Finds the property list of a marked-content span, written in the content stream or listed on the page.</summary>
internal static class SpanProperties
{
    /// <summary>
    /// The <c>/Properties</c> key a <c>BDC</c> names, or null when it carries an
    /// inline dictionary (or nothing). §14.6.2: the operands are
    /// <c>tag properties BDC</c>, so the NAME is the second one — the first is
    /// the tag (<c>/Span</c>) and must not be mistaken for it.
    /// </summary>
    internal static PdfName? NameOf(ContentOperator bdc) =>
        bdc.MarkedContentProperties as PdfName;

    /// <summary>
    /// The property list a <c>BDC</c> or <c>DP</c> carries: inline, or by NAME
    /// through <paramref name="properties"/> (#1599, #1849).
    /// </summary>
    internal static PdfDictionary? Of(ContentOperator op, PdfDocument doc, PdfDictionary? properties) =>
        op.MarkedContentProperties as PdfDictionary
        ?? (NameOf(op) is { } name
            ? properties?.ResolveDictionary(doc, name.Value)
            : null);

    /// <summary>The page's <c>/Resources /Properties</c>, where a named property list resolves.</summary>
    internal static PdfDictionary? OfPage(PdfPage page) =>
        page.Resources?.ResolveDictionary(page.Document, "Properties");
}
