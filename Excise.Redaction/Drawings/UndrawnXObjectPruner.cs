using Excise.Content;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;
using Excise.Redaction.Carriers;

namespace Excise.Redaction.Drawings;

/// <summary>
/// Frees XObjects that no remaining content stream draws (#1868, #1872, #1873, #1893).
/// </summary>
internal sealed class UndrawnXObjectPruner
{
    /// <summary>
    /// Free every XObject filed in a <c>/Resources /XObject</c> that no content
    /// stream draws: those whose every <c>Do</c> was in removed hidden content
    /// (<paramref name="dropped"/>: #1868, #1872), those only they drew, and
    /// those never drawn at all (#1873), and those a <c>Do</c> invokes that are
    /// of no kind a reader draws, <c>/Subtype</c> absent or <c>/PS</c> (#1893).
    /// Returns the object numbers freed. An
    /// XObject some content stream draws is kept, and its text is the text
    /// walk's. A dropped one that cannot be proved undrawn is kept and added to
    /// <paramref name="refusals"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Decided for the whole document before anything is removed.</b>
    /// Pages, forms and appearance streams can share one <c>/Resources</c>, so
    /// a page-local decision (the flattener's) would break another stream's
    /// visible <c>Do</c>. The content streams are reached by walking the object
    /// graph: §7.8.2's pages, forms (appearance streams among them), tiling
    /// patterns and Type 3 glyphs.</para>
    /// <para><b>Referenced other than by an <c>/XObject</c> entry</b> (an
    /// appearance, a soft mask's group), an XObject may be drawn without a
    /// <c>Do</c>: it draws, and it is kept unless it was dropped. A
    /// structure-tree content item only names it (#1885), and is cut with it.</para>
    /// <para><b>Cannot prove, so kept:</b> an XObject named by the
    /// <c>/XObject</c> of a stream that could not be read; one filed under a
    /// name that a stream with no <c>/Resources</c> invokes (§7.8.3: its names
    /// resolve in its caller's); and one something still reaches once those
    /// entries are gone, such as the <c>/SMask</c> of a kept image. A dropped
    /// one is reported.</para>
    /// </remarks>
    internal static (HashSet<int> Freed, int CutItems) PruneUndrawnXObjects(PdfDocument document, List<PdfDictionary> reachable,
        HashSet<int> dropped, ICollection<CarrierResult> refusals)
    {
        var pruner = new UndrawnXObjectPruner(document, reachable, dropped);
        if (pruner._candidates.Count == 0) return ([], 0);
        pruner.QueueWhatDrawsWithoutDo();
        pruner.KeepWhatIsDrawn();
        return pruner.FreeTheRest(refusals);
    }

    /// <summary>A content stream still to read.</summary>
    /// <param name="Read">Its bytes; null when it cannot be read.</param>
    /// <param name="XObjects">
    /// The <c>/XObject</c> its names resolve in: empty when its <c>/Resources</c> has none, null when it has no
    /// <c>/Resources</c> (§7.8.3: its caller's apply).
    /// </param>
    private readonly record struct Content(Func<byte[]?> Read, PdfDictionary? XObjects);

    private readonly PdfDocument _document;
    private readonly List<PdfDictionary> _reachable;
    private readonly HashSet<int> _dropped;

    /// <summary>Every <c>/XObject</c> dictionary of a <c>/Resources</c>.</summary>
    private readonly HashSet<PdfDictionary> _xobjectDicts;

    /// <summary>The XObjects filed in them, by object number.</summary>
    private readonly Dictionary<int, PdfStream> _candidates = [];

    /// <summary>Objects that something else refers to: neither an <c>/XObject</c> entry nor an XObject.</summary>
    private readonly HashSet<int> _elsewhere = [];

    private readonly Queue<Content> _streams = new();
    private readonly HashSet<int> _kept = [];

    /// <summary>Kept only because a stream that may draw them could not be read or has no <c>/Resources</c>.</summary>
    private readonly HashSet<int> _unprovable = [];

