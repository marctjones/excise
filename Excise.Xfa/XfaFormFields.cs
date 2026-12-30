using Excise.Core.Document;

namespace Excise.Core.Xfa;

/// <summary>What the fields of a document ask about its XFA form.</summary>
internal sealed class XfaFormFields : IXfaForms
{
    public bool IsFilledThroughData(PdfDocument document) => document.XfaFillSession != null;

    public IReadOnlySet<string> MultilineFieldNames(PdfDocument document) => XfaMultilineFieldNames.Read(document);

    public XfaFieldEditInfo? Describe(PdfDocument document, PdfField field) => XfaDynamicFill.Describe(document, field);

    public string? DisplayText(PdfDocument document, PdfField field) => XfaDynamicFill.DisplayText(document, field);

    public bool TrySetValue(PdfDocument document, PdfField field, string? value, bool held = false) =>
        XfaDynamicFill.TrySetValue(document, field, value, held);

    public void EnsureValueWritable(PdfDocument document, string? value, string fieldName) =>
        XfaStaticDataSync.EnsureValueWritable(document, value, fieldName);

    public IReadOnlyList<PdfFieldLinkedChange> TakeValue(PdfDocument document, PdfField field, string? value) =>
        XfaStaticDataSync.Apply(document, field, value);
}
