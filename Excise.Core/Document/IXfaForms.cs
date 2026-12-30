using Excise.Core.Xfa;

namespace Excise.Core.Document;

/// <summary>
/// What a form field asks of the code for XFA forms. A PDF with an XFA form holds each value twice, in the field
/// and in the XFA data, so a field can't be read or set without it.
/// </summary>
internal interface IXfaForms
{
    /// <summary>The form is a dynamic XFA form that Excise laid out, and its fields are filled through its data (#2029).</summary>
    bool IsFilledThroughData(PdfDocument document);

    /// <summary>The text fields that the form's XFA template marks as multi-line (#1898), the same set while the template is the same.</summary>
    IReadOnlySet<string> MultilineFieldNames(PdfDocument document);

    /// <summary>For a field of a laid-out dynamic form: why it is read-only, and its hints (#2030). Null for any other.</summary>
    XfaFieldEditInfo? Describe(PdfDocument document, PdfField field);

    /// <summary>For a text field of a laid-out dynamic form: the text its page draws (#2033). Null for any other.</summary>
    string? DisplayText(PdfDocument document, PdfField field);

    /// <summary>Sets a field of a laid-out dynamic form (#2029). False for any other field: the caller sets it.</summary>
    /// <param name="held">The value is one that the field held before.</param>
    bool TrySetValue(PdfDocument document, PdfField field, string? value, bool held = false);

    /// <summary>Refuses a value that XML can't carry, before the field changes (#2013).</summary>
    /// <exception cref="ArgumentException">The form's data can't hold the value.</exception>
    void EnsureValueWritable(PdfDocument document, string? value, string fieldName);

    /// <summary>
    /// Writes a value that a field of a static XFA form has just taken into the form's data (#2013). Returns the
    /// other fields this changed, each with its value before (#2285).
    /// </summary>
    IReadOnlyList<PdfFieldLinkedChange> TakeValue(PdfDocument document, PdfField field, string? value);
}

/// <summary>
/// The one <see cref="IXfaForms"/> that all documents use. A program sets it at most once, at its start, with
/// <c>XfaForms.Enable</c> of Excise.Xfa. It is the exception that AD-007 names, and holds nothing about a document.
/// </summary>
internal static class XfaSupport
{
    internal static IXfaForms Current { get; set; } = new WithoutXfa();
}

/// <summary>For a program without Excise.Xfa: the fields of an XFA form can be read, and take no value.</summary>
internal sealed class WithoutXfa : IXfaForms
{
    private static readonly IReadOnlySet<string> NoNames = new HashSet<string>();

    public bool IsFilledThroughData(PdfDocument document) => false;

    public IReadOnlySet<string> MultilineFieldNames(PdfDocument document) => NoNames;

    public XfaFieldEditInfo? Describe(PdfDocument document, PdfField field) => null;

    public string? DisplayText(PdfDocument document, PdfField field) => null;

    public bool TrySetValue(PdfDocument document, PdfField field, string? value, bool held = false)
    {
        Refuse(document);
        return false;
    }

    public void EnsureValueWritable(PdfDocument document, string? value, string fieldName) => Refuse(document);

    public IReadOnlyList<PdfFieldLinkedChange> TakeValue(PdfDocument document, PdfField field, string? value)
    {
        Refuse(document);
        return [];
    }

    /// <summary>A value set in the field alone would leave the form's own data with the old one, unseen.</summary>
    private static void Refuse(PdfDocument document)
    {
        if (document.DetectXfaForm() != PdfXfaFormKind.None)
            throw new InvalidOperationException("This PDF has an XFA form. Refer to the package Excise.Xfa and call XfaForms.Enable() at the start of the program to fill it in.");
    }
}
