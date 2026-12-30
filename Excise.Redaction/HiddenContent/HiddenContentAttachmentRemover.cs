using Excise.Attachments;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects;

namespace Excise.Redaction.HiddenContent;

/// <summary>Removes attachments from a cleaned copy, or reports a portfolio.</summary>
internal static class HiddenContentAttachmentRemover
{
    internal static void RemoveIfChosen(
        PdfDocument copy, IReadOnlySet<HiddenContentChoice> choices, List<CarrierResult> notRemoved)
    {
        if (!choices.Contains(HiddenContentChoice.Attachments))
            return;
        if (copy.Catalog.GetOptional("Collection") != null)
            notRemoved.Add(new CarrierResult("attachments", false,
                Messages.TheDocumentIsAPortfolioWhose));
        else
            Remove(copy, notRemoved);
    }

    private static void Remove(PdfDocument copy, List<CarrierResult> notRemoved)
    {
        try
        {
            PdfAttachmentGraph.RemoveAll(copy);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            notRemoved.Add(new CarrierResult("attachments", false,
                Messages.SomePageOfTheDocumentIs));
        }
    }
}