    private UndrawnXObjectPruner(PdfDocument document, List<PdfDictionary> reachable, HashSet<int> dropped)
    {
        _document = document;
        _reachable = reachable;
        _dropped = dropped;
        _xobjectDicts = reachable.Select(dict => Resolve(dict.GetOptional("XObject")))
            .OfType<PdfDictionary>().Where(x => x is not PdfStream).ToHashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var r in _xobjectDicts.SelectMany(d => d.Values).OfType<PdfReference>())
            if (!_candidates.ContainsKey(r.ObjectNum) && Resolve(r) is PdfStream s)
                _candidates[r.ObjectNum] = s;
        foreach (var dict in reachable)
            if (!_xobjectDicts.Contains(dict) && !RedactionObjectGraph.IsContentItem(_document, dict) && !IsCandidate(dict))
                foreach (var (_, value) in dict) NoteReferences(value);
    }

    private PdfObject Resolve(PdfObject? value) => RedactionObjectGraph.Resolve(_document, value ?? PdfNull.Instance);

    private bool IsCandidate(PdfDictionary dict) =>
        dict is PdfStream { ObjectNumber: { } number } && _candidates.ContainsKey(number);

    private void NoteReferences(PdfObject value)
    {
        if (value is PdfReference r) _elsewhere.Add(r.ObjectNum);
        else if (value is PdfArray array) foreach (var item in array) NoteReferences(item);
    }

    /// <summary>
    /// Every content stream that is not only an <c>/XObject</c> entry draws: pages, forms used some other way,
    /// patterns, Type 3 glyphs and appearances.
    /// </summary>
    private void QueueWhatDrawsWithoutDo()
    {
        var pages = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var page in RedactionObjectGraph.SafePages(_document))
        {
            pages.Add(page.Dictionary);
            _streams.Enqueue(new(page.GetContentStreamBytes, XObjectsOf(page.Resources)));
        }
        var queued = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        foreach (var root in _reachable.SelectMany(dict => StreamsDrawnBy(dict, isKnownPage: pages.Contains(dict))))
            if (Resolve(root) is PdfStream s && queued.Add(s) && (!IsCandidate(s) || _elsewhere.Contains(s.ObjectNumber!.Value)))
                _streams.Enqueue(ContentOf(s));
    }

    private IEnumerable<PdfObject> StreamsDrawnBy(PdfDictionary dict, bool isKnownPage)
    {
        if (dict.ResolveName(_document, "Subtype") == "Form" || dict.ResolveInt(_document, "PatternType", 0) == 1)
            yield return dict;
        // A page the page tree walk did not reach still draws in a reader that finds it.
        if (!isKnownPage && dict.GetOptional("Contents") is { } contents)
            foreach (var part in Resolve(contents) is PdfArray parts ? parts : [contents])
                yield return part;
        // An appearance can have one stream for each state.
        foreach (var key in new[] { "CharProcs", "AP" })
            if (Resolve(dict.GetOptional(key)) is PdfDictionary procs)
                foreach (var value in procs.Values)
                    foreach (var drawn in Resolve(value) is PdfDictionary states and not PdfStream ? states.Values : [value])
                        yield return drawn;
    }

    private Content ContentOf(PdfStream stream) => new(
        () => !stream.IsFiltered || stream.TryEnsureDecoded() ? stream.DecodedData : null, XObjectsOf(stream.GetOptional("Resources")));

    private PdfDictionary? XObjectsOf(PdfObject? resources) =>
        Resolve(resources) is PdfDictionary r ? Resolve(r.GetOptional("XObject")) as PdfDictionary ?? new PdfDictionary() : null;

    /// <summary>A candidate that a queued stream draws is kept, and a kept form draws in turn.</summary>
    private void KeepWhatIsDrawn()
    {
        while (_streams.TryDequeue(out var stream))
        {
            var (named, proved) = Draws(stream);
            foreach (var number in named)
            {
                if (!_candidates.TryGetValue(number, out var xobject)) continue;
                // #1893: a Do draws only a form or an image (§8.8); mutool and poppler refuse any other kind.
                if (Resolve(xobject.GetOptional("Subtype")) is not PdfName { Value: "Form" or "Image" })
                    continue;
                if (proved) _unprovable.Remove(number);
                else if (!_kept.Contains(number)) _unprovable.Add(number);
                if (!_kept.Add(number) || xobject.ResolveName(_document, "Subtype") == "Image") continue;
                var content = ContentOf(xobject);
                _streams.Enqueue(content with { XObjects = content.XObjects ?? stream.XObjects });
            }
        }
    }

    /// <summary>
    /// The objects a content stream's <c>Do</c> operators can name, and whether that is proved: a stream that
    /// cannot be read may name any entry, and one with no <c>/Resources</c> any entry of any <c>/XObject</c> under
    /// a name it invokes.
    /// </summary>
    private (List<int> Named, bool Proved) Draws(Content stream)
    {
        var names = InvokedNames(stream);
        var entries = stream.XObjects ?? _xobjectDicts.SelectMany(d => d);
        return (entries.Where(e => names == null || names.Contains(e.Key.Value))
                .Select(e => e.Value).OfType<PdfReference>().Select(r => r.ObjectNum).ToList(),
            names != null && stream.XObjects != null);
    }

    /// <summary>The names the stream's <c>Do</c> operators invoke; null when it cannot be read, which keeps every entry.</summary>
    private static List<string>? InvokedNames(Content stream)
    {
        try
        {
            return stream.Read() is not { } bytes ? null : bytes.AsSpan().IndexOf("Do"u8) < 0 ? [] : DoOperandNames(bytes);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    private (HashSet<int> Freed, int CutItems) FreeTheRest(ICollection<CarrierResult> refusals)
    {
        var undrawn = _candidates.Keys
            .Where(n => !_kept.Contains(n) && (_dropped.Contains(n) || !_elsewhere.Contains(n))).ToHashSet();
        foreach (var dict in _xobjectDicts)
            foreach (var key in dict.Keys.Select(k => k.Value).ToList())
                if (dict.GetOptional(key) is PdfReference r && undrawn.Contains(r.ObjectNum))
                    dict.Remove(key);
        var cut = undrawn.Count == 0 ? 0 : StructureTreeObjectCut.CutContentItems(_document, _reachable, r => undrawn.Contains(r.ObjectNum));
        var stillReached = FreeUnreachable(_document, undrawn);

        foreach (var number in _unprovable.Concat(stillReached).Where(_dropped.Contains))
            refusals.Add(new CarrierResult(
                $"{(_candidates[number].ResolveName(_document, "Subtype") == "Image" ? "image" : "form")} XObject {number} " +
                $"{_candidates[number].GenerationNumber ?? 0} R", false,
                "it was drawn in hidden optional content that was removed and could not be proved unused " +
                "elsewhere, so it was left in place"));
        undrawn.ExceptWith(stillReached);
        return (undrawn, cut);
    }

    /// <summary>
    /// The first operand name of every <c>Do</c> in <paramref name="bytes"/>
    /// (<c>""</c> when it is not a name), as
    /// <c>new ContentStreamParser(bytes) { ComputeOperatorMetadata = false }.Parse()</c>
    /// reads them: the same walk and tokenizer, without state, through a sink
    /// that keeps only the <c>Do</c> names. #1626: the parse built a
    /// <see cref="ContentOperator"/> and an operand copy for every operator of
    /// every content stream in the document on every redaction, to read one
    /// name per <c>Do</c> (130 MB on state-ds11-passport.pdf).
    /// </summary>
    internal static List<string> DoOperandNames(byte[] bytes)
    {
        var walker = new ContentStreamWalker(bytes, page: null) { TrackState = false };
        var sink = new DoNameSink(new List<string>());
        walker.Walk(ref sink);
        return sink.Names;
    }

    internal readonly struct DoNameSink(List<string> names) : IContentStreamSink
    {
        public List<string> Names => names;

        public void OnOperator(string name, List<PdfObject> operands)
        {
            if (name == "Do")
                names.Add(operands.Count > 0 && operands[0] is PdfName n ? n.Value : "");
        }

        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnGlyph(in WalkedGlyph glyph) { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }

    /// <summary>
    /// Mark-and-sweep from the trailer, but conservatively free ONLY
    /// <paramref name="objects"/> — never arbitrary unreachable objects, which
    /// guards against any blind spot in the reachability walk. Returns the
    /// objects that are still reachable, and so were kept.
    /// </summary>
    /// <remarks>#1626: nothing to free needs no graph walk; the hidden-layer
    /// prune calls this on every redaction, almost always with nothing.</remarks>
    internal static List<int> FreeUnreachable(PdfDocument doc, IEnumerable<int> objects)
    {
        var candidates = objects as ICollection<int> ?? objects.ToList();
        if (candidates.Count == 0) return new List<int>();
        objects = candidates;
        var reachable = doc.ComputeReachableObjects();
        var kept = new List<int>();
        foreach (var objNum in objects)
            if (reachable.Contains(objNum)) kept.Add(objNum);
            else doc.RemoveObject(objNum);
        return kept;
    }
}
