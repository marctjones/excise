using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;

namespace Excise.Core.HiddenContent;

/// <summary>
/// Removes chosen hidden page and form content. Runs first, because it goes
/// by where the operators stand in the streams, which every other step can move.
/// </summary>
internal sealed class HiddenContentPageContentRemover(
    PdfDocument copy, IReadOnlySet<HiddenContentChoice> choices, List<CarrierResult> notRemoved, HiddenLayers layers)
{
    internal bool Remove(IProgress<HiddenContentProgress> progress, CancellationToken cancellationToken)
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
                PageContentWalk.Run(page, page.GetAnnotations(), layers, fonts, cancellationToken, marks);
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
}
