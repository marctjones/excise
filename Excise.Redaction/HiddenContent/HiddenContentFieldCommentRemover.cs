using Excise.Annotations;
using Excise.Core.Document;
using Excise.Forms;
using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Redaction.HiddenContent;

/// <summary>Removes chosen hidden form fields and comments.</summary>
internal sealed class HiddenContentFieldCommentRemover(
    PdfDocument copy, IReadOnlySet<HiddenContentChoice> choices, HiddenLayers layers)
{
    internal void Remove(CancellationToken cancellationToken)
    {
        var hidden = new HiddenFields(copy, layers);
        var found = hidden.InForm(cancellationToken).ToList();
        var pages = SafePages().ToList();
        foreach (var page in pages)
            found.AddRange(hidden.OnPage(page, page.GetAnnotations()));

        var gone = found.Where(IsChosen).SelectMany(f => f.Objects).ToHashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (gone.Count == 0)
            return;

        foreach (var field in copy.GetAcroForm()?.Fields.ToList() ?? [])
            if (gone.Contains(field.RawDictionary) || (field.WidgetDictionaries.Count > 0 && field.WidgetDictionaries.All(gone.Contains)))
                AcroFormAuthoring.RemoveField(copy, field);
        foreach (var page in pages)
            foreach (var annotation in page.GetAnnotations().Where(a => gone.Contains(a.RawDictionary)).ToList())
                copy.RemoveAnnotationThread(page.PageNumber, annotation);
    }

    /// <summary>What is in a layer goes with it.</summary>
    private bool IsChosen(HiddenContentFinding finding) =>
        (HiddenContentChoices.For(finding) is { } choice && choices.Contains(choice))
        || (finding.Reason == HiddenItemReason.LayerOff
            && choices.Contains(finding.IsForPaper ? HiddenContentChoice.PrintOnlyLayers : HiddenContentChoice.HiddenLayers));

    private IEnumerable<PdfPage> SafePages()
    {
        for (var number = 1; number <= copy.PageCount; number++)
        {
            PdfPage page;
            try { page = copy.GetPage(number); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { continue; } // Apply reports it
            yield return page;
        }
    }
}
