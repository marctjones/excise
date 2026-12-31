using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects.Encryption;
using Excise.Redaction.Removals;
using Excise.Xfa;

namespace Excise.Redaction.HiddenContent;

/// <summary>One chosen kind of hidden content: how many findings there were, and how many the cleaned copy still has.</summary>
internal readonly record struct HiddenContentRemoval(HiddenContentChoice Choice, int Found, int Left);

/// <summary>A copy without the hidden content that was chosen (#2688).</summary>
/// <param name="Bytes">The PDF to save.</param>
/// <param name="Removals">What was chosen and was there.</param>
/// <param name="StillThere">
/// What a second check of the copy found: everything that was not chosen, covered text, and what could not be
/// removed. An empty list does not mean the file is clean: text inside pictures is never checked.
/// </param>
/// <param name="NotRemoved">What the removal could not read, write or take apart, in the engine's words.</param>
/// <param name="SignaturesRemoved">How many certificate signatures the document had. The copy has none: they would not match it.</param>
internal sealed record CleanedCopy(
    byte[] Bytes, IReadOnlyList<HiddenContentRemoval> Removals, HiddenContentReport StillThere,
    IReadOnlyList<CarrierResult> NotRemoved, int SignaturesRemoved);

/// <summary>
/// Removes hidden content that <see cref="HiddenContentScanner"/> lists (#2688), from a copy. What Apply
/// Redactions already takes out whole is taken out by the same code: layers, scripts, attachments, details.
/// </summary>
internal static class HiddenContentCleaner
{
    /// <summary>Removes every finding of the kinds in <paramref name="choices"/>. Run it on a background thread.</summary>
    /// <param name="document">
    /// The document as <see cref="PdfDocument.SaveToBytes()"/> writes it, not encrypted. The open document is not
    /// needed, and so cannot be changed.
    /// </param>
    /// <param name="encryption">For the copy: <see cref="PdfDocument.GetReEncryptionOptions"/> of an encrypted document.</param>
    /// <param name="drawPage">As for <see cref="HiddenContentScanner.Scan"/>. Only <see cref="HiddenContentChoice.ScanTextOnBlank"/> needs it.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static CleanedCopy Clean(
        byte[] document, IReadOnlySet<HiddenContentChoice> choices, PdfEncryptionOptions? encryption = null,
        IProgress<HiddenContentProgress>? progress = null, CancellationToken cancellationToken = default, DrawPage? drawPage = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(choices);

        if (!choices.Contains(HiddenContentChoice.ScanTextOnBlank))
            drawPage = null; // drawing takes time
        var before = Check(document, new Part(progress, 0), cancellationToken, drawPage);

        using var copy = PdfDocument.Open(document);
        var notRemoved = new List<CarrierResult>();
        // First, or the details below would take a certification out without a count.
        var signaturesRemoved = Excise.Redaction.Removals.VoidedSignatures.Remove(copy, keepsBoxes: true, notRemoved);
        new Cleaning(copy, before, choices, notRemoved, drawPage).Run(new Part(progress, 1), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = copy.SaveToBytes();

        // The saved bytes are checked, not the copy in memory.
        var after = Check(bytes, new Part(progress, 2), cancellationToken, drawPage);
        var found = Counts(before);
        var left = Counts(after);
        return new CleanedCopy(
            encryption == null ? bytes : copy.SaveToBytes(encryption),
            [.. found.Where(f => choices.Contains(f.Key)).OrderBy(f => f.Key)
                .Select(f => new HiddenContentRemoval(f.Key, f.Value, left.GetValueOrDefault(f.Key)))],
            after, notRemoved, signaturesRemoved);
    }

    /// <summary>
    /// What is hidden in a document saved as <paramref name="bytes"/>, not encrypted; the fields that a dynamic XFA
    /// form hides are included. Run it on a background thread.
    /// </summary>
    public static HiddenContentReport Check(
        byte[] bytes, IProgress<HiddenContentProgress>? progress = null, CancellationToken cancellationToken = default, DrawPage? drawPage = null)
    {
        using var document = PdfDocument.Open(bytes);
        // The fields a dynamic form hides are known only once it is laid out.
        if (document.DetectXfaForm() == PdfXfaFormKind.Dynamic)
            document.ApplyXfaLayout(cancellationToken: cancellationToken);
        return HiddenContentScanner.Scan(document, progress, cancellationToken, drawPage);
    }

    private static Dictionary<HiddenContentChoice, int> Counts(HiddenContentReport report) =>
        report.Findings.Select(HiddenContentChoices.For).OfType<HiddenContentChoice>().CountBy(c => c).ToDictionary();

    /// <summary>One of the three times that every page is gone through.</summary>
    private sealed class Part(IProgress<HiddenContentProgress>? whole, int number) : IProgress<HiddenContentProgress>
    {
        public void Report(HiddenContentProgress value) =>
            whole?.Report(new(number * value.PageCount + value.PagesDone, 3 * value.PageCount));
    }

    /// <summary>Orders the hidden-content removal steps. Each step has its own owner.</summary>
    private sealed class Cleaning(
        PdfDocument copy, HiddenContentReport before, IReadOnlySet<HiddenContentChoice> choices, List<CarrierResult> notRemoved,
        DrawPage? drawPage)
    {
        private readonly HiddenLayers _layers = new(copy);

        public void Run(Part progress, CancellationToken cancellationToken)
        {
            // Content first: it goes by where the operators stand in the streams, which every other step can move.
            var contentChanged = new HiddenContentPageContentRemover(copy, choices, notRemoved, _layers, drawPage)
                .Remove(progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            new HiddenContentFieldCommentRemover(copy, choices, _layers).Remove(cancellationToken);

            var isDynamic = copy.DetectXfaForm() == PdfXfaFormKind.Dynamic;
            new HiddenContentXfaRemover(copy, before, choices, notRemoved).Remove(isDynamic);
            HiddenContentAttachmentRemover.RemoveIfChosen(copy, choices, notRemoved);

            var options = new RedactionOptions
            {
                RemoveScripts = choices.Contains(HiddenContentChoice.Scripts),
                RemoveExternalActions = false,
                RemoveHiddenLayerContent = choices.Contains(HiddenContentChoice.HiddenLayers) || choices.Contains(HiddenContentChoice.PrintOnlyLayers),
                RemoveHiddenAnnotationAppearances = false,
                StripDocumentMetadata = choices.Contains(HiddenContentChoice.DocumentDetails),
                // Both can hold the page as it was. The layout of a dynamic form keeps its own notes there.
                RemovePieceInfo = contentChanged && !isDynamic,
                RemoveThumbnails = contentChanged,
                KeepAttachments = !choices.Contains(HiddenContentChoice.Attachments),
            };
            RedactionFeatureStripper.ApplyMetadataStrip(copy, options, HiddenContentScanner.PlaceholderTitle);
            var keeper = new HiddenContentLayerKeeper(copy, choices, _layers);
            var layersToKeep = options.RemoveHiddenLayerContent ? keeper.LayersToKeep() : null;
            RedactionFeatureStripper.Apply(copy, options, notRemoved, keeper.IsChosenLayer, layersToKeep);
            if (layersToKeep == null)
                return;

            keeper.BlankUnreachableNames(layersToKeep);
        }
    }
}
