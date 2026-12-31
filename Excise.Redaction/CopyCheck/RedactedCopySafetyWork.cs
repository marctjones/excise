using System.Collections.Generic;
using Excise.Attachments;
using Excise.Core.Document;
using Excise.Redaction.Matching;

namespace Excise.Redaction.CopyCheck;

/// <summary>
/// Mutable state of one <see cref="RedactedCopySafetyPolicy.Evaluate"/> pass.
/// Each safety stage reads and writes this; the policy only orders the stages.
/// </summary>
internal sealed class RedactedCopySafetyWork
{
    internal required PdfDocument Document { get; init; }
    internal required RedactedCopySafetyRequest Request { get; init; }
    internal List<string> Warnings { get; } = [];
    internal List<RedactedCopySafetyFailureStage> FailedStages { get; } = [];

    internal RedactedCopySafetyOptions Options => Request.Options;
    internal RedactionOptions Redaction => Request.Redaction;

    /// <summary>The redaction's rules in any case, which every scrub and check of the copy uses.</summary>
    internal Excise.Content.Text.MatchRules TermRules => Redaction.Rules.InAnyCase();

    internal int UnresolvedRedactMarks { get; set; }
    internal string[] CapturedTerms { get; set; } = [];
    internal string[] RequestedTerms { get; set; } = [];
    internal string[] Terms { get; set; } = [];
    internal string[] ReviewedTerms { get; set; } = [];
    internal string[] AllTerms { get; set; } = [];
    internal (string[] Terms, Excise.Content.Text.MatchRules Rules)[] TermGroups { get; set; } = [];

    internal List<(Excise.Attachments.PdfAttachmentGraph.Found File, AttachmentRedactionResult Result)>? KeptAttachments { get; set; }
    internal List<RedactedFeatureRemoval> ProfileRemovals { get; set; } = [];
    internal int InfoFieldsBefore { get; set; }
    internal bool HadXmpMetadata { get; set; }
    internal bool MetadataScrubbed { get; set; }
    internal bool AttachmentsScrubbed { get; set; }
    internal bool PdfAIdentificationPreserved { get; set; }
    internal List<AttachmentRedactionResult> RemovedAttachments { get; } = [];
    internal IReadOnlyList<AttachmentRedactionResult> AttachmentResults { get; set; } = [];

    internal Dictionary<int, string[]> PageTexts { get; } = [];
    internal RedactedContentVerificationStatus ContentStatus { get; set; }
    internal int CheckedTermCount { get; set; }
    internal int RemainingTermCount { get; set; }
    internal int SkippedShortTermCount { get; set; }
    internal IReadOnlyList<ReviewedTermOutcome> Reviewed { get; set; } = [];
    internal RedactedContentVerificationStatus HiddenTextStatus { get; set; }
    internal int HiddenTextFindingCount { get; set; }
    internal RedactedContentVerificationStatus RasterAuditStatus { get; set; }
    internal int RemainingRasterOverlapCount { get; set; }

    internal void AddFailure(RedactedCopySafetyFailureStage stage, string warning)
    {
        Warnings.Add(warning);
        if (!FailedStages.Contains(stage))
            FailedStages.Add(stage);
    }

    internal RedactedCopySafetyReport ToReport() => new()
    {
        RedactionAreaCount = Request.RedactionAreas.Count,
        SkippedRedactionAreaCount = Request.SkippedRedactionAreaCount,
        RequestedTermCount = AllTerms.Length,
        ReviewedTerms = Reviewed,
        CheckedTermCount = CheckedTermCount,
        RemainingTermCount = RemainingTermCount,
        SkippedShortTermCount = SkippedShortTermCount,
        ContentVerificationStatus = ContentStatus,
        MetadataScrubbed = MetadataScrubbed,
        InfoFieldsScrubbed = MetadataScrubbed ? InfoFieldsBefore : 0,
        HadXmpMetadata = HadXmpMetadata,
        AttachmentsScrubbed = AttachmentsScrubbed,
        EmbeddedFileCountBefore = RemovedAttachments.Count,
        HiddenTextAuditStatus = HiddenTextStatus,
        HiddenTextFindingCount = HiddenTextFindingCount,
        RasterRedactionAuditStatus = RasterAuditStatus,
        RemainingRasterOverlapCount = RemainingRasterOverlapCount,
        FailedStages = FailedStages,
        Warnings = Request.Reviewed == null ? Warnings : Warnings.Distinct().ToList(),
        UnresolvedRedactAnnotationCount = UnresolvedRedactMarks,
        PdfAIdentificationPreserved = PdfAIdentificationPreserved,
        Attachments = AttachmentResults,
        XfaRemovals = Document.RedactionLedger.XfaRemovals.ToList(),
        Profile = Redaction.Profile,
        ProfileRemovals = ProfileRemovals,
        AccessibilityAndInteractivityRemoved = Redaction.DestroysAccessibility,
    };
}
