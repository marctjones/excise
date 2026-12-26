using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Removes content in optional-content layers that are off, including inside visible form XObjects (#1586, #1866).
/// </summary>
internal static class HiddenOptionalContentRemover
{
    // ───────────────────────── hidden optional content ─────────────────────

    /// <summary>
    /// Drop every <c>/OC BDC … EMC</c> span whose group is OFF by default, and
    /// every <c>Do</c> of an XObject with a hidden <c>/OC</c>. Shared by the
    /// page pass and the form-XObject recursion, so the two cannot drift.
    /// </summary>
    /// <remarks>
    /// <para><b>Nesting is the parser's, not counted here.</b> A hidden span
    /// can contain further <c>BDC</c>/<c>BMC</c> pairs; every operator up to
    /// the EMC that balances the hidden one, that EMC included, carries it in
    /// <see cref="ContentOperator.EnclosingSpans"/> (#1848). Nothing inside a
    /// hidden span is evaluated, so a nested group is neither counted nor
    /// recorded.</para>
    /// <para>Every XObject whose <c>Do</c> is dropped goes into
    /// <paramref name="dropped"/>, for <see cref="PruneUndrawnXObjects"/> (#1868, #1872).</para>
    /// </remarks>
    internal static (List<ContentOperator> Kept, int Spans) FilterHiddenSpans(
        PdfDocument document,
        IReadOnlyList<ContentOperator> operators,
        PdfDictionary? properties,
        PdfDictionary? xobjects,
        HiddenGroupSet hiddenGroups,
        HashSet<int> dropped)
    {
        var kept = new List<ContentOperator>(operators.Count);
        var hidden = new HashSet<ContentOperator>();
        var count = 0;

        foreach (var op in operators)
        {
            if (op.EnclosingSpans.Any(hidden.Contains))
            {
                RecordDropped(xobjects, op, dropped);
                continue;
            }

            if (op.Name == "BDC" && IsHiddenOcSpan(document, properties, op, hiddenGroups))
            {
                hidden.Add(op);
                count++;
                continue;
            }

            if (op.Name == "Do" && IsHiddenXObject(document, xobjects, op, hiddenGroups))
            {
                RecordDropped(xobjects, op, dropped);
                count++;
                continue;
            }

            kept.Add(op);
        }
        return (kept, count);
    }

    internal static void RecordDropped(PdfDictionary? xobjects, ContentOperator op, HashSet<int> dropped)
    {
        if (op.Name == "Do" && op.GetName(0) is { } name && xobjects?.GetOptional(name) is PdfReference target)
            dropped.Add(target.ObjectNum);
    }

    /// <summary>
    /// Recurse into the VISIBLE form XObjects of <paramref name="xobjects"/>
    /// and filter their hidden spans in place. A form whose own <c>/OC</c> is
    /// hidden is skipped — the <c>Do</c> that draws it is already dropped, and
    /// it may be drawn from elsewhere too. A form that cannot be decoded or
    /// parsed is kept and its row put in <paramref name="unreadable"/> (#1866).
    /// </summary>
    /// <remarks>
    /// <para>⚠️ Rewrites the form's stream, but through the #1093 source-preserving
    /// writer: kept operators are copied verbatim, so this cannot reformat a
    /// string or an inline image it merely walked past. A form with no hidden
    /// span is not rewritten at all (<c>count == 0</c> returns early).</para>
    /// <para><b>Nesting.</b> A form already on the path being walked (one that
    /// draws itself, directly or through others) is examined where the cycle
    /// began and skipped after. Recursion stops below
    /// <see cref="MaxHiddenFormNesting"/> levels, and a form there is REFUSED,
    /// never skipped in silence: its hidden spans are not examined, so it goes
    /// into <see cref="HiddenFormWalk.TooDeep"/> unless the walk examines it at
    /// a shallower level from somewhere else.</para>
    /// </remarks>
    internal static int RemoveHiddenSpansInForms(
        PdfDocument document,
        PdfDictionary? xobjects,
        HiddenFormWalk walk,
        int depth)
    {
        if (xobjects == null) return 0;

        var removed = 0;
        foreach (var key in xobjects.Keys.Select(k => k.Value).ToList())
        {
            if (RedactionObjectGraph.Resolve(document, xobjects.GetOptional(key) ?? PdfNull.Instance)
                is not PdfStream form) continue;
            if (form.GetNameOrNull("Subtype") != "Form") continue;
            if (form.GetOptional("OC") is { } oc
                && walk.HiddenGroups.IsToRemove(oc)) continue;
            if (walk.Path.Contains(form)) continue;
            if (depth > MaxHiddenFormNesting)
            {
                if (!walk.Examined.ContainsKey(form))
                    walk.TooDeep.TryAdd(form, new CarrierResult(
                        $"form XObject {form.ObjectNumber ?? 0} {form.GenerationNumber ?? 0} R", false,
                        $"it is drawn more than {MaxHiddenFormNesting + 1} form XObjects deep, so the hidden-layer "
                        + "pass did not examine it or the forms it draws, and left them in place"));
                continue;
            }

            var resources = RedactionObjectGraph.Resolve(document, form.GetOptional("Resources") ?? PdfNull.Instance)
                as PdfDictionary;
            // #2648: with resources of its own, a form reads the same whoever draws it, so another look
            // finds something new only when it starts higher up and so reaches deeper.
            if (resources != null && walk.Examined.TryGetValue(form, out var seenAt) && seenAt <= depth) continue;
            walk.Examined[form] = Math.Min(depth, walk.Examined.GetValueOrDefault(form, depth));
            walk.TooDeep.Remove(form);

            var properties = RedactionObjectGraph.Resolve(document, resources?.GetOptional("Properties") ?? PdfNull.Instance)
                as PdfDictionary;
            // §7.8.3: a form with no /Resources draws from its caller's.
            var nested = resources == null ? xobjects
                : RedactionObjectGraph.Resolve(document, resources.GetOptional("XObject") ?? PdfNull.Instance) as PdfDictionary;

            if (resources != null)
            {
                walk.Path.Add(form);
                try { removed += RemoveHiddenSpansInForms(document, nested, walk, depth + 1); }
                finally { walk.Path.Remove(form); }
            }

            var why = form.IsFiltered && !form.TryEnsureDecoded()
                ? $"its /Filter {string.Join(" ", form.Filters.Select(f => "/" + f))} could not be decoded"
                : null;
            ContentStream? parsed = null;
            // Looked at without source spans first, as the page path below does: a form with no hidden span,
            // the usual case, is never written back, and recording spans hashes every operator (#2075).
            if (why == null)
                try { parsed = new ContentStreamParser(form.DecodedData, null).Parse(); }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { why = "its content could not be parsed"; }
            if (parsed == null)
            {
                // #1866: kept and reported once, never skipped in silence.
                walk.Unreadable.TryAdd(form.ObjectNumber ?? 0, new CarrierResult(
                    $"form XObject {form.ObjectNumber ?? 0} {form.GenerationNumber ?? 0} R",
                    false, why + ", so the hidden-layer pass could not examine it and left it in place"));
                continue;
            }

            var (kept, count) =
                FilterHiddenSpans(document, parsed.Operators, properties, nested, walk.HiddenGroups, walk.Dropped);
            if (count == 0) continue;

            try
            {
                // #1093: parsed again with source spans, so the operators we KEEP are copied verbatim instead
                // of round-tripping through this class's escaping and number formatting. The same bytes, so
                // the same spans are found.
                parsed = new ContentStreamParser(form.DecodedData, null) { TrackSourceSpans = true }.Parse();
                (kept, count) =
                    FilterHiddenSpans(document, parsed.Operators, properties, nested, walk.HiddenGroups, walk.Dropped);
                form.DecodedData = new Excise.Core.Content.ContentStreamWriter()
                    .Write(new ContentStream(kept)
                    {
                        SourceBytes = parsed.SourceBytes,
                        SourceArrayBoundaries = parsed.SourceArrayBoundaries,
                    }, parsed.SourceBytes!);
                removed += count;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // Its hidden spans are still in it: kept and reported, like #1866.
                walk.Unreadable.TryAdd(form.ObjectNumber ?? 0, new CarrierResult(
                    $"form XObject {form.ObjectNumber ?? 0} {form.GenerationNumber ?? 0} R", false,
                    "its content could not be written back without its hidden optional-content spans, "
                    + "so they were left in place"));
            }
        }
        return removed;
    }

    /// <summary>
    /// How many form XObjects deep below a page <see cref="RemoveHiddenSpansInForms"/>
    /// recurses (levels 0 to this one are examined). A stack guard, not a cycle
    /// guard (<see cref="HiddenFormWalk.Path"/> is that); a form below it is refused.
    /// </summary>
    internal const int MaxHiddenFormNesting = 8;

    /// <summary>How deep <see cref="RemoveHiddenGroupDefinitions"/> follows the nested arrays of a layer list. A stack guard.</summary>
    private const int MaxLayerOrderNesting = 64;

    /// <summary>The groups whose content one hidden-layer pass removed, and the test for whether an <c>/OC</c> entry's content goes.</summary>
    internal sealed class HiddenGroupSet(Func<PdfObject, bool> isToRemove) : HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance)
    {
        public Func<PdfObject, bool> IsToRemove { get; } = isToRemove;
    }

    /// <summary>The state one hidden-layer pass shares across its pages and their forms.</summary>
    internal sealed class HiddenFormWalk(
        HiddenGroupSet hiddenGroups, Dictionary<int, CarrierResult> unreadable, HashSet<int> dropped)
    {
        public HiddenGroupSet HiddenGroups { get; } = hiddenGroups;

        /// <summary>Forms kept and refused, by object number (#1866).</summary>
        public Dictionary<int, CarrierResult> Unreadable { get; } = unreadable;

        /// <summary>XObjects whose <c>Do</c> a removed span held (#1868).</summary>
        public HashSet<int> Dropped { get; } = dropped;

        /// <summary>The forms between the page and the one being examined: the cycle guard.</summary>
        public HashSet<PdfStream> Path { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Every form whose own spans the walk examined, with the shallowest level it was at.</summary>
        public Dictionary<PdfStream, int> Examined { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Forms reached only below <see cref="MaxHiddenFormNesting"/>, so never examined.</summary>
        public Dictionary<PdfStream, CarrierResult> TooDeep { get; } = new(ReferenceEqualityComparer.Instance);
    }

    /// <summary>
    /// Drop page content inside <c>/OC</c> marked-content spans whose group is
    /// OFF in the default configuration, XObject invocations whose <c>/OC</c>
    /// is OFF, and annotations in an OFF layer; then remove the now-unused
    /// groups from <c>/OCProperties</c>. Every XObject whose <c>Do</c> is dropped
    /// goes into <paramref name="dropped"/>, and the row of every form it
    /// cannot read into <paramref name="unreadable"/> (#1866). A page whose
    /// content cannot be read or written back is kept and added to
    /// <paramref name="refusals"/>.
    /// </summary>
    /// <remarks>
    /// No new parser: this consumes the walker's operators through
    /// <c>page.GetContentStream</c> and writes them back through
    /// <c>SetContentStream</c> (CLAUDE.md "One walk, many sinks").
    /// </remarks>
    internal static (int Spans, int Groups) RemoveHiddenOptionalContent(
        PdfDocument document, HashSet<int> dropped, Dictionary<int, CarrierResult> unreadable,
        ICollection<CarrierResult> refusals, Func<PdfObject, bool> isToRemove, IReadOnlySet<PdfDictionary>? layersToKeep)
    {
        // No /OCProperties means no optional content and nothing to do — and,
        // importantly, no cost on the overwhelming majority of documents.
        if (document.Catalog.GetOptional("OCProperties") == null) return (0, 0);

        var spans = 0;
        var hiddenGroups = new HiddenGroupSet(isToRemove);
        var walk = new HiddenFormWalk(hiddenGroups, unreadable, dropped);

        foreach (var page in RedactionObjectGraph.SafePages(document))
        {
            var properties = RedactionObjectGraph.Resolve(document, page.Resources?.GetOptional("Properties") ?? PdfNull.Instance)
                as PdfDictionary;
            var xobjects = RedactionObjectGraph.Resolve(document, page.Resources?.GetOptional("XObject") ?? PdfNull.Instance)
                as PdfDictionary;

            // A VISIBLE form XObject can hold hidden /OC spans of its own, and
            // its /Properties live in ITS resources (#1586). Without this, the
            // report's "hidden optional-content span(s)" row would overstate:
            // we would have removed the page-level spans and left the ones one
            // level down, which is the kind of partial guarantee this project
            // treats as worse than none. Walked even when the page's own
            // content cannot be read: the forms in its resources may well be.
            spans += RemoveHiddenSpansInForms(document, xobjects, walk, 0);

            // Looked at WITHOUT source spans first: recording them hashes every operator (more than half of the
            // parse), and a page with no hidden span, the usual case, is never written back. Only a page that
            // has something to remove is parsed again with spans, so its write still copies every untouched
            // operator verbatim (#1093). The two parses read the same bytes, so they find the same spans.
            ContentStream content;
            try { content = page.GetContentStream(trackSourceSpans: false); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // Measured: one undecodable stream in a /Contents array left the
                // hidden spans of the readable ones, and of the forms they draw,
                // in the file and the report clean. Kept and refused instead.
                refusals.Add(new CarrierResult($"page {page.PageNumber} content stream", false,
                    "it could not be read, so the hidden-layer pass could not examine it and left it in place"));
                continue;
            }
            if (content.Operators.Count == 0) continue;

            var (kept, pageSpans) =
                FilterHiddenSpans(document, content.Operators, properties, xobjects, hiddenGroups, dropped);

            if (pageSpans == 0) continue;
            try
            {
                content = page.GetContentStream(trackSourceSpans: true);
                (kept, pageSpans) =
                    FilterHiddenSpans(document, content.Operators, properties, xobjects, hiddenGroups, dropped);

                page.SetContentStream(new ContentStream(kept)
                {
                    SourceBytes = content.SourceBytes,
                    SourceArrayBoundaries = content.SourceArrayBoundaries,
                });
                spans += pageSpans;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                refusals.Add(new CarrierResult($"page {page.PageNumber} content stream", false,
                    "it could not be written back without its hidden optional-content spans, so they were left in place"));
            }
        }

        foreach (var (form, row) in walk.TooDeep)
            unreadable.TryAdd(form.ObjectNumber ?? 0, row);

        // Annotations on a hidden layer: their appearance is already gone if
        // RemoveHiddenAnnotationAppearances ran, but the annotation itself can
        // still carry /Contents, /T and an action. Drop it outright.
        var annotationsRemoved = 0;
        foreach (var page in RedactionObjectGraph.SafePages(document))
        {
            if (RedactionObjectGraph.Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;
            var keep = new List<PdfObject>();
            foreach (var item in annots)
            {
                if (RedactionObjectGraph.Resolve(document, item) is PdfDictionary annot
                    && annot.GetOptional("OC") is { } oc
                    && isToRemove(oc))
                {
                    annotationsRemoved++;
                    continue;
                }
                keep.Add(item);
            }
            if (keep.Count != annots.Count) page.Dictionary["Annots"] = new PdfArray(keep);
        }
        spans += annotationsRemoved;

        if (layersToKeep != null)
            hiddenGroups.ExceptWith(layersToKeep);
        return (spans, RemoveHiddenGroupDefinitions(document, hiddenGroups));
    }

    /// <summary>
    /// Whether this <c>BDC</c> opens a span whose optional content is hidden by
    /// default. Records the group so its definition can be removed after.
    /// </summary>
    internal static bool IsHiddenOcSpan(
        PdfDocument document, PdfDictionary? properties, ContentOperator op,
        HiddenGroupSet hiddenGroups)
    {
        if (op.Operands.Count < 2) return false;
        if (op.Operands[0] is not PdfName tag || tag.Value != "OC") return false;

        // The property is either named in /Properties (the common form) or an
        // inline dictionary (§8.11.3.2 permits both).
        PdfObject? property = op.Operands[1] switch
        {
            PdfName name => properties?.GetOptional(name.Value),
            PdfDictionary inline => inline,
            _ => null,
        };
        if (property == null) return false;
        if (!hiddenGroups.IsToRemove(property)) return false;

        RecordHiddenGroups(document, property, hiddenGroups);
        return true;
    }

    internal static bool IsHiddenXObject(
        PdfDocument document, PdfDictionary? xobjects, ContentOperator op,
        HiddenGroupSet hiddenGroups)
    {
        if (op.Operands.Count < 1 || op.Operands[0] is not PdfName name) return false;
        if (RedactionObjectGraph.Resolve(document, xobjects?.GetOptional(name.Value) ?? PdfNull.Instance)
            is not PdfStream stream) return false;
        var oc = stream.GetOptional("OC");
        if (oc == null || !hiddenGroups.IsToRemove(oc)) return false;
        RecordHiddenGroups(document, oc, hiddenGroups);
        return true;
    }

    internal static void RecordHiddenGroups(
        PdfDocument document, PdfObject property, HiddenGroupSet hiddenGroups)
    {
        if (RedactionObjectGraph.Resolve(document, property) is not PdfDictionary dict) return;
        if (dict.GetNameOrNull("Type") == "OCG") { hiddenGroups.Add(dict); return; }
        // An OCMD names its groups in /OCGs (one, or an array).
        var ocgs = dict.GetOptional("OCGs");
        if (ocgs == null) return;
        switch (RedactionObjectGraph.Resolve(document, ocgs))
        {
            case PdfDictionary single when single.GetNameOrNull("Type") == "OCG":
                hiddenGroups.Add(single);
                break;
            case PdfArray array:
                foreach (var item in array)
                    if (RedactionObjectGraph.Resolve(document, item) is PdfDictionary g && g.GetNameOrNull("Type") == "OCG")
                        hiddenGroups.Add(g);
                break;
        }
    }

    /// <summary>
    /// The groups that content still in the file needs (§8.11.2.2): those that are on, and those named by the
    /// rule of a membership dictionary that shows its content. With "not this layer" undefined, that content
    /// would vanish (#2737).
    /// </summary>
    internal static HashSet<PdfDictionary> GroupsInUse(PdfDocument document, PdfDictionary props)
    {
        var inUse = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (RedactionObjectGraph.Resolve(document, props.GetOptional("OCGs") ?? PdfNull.Instance) is PdfArray groups)
            foreach (var item in groups)
                if (RedactionObjectGraph.Resolve(document, item) is PdfDictionary group && OptionalContentVisibility.IsVisibleByDefault(document, item))
                    inUse.Add(group);

        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>(RedactionObjectGraph.ReachableDictionaries(document).Where(d =>
            d.GetNameOrNull("Type") == "OCMD" && OptionalContentVisibility.IsVisibleByDefault(document, d)));
        while (pending.TryPop(out var next))
        {
            var value = RedactionObjectGraph.Resolve(document, next);
            if (value == null || !visited.Add(value)) continue;
            if (value is PdfArray operands)
                foreach (var operand in operands) pending.Push(operand);
            else if (value is PdfDictionary dict && dict.GetNameOrNull("Type") == "OCG")
                inUse.Add(dict);
            else if (value is PdfDictionary rule)
                foreach (var key in new[] { "OCGs", "VE" })
                    if (rule.GetOptional(key) is { } entry) pending.Push(entry);
        }
        return inUse;
    }

    /// <summary>
    /// Remove the OCG DEFINITIONS whose content this pass deleted. Their
    /// <c>/Name</c> is itself a carrier — a layer called "Confidential draft —
    /// Quillfeather" names what was on it — and a group listing content that no
    /// longer exists is noise in a reader's layers pane.
    /// </summary>
    internal static int RemoveHiddenGroupDefinitions(
        PdfDocument document, HiddenGroupSet hiddenGroups)
    {
        if (hiddenGroups.Count == 0) return 0;
        if (RedactionObjectGraph.Resolve(document, document.Catalog.GetOptional("OCProperties") ?? PdfNull.Instance)
            is not PdfDictionary props) return 0;

        var inUse = GroupsInUse(document, props);
        // A group that is off and stays only for a rule loses its /Name, which says what was on it, and the
        // parts of its /Usage that name people. The rest of /Usage decides when the group shows.
        foreach (var group in hiddenGroups.Where(inUse.Contains))
            if (!OptionalContentVisibility.IsVisibleByDefault(document, group))
            {
                group["Name"] = new PdfString("");
                if (RedactionObjectGraph.Resolve(document, group.GetOptional("Usage") ?? PdfNull.Instance) is PdfDictionary usage)
                {
                    usage.Remove("User");
                    usage.Remove("CreatorInfo");
                }
            }
        hiddenGroups.ExceptWith(inUse);
        if (hiddenGroups.Count == 0) return 0;

        // The page's /Properties, or a nested list in /Order, can still reach a
        // group after it has left /OCGs (#2747). Its /Name is what the layer was
        // called, so empty it even when a reference we do not drop keeps the object.
        // /Usage can name its author and its users.
        foreach (var group in hiddenGroups)
        {
            group["Name"] = new PdfString("");
            group.Remove("Usage");
        }

        var removed = 0;
        var path = new HashSet<PdfArray>(ReferenceEqualityComparer.Instance);
        // Null when the item goes: a removed group, or a nested array that lost its last group. The label
        // /Order gives such an array goes with it.
        PdfObject? WithoutRemoved(PdfObject item)
        {
            var value = RedactionObjectGraph.Resolve(document, item);
            if (value is PdfDictionary d && hiddenGroups.Contains(d)) return null;
            if (value is not PdfArray nested || path.Count >= MaxLayerOrderNesting || !path.Add(nested)) return item;
            var kept = new List<PdfObject>();
            var changed = false;
            foreach (var child in nested)
            {
                var next = WithoutRemoved(child);
                if (next == null) { changed = true; continue; }
                if (!ReferenceEquals(next, child)) changed = true;
                kept.Add(next);
            }
            path.Remove(nested);
            if (!changed) return item;
            return path.Count == 0 || kept.Exists(entry => RedactionObjectGraph.Resolve(document, entry) is PdfDictionary or PdfArray)
                ? new PdfArray(kept) : null;
        }

        void Filter(PdfDictionary owner, string key)
        {
            if (RedactionObjectGraph.Resolve(document, owner.GetOptional(key) ?? PdfNull.Instance) is not PdfArray array) return;
            if (WithoutRemoved(array) is PdfArray kept && !ReferenceEquals(kept, array))
                owner[key] = kept;
        }

        void DropProperties(PdfDictionary? resources)
        {
            if (RedactionObjectGraph.Resolve(document, resources?.GetOptional("Properties") ?? PdfNull.Instance) is not PdfDictionary properties)
                return;
            foreach (var key in properties.Keys.ToList())
            {
                if (RedactionObjectGraph.Resolve(document, properties.GetOptional(key) ?? PdfNull.Instance) is PdfDictionary group
                    && hiddenGroups.Contains(group))
                    properties.Remove(key.Value);
            }
        }

        Filter(props, "OCGs");
        var configs = new List<PdfObject> { props.GetOptional("D") ?? PdfNull.Instance };
        if (RedactionObjectGraph.Resolve(document, props.GetOptional("Configs") ?? PdfNull.Instance) is PdfArray others)
            configs.AddRange(others);
        foreach (var item in configs)
        {
            if (RedactionObjectGraph.Resolve(document, item) is not PdfDictionary config) continue;
            foreach (var arrayKey in new[] { "OFF", "ON", "Order", "Locked", "RBGroups", "AS" })
                Filter(config, arrayKey);
        }

        foreach (var page in RedactionObjectGraph.SafePages(document))
            DropProperties(page.Resources);
        foreach (var dict in RedactionObjectGraph.ReachableDictionaries(document))
        {
            if (dict.GetNameOrNull("Subtype") == "Form")
                DropProperties(RedactionObjectGraph.Resolve(document, dict.GetOptional("Resources") ?? PdfNull.Instance) as PdfDictionary);
        }

        // A group nothing references any more falls out of the saved file (Save
        // serialises only what is reachable from the trailer). Count them as removed.
        removed += hiddenGroups.Count;

        // /OCProperties with no groups left describes nothing.
        if (RedactionObjectGraph.Resolve(document, props.GetOptional("OCGs") ?? PdfNull.Instance)
            is PdfArray { Count: 0 })
            document.Catalog.Remove("OCProperties");

        return removed;
    }
}
