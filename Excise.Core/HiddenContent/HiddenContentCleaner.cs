using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Xfa;

namespace Excise.Core.HiddenContent;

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
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static CleanedCopy Clean(
        byte[] document, IReadOnlySet<HiddenContentChoice> choices, PdfEncryptionOptions? encryption = null,
        IProgress<HiddenContentProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(choices);

        var before = Check(document, new Part(progress, 0), cancellationToken);

        using var copy = PdfDocument.Open(document);
        var notRemoved = new List<CarrierResult>();
        // First, or the details below would take a certification out without a count.
        var signaturesRemoved = Signatures.VoidedSignatures.Remove(copy, keepsBoxes: true, notRemoved);
        new Cleaning(copy, before, choices, notRemoved).Run(new Part(progress, 1), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = copy.SaveToBytes();

        // The saved bytes are checked, not the copy in memory.
        var after = Check(bytes, new Part(progress, 2), cancellationToken);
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
        byte[] bytes, IProgress<HiddenContentProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var document = PdfDocument.Open(bytes);
        // The fields a dynamic form hides are known only once it is laid out.
        if (document.DetectXfaForm() == PdfXfaFormKind.Dynamic)
            document.ApplyXfaLayout(cancellationToken: cancellationToken);
        return HiddenContentScanner.Scan(document, progress, cancellationToken);
    }

    private static Dictionary<HiddenContentChoice, int> Counts(HiddenContentReport report) =>
        report.Findings.Select(HiddenContentChoices.For).OfType<HiddenContentChoice>().CountBy(c => c).ToDictionary();

    /// <summary>One of the three times that every page is gone through.</summary>
    private sealed class Part(IProgress<HiddenContentProgress>? whole, int number) : IProgress<HiddenContentProgress>
    {
        public void Report(HiddenContentProgress value) =>
            whole?.Report(new(number * value.PageCount + value.PagesDone, 3 * value.PageCount));
    }

    private sealed class Cleaning(
        PdfDocument copy, HiddenContentReport before, IReadOnlySet<HiddenContentChoice> choices, List<CarrierResult> notRemoved)
    {
        private readonly HiddenLayers _layers = new(copy);

        public void Run(Part progress, CancellationToken cancellationToken)
        {
            // Content first: it goes by where the operators stand in the streams, which every other step can move.
            var contentChanged = RemoveContent(progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            RemoveFieldsAndComments(cancellationToken);

            var isDynamic = copy.DetectXfaForm() == PdfXfaFormKind.Dynamic;
            RemoveXfa(isDynamic);
            if (choices.Contains(HiddenContentChoice.Attachments))
            {
                if (copy.Catalog.GetOptional("Collection") != null)
                    notRemoved.Add(new CarrierResult("attachments", false,
                        "the document is a portfolio, whose attachments are its content, so they were left in place"));
                else
                    RemoveAttachments();
            }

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
            var layersToKeep = options.RemoveHiddenLayerContent ? LayersToKeep() : null;
            RedactionFeatureStripper.Apply(copy, options, notRemoved, IsChosenLayer, layersToKeep);
            if (layersToKeep == null)
                return;

            // The /Properties of a page can still name a layer that was removed, which keeps it in the file.
            // It stays, since content that could not be read may be on it, but without its name.
            var defined = Layers().Select(copy.Resolve).ToHashSet(ReferenceEqualityComparer.Instance);
            foreach (var layer in RedactionFeatureStripper.ReachableDictionaries(copy))
                if (layer.GetNameOrNull("Type") == "OCG" && !layersToKeep.Contains(layer) && !defined.Contains(layer))
                    layer["Name"] = new PdfString("");
        }

        private void RemoveAttachments()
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

        private IEnumerable<PdfObject> Layers() =>
            Entry(copy.Catalog, "OCProperties") is PdfDictionary properties && Entry(properties, "OCGs") is PdfArray groups ? groups : [];

        /// <summary>
        /// The layers that are not chosen, and those that decide whether other content shows (§8.11.2.2): with
        /// "not this layer" gone from the file, what it shows would vanish.
        /// </summary>
        private HashSet<PdfDictionary> LayersToKeep()
        {
            var keep = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            var entries = Layers().Concat(RedactionFeatureStripper.ReachableDictionaries(copy)
                .SelectMany(d => d.Values).Where(v => copy.Resolve(v) is PdfDictionary d && d.GetNameOrNull("Type") == "OCMD"));
            foreach (var entry in entries.ToList())
                if (!IsChosenLayer(entry) && copy.Resolve(entry) is PdfDictionary layer)
                    keep.UnionWith(_layers.Groups(layer));
            return keep;
        }

        private bool IsChosenLayer(PdfObject entry) => _layers.Find(entry) is { } layer
            && choices.Contains(layer.Prints ? HiddenContentChoice.PrintOnlyLayers : HiddenContentChoice.HiddenLayers);

        // ── Page content ──────────────────────────────────────────────────

        private bool RemoveContent(Part progress, CancellationToken cancellationToken)
        {
            var kinds = HiddenContentChoices.ContentKinds(choices);
            if (kinds.Count == 0)
                return false;

            var marks = new ContentMarks(kinds);
            var fonts = new ContentStreamWalker.FontCache();
            var changed = false;
            for (var number = 1; number <= copy.PageCount; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var page = copy.GetPage(number);
                    PageContentWalk.Run(page, page.GetAnnotations(), _layers, fonts, cancellationToken, marks);
                    if (marks.KeptSomeText)
                        notRemoved.Add(new CarrierResult($"page {number}", false,
                            "some of its hidden text shapes or covers what else it shows, so that text was left in place"));
                    var own = marks.TakePage();
                    if (own.ChangesAnything)
                        changed |= Rewrite(page, own);
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                {
                    marks.TakePage();
                    marks.SawEveryForm = false;
                    notRemoved.Add(new CarrierResult($"page {number}", false,
                        "its content could not be read or written back, so nothing was taken out of it"));
                }
                progress.Report(new HiddenContentProgress(number, copy.PageCount));
            }

            var forms = marks.Forms.Where(f => f.Value.ChangesAnything).ToList();
            if (forms.Count == 0)
                return changed;
            var elsewhere = marks.SawEveryForm ? FormsDrawnElsewhere() : null;
            foreach (var (form, own) in forms)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = $"form XObject {form.ObjectNumber ?? 0} {form.GenerationNumber ?? 0} R";
                if (elsewhere?.Contains(form) != false)
                    notRemoved.Add(new CarrierResult(name, false,
                        "it may show in another place, so its hidden content was left in place"));
                else
                    changed |= Rewrite(form, name, own);
            }
            return changed;
        }

        private bool Rewrite(PdfPage page, StreamMarks marks)
        {
            var name = $"page {page.PageNumber}";
            var content = page.GetContentStream(trackSourceSpans: true);
            var properties = MarkedContentCarrierScrubber.PagePropertyLists(page);
            if (Apply(content, marks, properties, name, out var emptied) is not { } kept)
                return false;

            // The tags of a paragraph can say its text again.
            var ids = emptied.Select(span => MarkedContentCarrierScrubber.PropertyList(span, copy, properties)?.GetOptional("MCID"))
                .Select(id => id == null ? null : copy.Resolve(id) as PdfInteger).OfType<PdfInteger>().Select(id => (int)id.Value).ToHashSet();
            StructureTreeRedactionScrubber.ScrubContent(page, ids);
            page.SetContentStream(kept);
            return true;
        }

        private bool Rewrite(PdfStream form, string name, StreamMarks marks)
        {
            try
            {
                var content = new ContentStreamParser(form.DecodedData) { TrackSourceSpans = true }.Parse();
                var resources = copy.Resolve(form.GetOptional("Resources") ?? PdfNull.Instance) as PdfDictionary;
                var properties = copy.Resolve(resources?.GetOptional("Properties") ?? PdfNull.Instance) as PdfDictionary;
                if (Apply(content, marks, properties, name, out _) is not { } kept)
                    return false;
                form.DecodedData = new ContentStreamWriter().Write(kept, content.SourceBytes!);
                return true;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                notRemoved.Add(new CarrierResult(name, false, "its content could not be written back, so nothing was taken out of it"));
                return false;
            }
        }

        private ContentStream? Apply(
            ContentStream content, StreamMarks marks, PdfDictionary? properties, string name, out HashSet<ContentOperator> emptied)
        {
            emptied = [];
            if (marks.Apply(content.Operators) is not { } applied)
            {
                notRemoved.Add(new CarrierResult(name, false, "its content was not read the same way twice, so nothing was taken out of it"));
                return null;
            }
            emptied = applied.Emptied;
            if (marks.IsIncomplete)
                notRemoved.Add(new CarrierResult(name, false, "some of its hidden text could not be taken out of the text around it"));
            MarkedContentCarrierScrubber.Scrub(content.Operators, emptied, [], copy, out var shared, properties);
            foreach (var list in shared)
                notRemoved.Add(new CarrierResult($"{name}, property list {list}", false,
                    "it describes removed text and is also used by content that stays"));
            return new ContentStream(applied.Operators)
            {
                SourceBytes = content.SourceBytes,
                SourceArrayBoundaries = content.SourceArrayBoundaries,
            };
        }

        /// <summary>
        /// The forms that something other than a page's content draws, where the walk does not look: the appearance
        /// of an annotation, a pattern, a glyph of a Type 3 font, a soft mask.
        /// </summary>
        private HashSet<PdfStream> FormsDrawnElsewhere()
        {
            var forms = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<PdfObject?>();
            foreach (var dictionary in RedactionFeatureStripper.ReachableDictionaries(copy))
            {
                foreach (var states in (PdfObject?[])[Entry(dictionary, "AP"), Entry(dictionary, "CharProcs")])
                    foreach (var value in (states as PdfDictionary)?.Values ?? [])
                        // An appearance is a stream, or one for each state.
                        if (copy.Resolve(value) is PdfDictionary inner)
                            foreach (var one in inner is PdfStream ? [inner] : inner.Values)
                                pending.Push(one);
                if (Entry(dictionary, "SMask") is PdfDictionary mask and not PdfStream)
                    pending.Push(mask.GetOptional("G"));
                if (dictionary is PdfStream && dictionary.ContainsKey("PatternType"))
                    pending.Push(dictionary);
                // §9.6.4: Type 3 glyphs draw from their font's resources.
                if (dictionary.ContainsKey("CharProcs"))
                    AddForms(dictionary);
            }

            while (pending.TryPop(out var item))
                if (copy.Resolve(item ?? PdfNull.Instance) is PdfStream stream && forms.Add(stream))
                    AddForms(stream);
            return forms;

            void AddForms(PdfDictionary owner)
            {
                foreach (var form in (Entry(Entry(owner, "Resources") as PdfDictionary, "XObject") as PdfDictionary)?.Values ?? [])
                    pending.Push(form);
            }
        }

        private PdfObject? Entry(PdfDictionary? dictionary, string key) =>
            dictionary?.GetOptional(key) is { } value ? copy.Resolve(value) : null;

        // ── Fields and comments ───────────────────────────────────────────

        private void RemoveFieldsAndComments(CancellationToken cancellationToken)
        {
            var hidden = new HiddenFields(copy, _layers);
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

        /// <summary>
        /// An XFA form says every value and script a second time. A static one works without it, as an ordinary
        /// form, so it goes as it does in a redaction. A dynamic one is the form, so it stays, and that is said.
        /// </summary>
        private void RemoveXfa(bool isDynamic)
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
    }
}
