using Excise.Core.Document;
using Excise.Core.Redaction;

namespace Excise.Core.HiddenContent;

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
                "the document is a portfolio, whose attachments are its content, so they were left in place"));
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
                "some page of the document is damaged, so attachments may have been left in place"));
        }
    }
}
