using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Xfa;

namespace Excise.Core.HiddenContent;

/// <summary>
/// An XFA form says every value and script a second time. A static one works
/// without it, as an ordinary form, so it goes as it does in a redaction. A
/// dynamic one is the form, so it stays, and that is said.
/// </summary>
internal sealed class HiddenContentXfaRemover(
    PdfDocument copy, HiddenContentReport before, IReadOnlySet<HiddenContentChoice> choices, List<CarrierResult> notRemoved)
{
    internal void Remove(bool isDynamic)
    {
        if (Entry(Entry(copy.Catalog, "AcroForm") as PdfDictionary, "XFA") == null)
            return;
        if (!before.Findings.Any(f => IsChosen(f) && (f.IsInXfa || f.Kind == HiddenContentKind.HiddenField)))
            return;
        if (isDynamic)
            notRemoved.Add(new CarrierResult("XFA form", false,
                "the document is a dynamic XFA form, which its hidden fields and scripts are part of, so they were left in place"));
        else
            copy.RemoveXfaForm();
    }

    private bool IsChosen(HiddenContentFinding finding) =>
        (HiddenContentChoices.For(finding) is { } choice && choices.Contains(choice))
        || (finding.Reason == HiddenItemReason.LayerOff
            && choices.Contains(finding.IsForPaper ? HiddenContentChoice.PrintOnlyLayers : HiddenContentChoice.HiddenLayers));

    private PdfObject? Entry(PdfDictionary? dictionary, string key) =>
        dictionary?.GetOptional(key) is { } value ? copy.Resolve(value) : null;
}
