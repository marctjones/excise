using Excise.Core.Document;
using Excise.Objects;

namespace Excise.Redaction.Removals;

/// <summary>
/// Pages the page tree cannot give. Every profile pass walks <c>SafePages</c>,
/// which skips one of those, so none of them reached it.
/// </summary>
internal static class RedactionUnreachablePages
{
    internal static void Refuse(PdfDocument document, ICollection<CarrierResult> refusals)
    {
        for (var i = 1; i <= document.PageCount; i++)
        {
            try { document.GetPage(i); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                refusals.Add(new CarrierResult($"page {i}", false,
                    "it could not be read from the page tree, so the output-profile removals did not reach it"));
            }
        }
    }
}
