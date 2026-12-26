using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Frees XObjects that no remaining content stream draws (#1868, #1872, #1873, #1893).
/// </summary>
internal static class UndrawnXObjectPruner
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
        var xobjectDicts = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var dict in reachable)
            if (RedactionObjectGraph.Resolve(document, dict.GetOptional("XObject") ?? PdfNull.Instance) is PdfDictionary x and not PdfStream)
                xobjectDicts.Add(x);

        var candidates = new Dictionary<int, PdfStream>();
        foreach (var r in xobjectDicts.SelectMany(d => d.Values).OfType<PdfReference>())
            if (!candidates.ContainsKey(r.ObjectNum) && RedactionObjectGraph.Resolve(document, r) is PdfStream s)
                candidates[r.ObjectNum] = s;
        if (candidates.Count == 0) return (new HashSet<int>(), 0);
        // Referenced by an object that is neither an /XObject nor one of them.
        var elsewhere = new HashSet<int>();
        void Referenced(PdfObject value)
        {
            if (value is PdfReference r) elsewhere.Add(r.ObjectNum);
            else if (value is PdfArray array) foreach (var item in array) Referenced(item);
        }
        foreach (var dict in reachable)
            if (!xobjectDicts.Contains(dict) && !RedactionObjectGraph.IsContentItem(dict)
                && !(dict is PdfStream { ObjectNumber: { } n } && candidates.ContainsKey(n)))
                foreach (var (_, value) in dict) Referenced(value);

        // Empty when the /Resources has no /XObject; null when there is none (§7.8.3: a caller's apply).
        PdfDictionary? XObjects(PdfObject? resources) =>
            RedactionObjectGraph.Resolve(document, resources ?? PdfNull.Instance) is PdfDictionary r
                ? RedactionObjectGraph.Resolve(document, r.GetOptional("XObject") ?? PdfNull.Instance) as PdfDictionary ?? new PdfDictionary()
                : null;
        static byte[]? Decoded(PdfStream s) => !s.IsFiltered || s.TryEnsureDecoded() ? s.DecodedData : null;
        // The objects a content stream's Do operators can name, and whether that
        // is proved: a stream that cannot be read may name any entry, and one
        // with no /Resources any entry of any /XObject under a name it invokes.
        (List<int> Named, bool Proved) Draws(Func<byte[]?> read, PdfDictionary? xobjects)
        {
            List<string>? names;
            try
            {
                var bytes = read();
                names = bytes == null ? null
                    : bytes.AsSpan().IndexOf("Do"u8) < 0 ? new List<string>()
                    : DoOperandNames(bytes);
            }
            // Null names keep every entry: the conservative reading.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { names = null; }
            var entries = xobjects == null ? xobjectDicts.SelectMany(d => d) : xobjects;
            return (entries.Where(e => names == null || names.Contains(e.Key.Value))
                    .Select(e => e.Value).OfType<PdfReference>().Select(r => r.ObjectNum).ToList(),
                names != null && xobjects != null);
        }

        // Every content stream that is not only an /XObject entry draws. A
        // candidate one of them draws is kept, and a kept form draws in turn.
        var streams = new Queue<(Func<byte[]?> Read, PdfDictionary? XObjects)>();
        var pages = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var page in RedactionObjectGraph.SafePages(document))
        {
            pages.Add(page.Dictionary);
            streams.Enqueue((page.GetContentStreamBytes, XObjects(page.Resources)));
        }
        var roots = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        void Root(PdfObject value)
        {
            if (RedactionObjectGraph.Resolve(document, value) is PdfStream s && roots.Add(s)
                && (s.ObjectNumber is not { } n || !candidates.ContainsKey(n) || elsewhere.Contains(n)))
                streams.Enqueue((() => Decoded(s), XObjects(s.GetOptional("Resources"))));
        }
        foreach (var dict in reachable)
        {
            if (dict.GetNameOrNull("Subtype") == "Form" || dict.GetOptional("PatternType") is PdfInteger { Value: 1 })
                Root(dict);
            // A page the page tree walk did not reach still draws in a reader that finds it.
            if (!pages.Contains(dict) && dict.GetOptional("Contents") is { } contents)
                if (RedactionObjectGraph.Resolve(document, contents) is PdfArray parts) foreach (var part in parts) Root(part);
                else Root(contents);
            foreach (var key in new[] { "CharProcs", "AP" })
                if (RedactionObjectGraph.Resolve(document, dict.GetOptional(key) ?? PdfNull.Instance) is PdfDictionary procs)
                    foreach (var (_, value) in procs)
                        if (RedactionObjectGraph.Resolve(document, value) is PdfDictionary states and not PdfStream)
                            foreach (var (_, state) in states) Root(state);
                        else Root(value);
        }

        var kept = new HashSet<int>();
        var unprovable = new HashSet<int>();
        while (streams.TryDequeue(out var stream))
        {
            var (named, proved) = Draws(stream.Read, stream.XObjects);
            foreach (var number in named)
            {
                if (!candidates.TryGetValue(number, out var xobject)) continue;
                // #1893: a Do draws only a form or an image (§8.8); mutool and poppler refuse any other kind.
                if (RedactionObjectGraph.Resolve(document, xobject.GetOptional("Subtype") ?? PdfNull.Instance) is not PdfName { Value: "Form" or "Image" })
                    continue;
                if (proved) unprovable.Remove(number);
                else if (!kept.Contains(number)) unprovable.Add(number);
                if (kept.Add(number) && xobject.GetNameOrNull("Subtype") != "Image")
                    streams.Enqueue((() => Decoded(xobject), XObjects(xobject.GetOptional("Resources")) ?? stream.XObjects));
            }
        }

        var undrawn = candidates.Keys
            .Where(n => !kept.Contains(n) && (dropped.Contains(n) || !elsewhere.Contains(n))).ToHashSet();
        foreach (var dict in xobjectDicts)
            foreach (var key in dict.Keys.Select(k => k.Value).ToList())
                if (dict.GetOptional(key) is PdfReference r && undrawn.Contains(r.ObjectNum))
                    dict.Remove(key);
        var cut = undrawn.Count == 0 ? 0 : StructureTreeObjectCut.CutContentItems(document, reachable, r => undrawn.Contains(r.ObjectNum));
        var stillReached = FormXObjectFlattener.FreeUnreachable(document, undrawn);

        foreach (var number in unprovable.Concat(stillReached).Where(dropped.Contains))
            refusals.Add(new CarrierResult(
                $"{(candidates[number].GetNameOrNull("Subtype") == "Image" ? "image" : "form")} XObject {number} " +
                $"{candidates[number].GenerationNumber ?? 0} R", false,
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
}
