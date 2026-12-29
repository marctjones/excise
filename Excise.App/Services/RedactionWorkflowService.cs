using Excise.App.Models;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Encryption;
using Excise.Core.Text;
using Excise.Core.Redaction;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>
/// Owns the desktop redaction transaction boundary. It delegates glyph
/// removal to <see cref="RedactionService"/> and carrier verification to the
/// shared <see cref="RedactedCopySafetyPolicy"/>; it never implements either.
/// </summary>
internal sealed class RedactionWorkflowService
{
    private readonly RedactionService _redactionService;
    private readonly ILogger<RedactionWorkflowService> _logger;

    public RedactionWorkflowService(
        RedactionService redactionService,
        ILogger<RedactionWorkflowService> logger)
    {
        _redactionService = redactionService ?? throw new ArgumentNullException(nameof(redactionService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public RedactionMarkResult CaptureMark(RedactionMarkRequest request)
    {
        var previewText = string.Empty;
        if (request.Document is { } document)
        {
            try
            {
                // #1490: the page comes from the rectangle itself. The request
                // used to carry the viewer's CurrentPageIndex separately; when
                // the user had navigated since drawing, the mapper threw on the
                // page mismatch and the preview was silently empty for an area
                // that Apply (which uses PageArea.PageNumber) still redacts.
                var page = document.GetPage(request.PageArea.PageNumber);
                // #2562: filling in a form field does not clear the page's cached text.
                page.InvalidateTextExtractionCache();
                var area = PdfCoordinateMapper.ToContentPoints(page, request.PageArea).ToPdfRectangle();
                // #1834: this text is the carrier-scrub term list, so it takes
                // the letters RedactionService.RedactArea removes (AnyOverlap)
                // in the viewer selection's reading order and word spacing.
                previewText = TextSelectionEngine.JoinText(
                    TextSelectionEngine.SelectInRectangle(page.Letters, area, GlyphRemovalStrategy.AnyOverlap));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Could not extract redaction preview text for {PageArea}", request.PageArea);
            }
        }

        return new RedactionMarkResult(request.PageArea, previewText);
    }

    public RedactionApplicationResult ApplyToDocument(RedactionApplicationRequest request) =>
        Apply(request, savedFileIsChecked: false).Result;

    private (RedactionApplicationResult Result, RedactedCopySafetyRequest Safety) Apply(
        RedactionApplicationRequest request, bool savedFileIsChecked)
    {
        ArgumentNullException.ThrowIfNull(request.Document);
        ArgumentNullException.ThrowIfNull(request.Redactions);
        ArgumentNullException.ThrowIfNull(request.TypewriterOperations);

        var skippedCount = 0;
        var marks = new List<RedactionServiceMark>();
        var areas = new List<RedactedCopySafetyArea>();
        var matches = new List<RedactionAreaTransaction>();
        foreach (var redaction in request.Redactions)
        {
            if (redaction.PageNumber < 1 || redaction.PageNumber > request.Document.PageCount)
            {
                _logger.LogWarning(
                    "Skipping redaction for invalid page {Page}. Document has {PageCount} pages.",
                    redaction.PageNumber,
                    request.Document.PageCount);
                skippedCount++;
                continue;
            }

            if (redaction.Match != null)
            {
                matches.Add(redaction);
                continue;
            }

            areas.Add(ToSafetyArea(redaction));
            marks.Add(new RedactionServiceMark(
                request.Document.Pages[redaction.PageNumber - 1],
                redaction.PageArea,
                redaction.FromTextSelection));
        }

        // #2569: search matches go by term. An area is only a place on the page, so where closing a gap moves the
        // rest of the line, the areas go first, and a match that one of them cuts into goes whole with it.
        var searched = matches.Count > 0
            ? SearchedTermRedaction.Find(request.Document, matches, request.Redaction)
            : null;
        var areasFirst = request.Redaction.CloseWidth;
        if (!areasFirst)
            searched?.Redact(areasRedacted: []);
        else if (searched != null)
            marks.AddRange(searched.MarkedUnder(marks.ConvertAll(m => m.Area))
                .Select(box => new RedactionServiceMark(request.Document.Pages[box.PageNumber - 1], box, true)).ToList());
        // One engine batch: every mark, then one font edit for all of them (#2066).
        _redactionService.RedactMarks(request.Document, marks, request.Redaction);
        if (areasFirst)
            searched?.Redact(marks.ConvertAll(m => m.Area));

        searched?.BeforeTypedText(request.TypewriterOperations);
        var appliedTypewriterOperations = PdfTypewriterTextApplier.Apply(
            request.Document,
            request.TypewriterOperations);
        searched?.AfterTypedText();
        var safetyRequest = RedactedCopySafetyRequest.ForAreas(areas, request.Redaction, skippedCount) with
        {
            SourceLoadWarnings = request.SourceLoadWarnings,
            Reviewed = searched?.Reviewed,
            SavedFileIsChecked = savedFileIsChecked,
        };
        var safetyReport = RedactedCopySafetyPolicy.Evaluate(request.Document, safetyRequest);
        if (searched != null)
            safetyReport = searched.Complete(safetyReport, request.PagesGoingOut);

        foreach (var failedStage in safetyReport.FailedStages)
        {
            _logger.LogWarning(
                "Redacted-copy safety stage {SafetyStage} could not complete",
                failedStage);
        }

        return (new RedactionApplicationResult(
            request.Redactions.Count - skippedCount,
            skippedCount,
            appliedTypewriterOperations.Count,
            safetyReport), safetyRequest);
    }

    /// <summary>
    /// A private copy of the open document as edited (#2561), for printing and for new files: opened
    /// from its saved bytes, marks applied, typed text drawn. Unencrypted: the caller takes the
    /// password, permissions and other protection from the open document. The caller disposes it.
    /// </summary>
    /// <param name="sourceLoadWarnings">The open document's own: the copy re-reads as undamaged (#2276).</param>
    /// <param name="pagesGoingOut">The 0-based pages the new file takes from the copy; null for all.</param>
    public (PdfDocument Copy, RedactedCopySafetyReport? Report) PrepareCopy(
        byte[] documentBytes,
        IReadOnlyList<RedactionAreaTransaction> marks,
        IReadOnlyList<PdfTypewriterTextOperation> typedText,
        RedactionOptions redaction,
        IReadOnlyList<string>? sourceLoadWarnings,
        IReadOnlyCollection<int>? pagesGoingOut = null)
    {
        var copy = PdfDocument.Open(documentBytes);
        try
        {
            if (marks.Count == 0)
            {
                if (typedText.Count > 0)
                    PdfTypewriterTextApplier.Apply(copy, typedText);
                return (copy, null);
            }

            // Draws the typed text too.
            var application = ApplyToDocument(
                new RedactionApplicationRequest(copy, marks, typedText, redaction, sourceLoadWarnings, pagesGoingOut));
            _logger.LogInformation(
                "Prepared copy: applied {Applied} pending redaction(s), skipped {Skipped}, drew {Typed} text box(es)",
                application.AppliedRedactionCount,
                application.SkippedRedactionCount,
                application.AppliedTypewriterOperationCount);
            return (copy, application.SafetyReport);
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    public RedactedCopyResult CreateRedactedCopy(RedactedCopyRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputPath);
        var (application, safety) = Apply(request.Application, savedFileIsChecked: true);
        request.Application.Document.Save(request.OutputPath, request.EncryptionOptions);
        var left = RedactedCopyWholeFileCheck.OfSavedFile(request.OutputPath, request.EncryptionOptions?.UserPassword, safety);
        if (left.Count > 0)
            application = application with
            {
                SafetyReport = application.SafetyReport with { Warnings = [.. application.SafetyReport.Warnings, .. left] },
            };
        _logger.LogInformation(
            "Saved redacted copy with {AppliedCount} applied and {SkippedCount} skipped areas to {OutputPath}",
            application.AppliedRedactionCount,
            application.SkippedRedactionCount,
            request.OutputPath);
        return new RedactedCopyResult(request.OutputPath, application);
    }

    private static RedactedCopySafetyArea ToSafetyArea(RedactionAreaTransaction redaction) =>
        new(redaction.PageNumber, redaction.PageArea, redaction.PreviewText);
}

/// <summary>
/// A mark to capture. <paramref name="Document"/> is the open document, not its file (#2562):
/// unsaved page and form changes, and a password, make the two differ. The page is <see cref="PdfPageRect.PageNumber"/> of
/// <paramref name="PageArea"/>; there is deliberately no separate page index, so
/// the preview cannot read a different page than the one Apply redacts (#1490).
/// </summary>
internal readonly record struct RedactionMarkRequest(
    PdfDocument? Document,
    PdfPageRect PageArea);

internal sealed record RedactionMarkResult(PdfPageRect PageArea, string PreviewText);

/// <param name="FromTextSelection">The mark is a text selection, so its runs are words (#1905).</param>
/// <param name="Match">The search match the mark stands for (#2569): applied by its term, not its rectangle.</param>
internal sealed record RedactionAreaTransaction(
    int PageNumber,
    PdfPageRect PageArea,
    string PreviewText,
    bool FromTextSelection = false,
    SearchMark? Match = null)
{
    public static RedactionAreaTransaction FromPending(PendingRedaction pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        // Page 0: the marked page was deleted. Apply skips such a mark and says so.
        return new(pending.IsOnRemovedPage ? 0 : pending.PageNumber, pending.PageArea, pending.PreviewText,
            pending.FromTextSelection, pending.Match);
    }
}

/// <param name="SourceLoadWarnings">
/// The load warnings of the document the user opened when <paramref name="Document"/> is a
/// copy re-read from its saved bytes, which has none of its own (#2276). Null: read
/// <paramref name="Document"/>'s own.
/// </param>
/// <param name="PagesGoingOut">The 0-based pages the result is for, when not all: a match left on another page is not reported.</param>
internal sealed record RedactionApplicationRequest(
    PdfDocument Document,
    IReadOnlyList<RedactionAreaTransaction> Redactions,
    IReadOnlyList<PdfTypewriterTextOperation> TypewriterOperations,
    RedactionOptions Redaction,
    IReadOnlyList<string>? SourceLoadWarnings = null,
    IReadOnlyCollection<int>? PagesGoingOut = null)
{
    public static RedactionApplicationRequest Capture(
        PdfDocument document,
        IEnumerable<PendingRedaction> pendingRedactions,
        IEnumerable<PdfTypewriterTextOperation> typewriterOperations,
        RedactionOptions redaction,
        IReadOnlyList<string>? sourceLoadWarnings = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pendingRedactions);
        ArgumentNullException.ThrowIfNull(typewriterOperations);
        ArgumentNullException.ThrowIfNull(redaction);
        return new(
            document,
            pendingRedactions.Select(RedactionAreaTransaction.FromPending).ToArray(),
            typewriterOperations.ToArray(),
            redaction,
            sourceLoadWarnings);
    }
}

internal sealed record RedactionApplicationResult(
    int AppliedRedactionCount,
    int SkippedRedactionCount,
    int AppliedTypewriterOperationCount,
    RedactedCopySafetyReport SafetyReport);

internal sealed record RedactedCopyRequest(
    RedactionApplicationRequest Application,
    string OutputPath,
    PdfEncryptionOptions? EncryptionOptions)
{
    public static RedactedCopyRequest Capture(
        PdfDocument document,
        IEnumerable<PendingRedaction> pendingRedactions,
        IEnumerable<PdfTypewriterTextOperation> typewriterOperations,
        string outputPath,
        PdfEncryptionOptions? encryptionOptions,
        RedactionOptions redaction,
        IReadOnlyList<string>? sourceLoadWarnings = null) =>
        new(
            RedactionApplicationRequest.Capture(
                document,
                pendingRedactions,
                typewriterOperations,
                redaction,
                sourceLoadWarnings),
            outputPath,
            encryptionOptions);
}

internal sealed record RedactedCopyResult(
    string OutputPath,
    RedactionApplicationResult Application);
