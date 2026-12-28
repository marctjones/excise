using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;
using static Excise.Core.Document.PdfAttachmentGraph;

namespace Excise.Core.Redaction;

/// <summary>
/// What a redaction does with the attachments it keeps (#1572, #1582): text
/// files have the term cut out, nested PDFs are redacted, a file listed under
/// a name holding the term is removed, and anything else is reported as not
/// checked. <see cref="KeptAttachmentRedactor"/> decides that for each file, and
/// this type applies it. Finding and removing attachments is
/// <see cref="PdfAttachmentGraph"/>'s job.
/// </summary>
internal static class AttachmentCarrierScrubber
{
    /// <summary>
    /// The redaction of attachments a caller chose to KEEP: text files have
    /// the terms cut out, nested PDFs are redacted with the same options, and
    /// anything else is reported as not checked.
    /// </summary>
    /// <param name="redactNested">Redacts one nested document for one term and
    /// returns its report.</param>
    /// <exception cref="AttachmentRedactionRefusedException">A nested PDF could
    /// not be redacted. Thrown before anything in <paramref name="document"/>
    /// is changed.</exception>
    internal static List<(Found File, AttachmentRedactionResult Result)> RedactKept(
        PdfDocument document,
        IReadOnlyList<string> terms,
        bool caseSensitive,
        bool wholeWord,
        SeparatorMatching separators,
        int depth,
        Func<PdfDocument, string, RedactionReport> redactNested)
    {
        var redactor = new KeptAttachmentRedactor(
            document, terms, caseSensitive, wholeWord, separators, depth, redactNested);
        var kept = Enumerate(document).SelectMany(f => Versions(document, f)).Select(redactor.Redact).ToList();

        // Every refusal has been raised by now, so nothing was half-applied.
        foreach (var file in kept)
        {
            if (file.NewContent is { } content)
                ReplacePayload(document, file.File.Payload!, content);
            if (file.Unlist)
                RemoveFromEmbeddedFilesTree(document, file.File.FileSpec!);
        }
        if (kept.Any(k => k.NewContent != null || k.Unlist))
            document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Attachments);

        var results = kept.ConvertAll(k => (k.File, k.Result));
        document.RedactionLedger.RecordCutAttachments(results);
        return results;
    }

    /// <summary>#2660: the file, then each other stream its file specification embeds, checked as a file of its own.</summary>
    private static IEnumerable<Found> Versions(PdfDocument document, Found file)
    {
        yield return file;
        if (file.FileSpec == null) yield break;
        foreach (var (label, stream) in EmbeddedStreams(document, file.FileSpec))
            if (!ReferenceEquals(stream, file.Payload))
                yield return new Found(file.Name, $"{file.Location}, {label}", file.FileSpec, stream);
    }

    /// <summary>
    /// Kept results whose file a later pass removed (the term-based
    /// embedded-files carrier scrub drops a file whose name or description
    /// holds the term) are re-labelled as removed.
    /// </summary>
    internal static List<AttachmentRedactionResult> Reconcile(
        PdfDocument document, List<(Found File, AttachmentRedactionResult Result)> kept)
    {
        if (kept.Count == 0) return new List<AttachmentRedactionResult>();

        var still = Enumerate(document);
        var specs = new HashSet<PdfDictionary>(
            still.Where(f => f.FileSpec != null).Select(f => f.FileSpec!), ReferenceEqualityComparer.Instance);
        var streams = new HashSet<PdfStream>(
            still.Where(f => f.Payload != null).Select(f => f.Payload!), ReferenceEqualityComparer.Instance);

        return kept.Select(k =>
        {
            var present = k.File.FileSpec != null
                ? specs.Contains(k.File.FileSpec)
                : k.File.Payload != null && streams.Contains(k.File.Payload);
            return present
                ? k.Result
                : k.Result with
                {
                    Disposition = AttachmentDisposition.Removed,
                    Detail = "removed by the embedded-files carrier scrub: its name, description or content held the term",
                };
        }).ToList();
    }

    private static void ReplacePayload(PdfDocument document, PdfStream payload, byte[] bytes)
    {
        payload.DecodedData = bytes;
        if (ResolveDict(document, payload.GetOptional("Params")) is { } parameters)
        {
            parameters.SetInt("Size", bytes.Length);
            // An MD5 of the ORIGINAL content confirms a guessed value; it has
            // to go with the content it describes.
            parameters.Remove("CheckSum");
        }
    }

    /// <summary>
    /// Drop <paramref name="fileSpec"/>'s entry from the <c>/EmbeddedFiles</c>
    /// name tree and strip its embedded data wherever else it is referenced.
    /// The tree is rewritten as one leaf (<see cref="PdfNameTree.Rewrite"/>), the
    /// same strategy as the attachments carrier in
    /// <c>PdfDocumentSanitizer.ScrubEmbeddedFiles</c>, so no old node and no
    /// <c>/Limits</c> that repeated the removed key survives (#1848).
    /// </summary>
    private static void RemoveFromEmbeddedFilesTree(PdfDocument document, PdfDictionary fileSpec)
    {
        var names = ResolveDict(document, document.Catalog.GetOptional("Names"));
        if (ResolveDict(document, names?.GetOptional("EmbeddedFiles")) is not { } root) return;

        var pairs = PdfNameTree.Enumerate(document, root).ToList();
        var kept = pairs.Where(p => !ReferenceEquals(document.Resolve(p.Value), fileSpec)).ToList();
        if (kept.Count != pairs.Count)
            PdfNameTree.Rewrite(document, root, kept);

        // #2655: another file specification can embed the same file.
        foreach (var spec in SpecsSharingAStream(document, fileSpec))
        {
            RemoveKey(spec, "EF", null);
            RemoveKey(spec, "RF", null);
            RemoveKey(spec, "Desc", null);
        }
        document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Attachments);
    }
}
