using System.Linq;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;

namespace Excise.Redaction.CopyCheck;

/// <summary>Raster images that still overlap a redaction area.</summary>
internal static class RedactedCopyRasterAudit
{
    internal static void Run(RedactedCopySafetyWork work)
    {
        work.RemainingRasterOverlapCount = 0;
        var areas = work.Request.RedactionAreas;
        if (!work.Options.RunRasterRedactionAudit || areas.Count == 0)
        {
            work.RasterAuditStatus = RedactedContentVerificationStatus.NotChecked;
            return;
        }

        try
        {
            var document = work.Document;
            foreach (var area in areas)
            {
                if (area.PageNumber < 1 || area.PageNumber > document.PageCount)
                    continue;

                var page = document.GetPage(area.PageNumber);
                var contentArea = PdfCoordinateMapper
                    .ToContentPoints(page, area.PageArea)
                    .ToPdfRectangle()
                    .Normalize();
                work.RemainingRasterOverlapCount += CountRasterOverlaps(page, contentArea);
            }

            if (work.RemainingRasterOverlapCount > 0)
            {
                work.Warnings.Add(
                    MessageText.Format(Messages.RasterImageInvocationSStillOverlap, work.RemainingRasterOverlapCount));
                work.RasterAuditStatus = RedactedContentVerificationStatus.Warning;
                return;
            }

            work.RasterAuditStatus = RedactedContentVerificationStatus.Verified;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.RasterRedactionAudit,
                Messages.RasterRedactionAuditCouldNotBe);
            work.RasterAuditStatus = RedactedContentVerificationStatus.Warning;
        }
    }

    // The operators come from this fresh parse, so every one carries the stamp;
    // a missing one throws and the audit reports it could not be completed.
    private static int CountRasterOverlaps(PdfPage page, PdfRectangle redactionArea) =>
        page.GetContentStream().Operators.Count(op => op.Name switch
        {
            "Do" => op.GetName(0) is { Length: > 0 } name
                    && page.GetXObject(name) is PdfStream stream
                    && string.Equals(stream.ResolveName(page.Document, "Subtype"), "Image", StringComparison.Ordinal)
                    && op.GraphicsTransform!.Value.UnitSquareBounds().IntersectsWith(redactionArea),
            "BI" => op.BoundingBox!.Value.IntersectsWith(redactionArea),
            _ => false,
        });
}
