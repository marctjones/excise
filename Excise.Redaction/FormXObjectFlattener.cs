using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Inlines Form XObjects (<c>Do</c> targets whose <c>/Subtype</c> is
/// <c>/Form</c>) into a page's operator list so that the text and graphics
/// they draw become part of the page content stream. This is the
/// "flatten" half of the flatten-then-redact contract for #355: the
/// existing <see cref="GlyphRemover"/> and <see cref="ImageRedactor"/>
/// passes only see the page stream, so without flattening any content a
/// form paints over the redaction area is merely covered, not removed —
/// a security leak.
/// </summary>
/// <remarks>
/// <para>
/// Invoking a form via <c>Do</c> is equivalent to (ISO 32000-2 §8.10.1):
/// <c>q</c> · concat <c>/Matrix</c> to the CTM · clip to <c>/BBox</c> ·
/// paint the form's content stream · <c>Q</c>. We reproduce that exactly,
/// emitting <c>q  &lt;Matrix&gt; cm  &lt;BBox&gt; re W n  …form ops…  Q</c>,
/// so the flattened result renders identically to the original.
/// </para>
/// <para>
/// Forms carry their own <c>/Resources</c>. Their content references
/// resource names (<c>/F1</c>, <c>/Im0</c>, …) that are private to the
/// form's namespace and frequently collide with same-spelled page
/// resources pointing at <em>different</em> objects. We merge each form's
/// resources into the page's, renaming on collision, and rewrite the
/// inlined operators to the page-space names. Nested forms recurse with a
/// depth cap. A <c>Do</c> that re-enters a form already being drawn paints
/// nothing, as in text extraction and rendering, so it is dropped (#2272).
/// </para>
/// <para>
/// Flattening copies form content into the page; it never mutates the
/// shared XObject, so forms reused on other pages are unaffected. A form
/// whose page-space bounding box provably does not intersect the redaction
/// area is left as a <c>Do</c> (no bloat); anything overlapping or
/// indeterminate is inlined (bias toward inlining — a missed overlap would
/// be a redaction leak).
/// </para>
/// </remarks>
internal static class FormXObjectFlattener
{
    /// <summary>Hard cap on form-within-form recursion (abuse guard; cycles end at <see cref="Context.ActiveForms"/>).</summary>
    private const int MaxDepth = 16;

    /// <summary>
    /// #2648: how much one pass may add by inlining forms again that it has inlined before, in
    /// operators. The first copy of each form is never counted, so this limits only repetition:
    /// forms that each draw the next several times multiply at every level.
    /// </summary>
    private const long MaxRepeatedOperators = 4_000_000;

    /// <summary>Resource categories whose named references we know how to rewrite.</summary>
    private static readonly string[] RewritableCategories =
        { "Font", "XObject", "ExtGState", "Shading", "Pattern", "ColorSpace", "Properties" };

    /// <summary>
    /// Produce a flattened copy of <paramref name="operations"/> with every
    /// Form XObject overlapping <paramref name="redactionArea"/> inlined.
    /// </summary>
    /// <param name="inlinedFormObjects">Object numbers of every Form XObject
    /// inlined (top-level and nested). After the caller rewrites the page,
    /// pass these to <see cref="PruneInlinedForms"/> so orphaned originals are
    /// dropped from the file rather than leaking their (now-redacted) content.</param>
    /// <returns><c>true</c> if any form was inlined (so <paramref name="output"/>
    /// differs and the caller should rewrite the page); <c>false</c> if there
    /// was nothing to flatten.</returns>
    public static bool FlattenOverlapping(
        PdfPage page,
        IReadOnlyList<ContentOperator> operations,
        PdfRectangle redactionArea,
        out List<ContentOperator> output,
        out HashSet<int> inlinedFormObjects,
        List<Excise.Core.Primitives.PdfStream>? cutForms = null)
    {
        // Fast path: no Form XObjects referenced anywhere → nothing to do.
        if (!ReferencesAnyForm(page, operations))
        {
            output = operations.ToList();
            inlinedFormObjects = new HashSet<int>();
            return false;
        }

        var ctx = new Context(page);
        // The top level resolves names against the page's own resources;
        // merging that into itself yields an identity rename map.
        var pageResources = ctx.PageResources;
        output = Flatten(ctx, operations, pageResources, redactionArea, applyOverlapGate: true, depth: 0);
        inlinedFormObjects = ctx.InlinedFormObjects;
        if (cutForms != null)
            foreach (var (forms, drawn) in ctx.Inlined)
                if (DrawsSomethingRemovedIn(page, drawn, redactionArea))
                    cutForms.AddRange(forms);
        return ctx.Changed;
    }

    /// <summary>
    /// #2656: whether an inlined form draws something in the area that the redaction removes, so that its
    /// original still holds it: text, an inline image or a drawing. A letterhead that only spans the area
    /// does not. An image XObject is recorded by the image pass itself.
    /// </summary>
    private static bool DrawsSomethingRemovedIn(PdfPage page, List<ContentOperator> drawn, PdfRectangle area)
    {
        var bytes = new ContentStreamWriter().Write(new ContentStream(drawn));
        var operators = new ContentStreamParser(bytes, page).Parse().Operators;
        if (operators.Any(op => op.Name is "Tj" or "TJ" or "'" or "\"" or "BI"
                                && (op.BoundingBox is not { } box || box.IntersectsWith(area))))
            return true;
        var drawings = new AreaDrawingRemover(page);
        drawings.Remove(operators, area);
        return drawings.Count > 0;
    }

    /// <summary>
    /// Free every inlined Form XObject in <paramref name="inlinedFormObjects"/>
    /// that is no longer reachable, so the writer does not re-emit the orphan
    /// (and leak the content the redaction just removed). Call after the page
    /// content has been rewritten with the flattened operators.
    /// </summary>
    /// <param name="finalOps">The page's operator list after flattening — used
    /// to determine which <c>Do</c> names are still referenced.</param>
    public static void PruneInlinedForms(
        PdfPage page,
        IReadOnlyList<ContentOperator> finalOps,
        HashSet<int> inlinedFormObjects)
    {
        if (inlinedFormObjects.Count == 0) return;

        var doc = page.Document;

        // /XObject names still invoked by a surviving Do (e.g. a non-overlapping
        // instance of a form we also inlined elsewhere). Those entries — and the
        // objects behind them — must stay.
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var op in finalOps)
            if (op.Name == "Do" && op.Operands.Count > 0 && op.Operands[0] is PdfName n)
                usedNames.Add(n.Value);

        // Drop the page's resource references to inlined forms no longer used,
        // operating on a page-local clone of the /XObject dict so we never
        // mutate a Resources node shared via inheritance.
        var ownResourcesObj = page.Dictionary.GetOptional("Resources");
        var ownResources = ownResourcesObj != null ? doc.Resolve(ownResourcesObj) as PdfDictionary : null;
        var xobjObj = ownResources?.GetOptional("XObject");
        if (ownResources != null && xobjObj != null &&
            doc.Resolve(xobjObj) is PdfDictionary xobj && xobj.Count > 0)
        {
            var local = new PdfDictionary();
            foreach (var kvp in xobj) local[kvp.Key] = kvp.Value;

            foreach (var key in local.Keys.ToList())
            {
                if (usedNames.Contains(key.Value)) continue;
                if (local.GetOptional(key.Value) is PdfReference r &&
                    inlinedFormObjects.Contains(r.ObjectNum))
                    local.Remove(key.Value);
            }
            ownResources["XObject"] = local;
        }

        FreeUnreachable(doc, inlinedFormObjects);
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

    private static bool ReferencesAnyForm(PdfPage page, IReadOnlyList<ContentOperator> ops)
    {
        var resources = page.Resources;
        if (resources == null) return false;
        foreach (var op in ops)
        {
            if (op.Name != "Do" || op.Operands.Count == 0) continue;
            if (op.Operands[0] is not PdfName n) continue;
            if (ResolveXObject(page.Document, resources, n.Value) is PdfStream s &&
                string.Equals(s.ResolveName(page.Document, "Subtype"), "Form", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Flatten one operator list. <paramref name="sourceResources"/> is the
    /// resource dict the list's names resolve against; the returned operators
    /// are fully in page space (names merged + renamed into the page's
    /// resources). <paramref name="applyOverlapGate"/> is only meaningful at the
    /// top level, where it decides whether a form is far enough from the
    /// redaction area to leave as a <c>Do</c>.
    /// </summary>
    private static List<ContentOperator> Flatten(
        Context ctx,
        IReadOnlyList<ContentOperator> ops,
        PdfDictionary sourceResources,
        PdfRectangle redactionArea,
        bool applyOverlapGate,
        int depth)
    {
        // Merge this level's resources into the page and get the rename map.
        var rename = ctx.MergeResources(sourceResources);

        var output = new List<ContentOperator>(ops.Count);
        foreach (var op in ops)
        {
            if (op.Name == "Do")
                HandleDo(ctx, op, sourceResources, rename, redactionArea, applyOverlapGate, depth, output);
            else
                output.Add(Rewrite(op, rename));
        }

        return output;
    }

    private static void HandleDo(
        Context ctx,
        ContentOperator op,
        PdfDictionary sourceResources,
        RenameMap rename,
        PdfRectangle redactionArea,
        bool applyOverlapGate,
        int depth,
        List<ContentOperator> output)
    {
        string? name = op.Operands.Count > 0 ? (op.Operands[0] as PdfName)?.Value : null;
        var target = name != null ? ResolveXObject(ctx.Doc, sourceResources, name) : null;

        bool isForm = target is PdfStream s &&
                      string.Equals(s.ResolveName(ctx.Doc, "Subtype"), "Form", StringComparison.Ordinal);

        if (!isForm || depth >= MaxDepth)
        {
            // Image XObject, unresolved, or too deep: keep the invocation,
            // rewriting its name into page space.
            output.Add(Rewrite(op, rename));
            return;
        }

        var form = (PdfStream)target!;

        // #2272: two forms that draw each other were unrolled to MaxDepth copies,
        // and the Do kept at the bottom held the originals, text and all, in the file.
        if (ctx.ActiveForms.Contains(form)) return;

        // #1050: RESOLVE. An unresolved /Matrix read as absent, so the form
        // was flattened at identity — mispositioned, and its glyphs then
        // compared against the redaction area at the wrong coordinates.
        var formMatrix = ContentTransform.FromArray(form.ResolveArray(ctx.Doc, "Matrix"), ctx.Doc);

        // Overlap gate (top level only): skip inlining a form whose page-space
        // BBox provably misses the redaction area. Indeterminate, including a
        // Do with no stamped CTM (#1830) → inline.
        if (applyOverlapGate && op.GraphicsTransform is { } ctm
            && !FormMayOverlap(form, ctx.Doc, formMatrix.Multiply(ctm), redactionArea))
        {
            output.Add(Rewrite(op, rename));
            return;
        }

        // #1863: a form excise cannot decode is kept as a Do, and nothing about
        // it is recorded as inlined; the page's walk reports it.
        if (form.IsFiltered && !form.TryEnsureDecoded())
        {
            output.Add(Rewrite(op, rename));
            return;
        }

        // --- Inline the form. ---
        ctx.Changed = true;

        // Record the underlying object so the caller can free it once the page
        // no longer references it (otherwise the orphan leaks on save).
        //
        // #1040: this is the SECOND unresolved /XObject lookup in this file and
        // it fails on exactly the same documents as ResolveXObject's. Even once
        // flattening reached the form, nothing was recorded here, so
        // PruneInlinedForms had an empty set and returned immediately — the
        // page content was correctly redacted while the original form object
        // survived intact in the file, still holding the text.
        if (ResolveXObjectDictionary(ctx.Doc, sourceResources) is PdfDictionary xobjDict &&
            xobjDict.GetOptional(name!) is PdfReference formRef)
            ctx.InlinedFormObjects.Add(formRef.ObjectNum);

        var formOps = new ContentStreamParser(form.DecodedData, null).Parse().Operators;
        if (!ctx.SeenForms.Add(form))
        {
            ctx.RepeatedOperators += formOps.Count + form.DecodedData.Length / 16 + 8;
            // Refused, never cut short: what was left out would stay in the file unredacted.
            if (ctx.RepeatedOperators > MaxRepeatedOperators)
                throw new Excise.Core.Parsing.PdfParseException(
                    "This page repeats its form XObjects too often to redact safely (#2648)");
        }
        var formResources = ctx.Resolve(form.GetOptional("Resources")) as PdfDictionary
                            ?? new PdfDictionary();

        if (depth == 0) ctx.TopLevelForms.Clear();
        ctx.TopLevelForms.Add(form);

        // Recurse: nested forms are always inlined (no overlap gate below the
        // top level). The result is already fully in page space.
        ctx.ActiveForms.Add(form);
        var inlined = Flatten(ctx, formOps, formResources, redactionArea,
                              applyOverlapGate: false, depth: depth + 1);
        ctx.ActiveForms.Remove(form);

        var start = output.Count;
        output.Add(ContentOperator.SaveState());
        if (formMatrix != ContentTransform.Identity)
            output.Add(ContentOperator.Transform(
                formMatrix.A, formMatrix.B, formMatrix.C, formMatrix.D, formMatrix.E, formMatrix.F));
        EmitBBoxClip(form, ctx.Doc, output);
        AddBalanced(inlined, output);
        output.Add(ContentOperator.RestoreState());

        if (depth > 0) return;
        var placed = output.GetRange(start, output.Count - start);
        if (op.GraphicsTransform is { } at)
            placed.Insert(0, ContentOperator.Transform(at.A, at.B, at.C, at.D, at.E, at.F));
        ctx.Inlined.Add((ctx.TopLevelForms.ToList(), placed));
    }

    /// <summary>
    /// Each marked-content sequence "shall be entirely contained within a single
    /// content stream" (§14.6.1), so a form's stray <c>EMC</c> cannot close a span
    /// the page opened around its <c>Do</c>, and a span the form leaves open ends
    /// with the form. Inlined verbatim, a stray <c>EMC</c> closed the page's span
    /// early, and its <c>/ActualText</c> no longer enclosed the glyphs a redaction
    /// removed after it (#1849). The <c>q</c>/<c>Q</c> the <c>Do</c> implies brackets
    /// the form the same way (§8.10.1): a stray <c>Q</c> popped our wrapper, and the
    /// glyphs after it lost the form <c>/Matrix</c>; an unclosed <c>q</c> kept it
    /// open, and the page glyphs after the form took it on. Either way the glyph
    /// pass located text away from where it is drawn and left it in place (#1895).
    /// </summary>
    private static void AddBalanced(List<ContentOperator> ops, List<ContentOperator> output)
    {
        int spans = 0, states = 0;
        foreach (var op in ops)
        {
            if (op.Name is "BMC" or "BDC") spans++;
            else if (op.Name == "q") states++;
            else if (op.Name == "EMC")
            {
                if (spans == 0) continue;
                spans--;
            }
            else if (op.Name == "Q")
            {
                if (states == 0) continue;
                states--;
            }
            output.Add(op);
        }
        for (; spans > 0; spans--) output.Add(new ContentOperator("EMC"));
        for (; states > 0; states--) output.Add(ContentOperator.RestoreState());
    }

    /// <summary>Emit <c>x y w h re W n</c> clipping to the form's /BBox, if present.</summary>
    private static void EmitBBoxClip(PdfStream form, PdfDocument doc, List<ContentOperator> output)
    {
        // #1050: an unresolved /BBox read as absent and no clip was emitted.
        // That direction is SAFE (more content drawn, never less) but it is
        // still wrong, and "safe by luck" is not a property to keep.
        var bbox = form.ResolveArray(doc, "BBox");
        if (bbox == null || bbox.Count < 4) return;

        double x0 = bbox.NumberAt(0, doc), y0 = bbox.NumberAt(1, doc);
        double x1 = bbox.NumberAt(2, doc), y1 = bbox.NumberAt(3, doc);
        output.Add(ContentOperator.Rectangle(
            Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0)));
        output.Add(new ContentOperator("W"));
        output.Add(new ContentOperator("n"));
    }

    /// <summary>
    /// Conservative overlap test for the gate: AABB of the form's /BBox after
    /// the given matrix vs. the redaction area. Missing/degenerate BBox →
    /// <c>true</c> (inline rather than risk a leak).
    /// </summary>
    private static bool FormMayOverlap(PdfStream form, PdfDocument doc, ContentTransform m, PdfRectangle area)
    {
        // #1050: unresolved /BBox meant "indeterminate", so the form was
        // inlined rather than skipped -- the fail-safe branch. Correct outcome,
        // reached for the wrong reason.
        var bbox = form.ResolveArray(doc, "BBox");
        if (bbox == null || bbox.Count < 4) return true;

        double x0 = bbox.NumberAt(0, doc), y0 = bbox.NumberAt(1, doc);
        double x1 = bbox.NumberAt(2, doc), y1 = bbox.NumberAt(3, doc);

        return m.TransformBounds(new PdfRectangle(x0, y0, x1, y1)).IntersectsWith(area);
    }

    // ---- operator name rewriting ----

    /// <summary>
    /// Return a copy of <paramref name="op"/> with any resource-name operand
    /// remapped through <paramref name="rename"/>. Returns the original
    /// instance unchanged when nothing needs rewriting (the common case, e.g.
    /// the identity map at the top level).
    /// </summary>
    private static ContentOperator Rewrite(ContentOperator op, RenameMap rename)
    {
        if (rename.IsEmpty) return op;

        switch (op.Name)
        {
            case "Tf": return RemapOperand(op, 0, "Font", rename);
            case "Do": return RemapOperand(op, 0, "XObject", rename);
            case "gs": return RemapOperand(op, 0, "ExtGState", rename);
            case "sh": return RemapOperand(op, 0, "Shading", rename);
            case "cs":
            case "CS": return RemapOperand(op, 0, "ColorSpace", rename);
            case "scn":
            case "SCN":
                // The pattern name, if any, is the last operand.
                return RemapOperand(op, op.Operands.Count - 1, "Pattern", rename);
            case "BDC":
            case "DP":
                return RemapOperand(op, 1, "Properties", rename);
            case "BI":
                return RewriteInlineImageColorSpace(op, rename);
            default:
                return op;
        }
    }

    private static ContentOperator RemapOperand(
        ContentOperator op, int index, string category, RenameMap rename)
    {
        if (index < 0 || index >= op.Operands.Count) return op;
        if (op.Operands[index] is not PdfName n) return op;
        if (!rename.TryGet(category, n.Value, out var newName)) return op;

        var operands = op.Operands.ToArray();
        operands[index] = new PdfName(newName);
        return new ContentOperator(op.Name, operands)
        {
            BoundingBox = op.BoundingBox,
            InlineImageData = op.InlineImageData,
        };
    }

    /// <summary>
    /// An inline image's /CS value may name a colour space in the form's
    /// ColorSpace resources (§8.9.5.2). Rewrite it if it was renamed.
    /// </summary>
    private static ContentOperator RewriteInlineImageColorSpace(ContentOperator op, RenameMap rename)
    {
        if (op.Operands.Count == 0 || op.Operands[0] is not PdfDictionary dict) return op;
        if (dict.GetOptional("CS") is not PdfName cs) return op;
        if (!rename.TryGet("ColorSpace", cs.Value, out var newName)) return op;

        var clone = new PdfDictionary();
        foreach (var kvp in dict) clone[kvp.Key] = kvp.Value;
        clone["CS"] = new PdfName(newName);
        return new ContentOperator("BI", new PdfObject[] { clone })
        {
            BoundingBox = op.BoundingBox,
            InlineImageData = op.InlineImageData,
        };
    }

    private static PdfObject? ResolveXObject(PdfDocument doc, PdfDictionary resources, string name)
    {
        // #1040: /Resources /XObject is very often an INDIRECT REFERENCE, not a
        // direct dictionary — it is what Nitro Pro and other real producers
        // emit. GetDictionaryOrNull is a bare `is PdfDictionary` type check
        // with no resolution, so it returned null for those files and every
        // caller concluded the page referenced no Form XObjects at all.
        //
        // The consequence was not a missing feature, it was a silent redaction
        // leak: FlattenOverlapping bailed on its fast path, no form was ever
        // inlined, the glyphs inside forms were never reachable by the remover
        // — and the black rectangle was still drawn over them, so the redaction
        // looked correct and reported success.
        var obj = ResolveXObjectDictionary(doc, resources)?.GetOptional(name);
        return obj != null ? doc.Resolve(obj) : null;
    }

    /// <summary>
    /// The <c>/XObject</c> sub-dictionary of <paramref name="resources"/>,
    /// following an indirect reference. Both #1040 leaks came from doing this
    /// with a bare type check, so it exists once rather than at each call site.
    /// </summary>
    private static PdfDictionary? ResolveXObjectDictionary(PdfDocument doc, PdfDictionary resources)
    {
        var entry = resources.GetOptional("XObject");
        return entry == null ? null : doc.Resolve(entry) as PdfDictionary;
    }

    /// <summary>Per-flatten mutable state: the page, its resources, name allocation.</summary>
    private sealed class Context
    {
        public readonly PdfDocument Doc;
        public readonly PdfDictionary PageResources;
        public bool Changed;

        /// <summary>Object numbers of every inlined form (top-level + nested).</summary>
        public readonly HashSet<int> InlinedFormObjects = new();

        /// <summary>Each top-level inlined form with the forms inside it, and what they draw, placed on the page.</summary>
        public readonly List<(List<PdfStream> Forms, List<ContentOperator> Drawn)> Inlined = new();

        /// <summary>The top-level form being inlined and the forms inside it so far.</summary>
        public readonly List<PdfStream> TopLevelForms = new();

        /// <summary>The forms being inlined right now, outermost to innermost.</summary>
        public readonly HashSet<PdfStream> ActiveForms = new(ReferenceEqualityComparer.Instance);

        /// <summary>Every form inlined so far, and what the repeats of them have cost (#2648).</summary>
        public readonly HashSet<PdfStream> SeenForms = new(ReferenceEqualityComparer.Instance);
        public long RepeatedOperators;

        // Categories already cloned into page-local dicts (so we never mutate
        // a category dictionary shared with an inherited Resources node).
        private readonly HashSet<string> _localized = new();
        private int _counter;

        public Context(PdfPage page)
        {
            Doc = page.Document;
            PageResources = EnsurePageOwnedResources(page);
        }

        public PdfObject? Resolve(PdfObject? o) => o == null ? null : Doc.Resolve(o);

        /// <summary>
        /// Merge <paramref name="source"/>'s rewritable categories into the
        /// page resources, returning the name remapping. A name already
        /// present and pointing at the same object maps to itself; a collision
        /// with a different object gets a fresh unique name.
        /// </summary>
        public RenameMap MergeResources(PdfDictionary source)
        {
            var map = new RenameMap();
            if (ReferenceEquals(source, PageResources)) return map; // top level: identity

            foreach (var category in RewritableCategories)
            {
                var srcCat = Resolve(source.GetOptional(category)) as PdfDictionary;
                if (srcCat == null || srcCat.Count == 0) continue;

                foreach (var key in srcCat.Keys.ToList())
                {
                    var srcVal = srcCat.GetOptional(key.Value);
                    if (srcVal == null) continue;

                    var pageCat = Resolve(PageResources.GetOptional(category)) as PdfDictionary;
                    var existing = pageCat?.GetOptional(key.Value);

                    if (existing == null)
                    {
                        // No collision: copy under the same name.
                        EnsureCategory(category)[key.Value] = srcVal;
                    }
                    else if (SameTarget(existing, srcVal))
                    {
                        // Identical resource already present: reuse the name.
                    }
                    else
                    {
                        // Collision with a different object: allocate a new name.
                        string fresh = UniqueName(category, key.Value);
                        EnsureCategory(category)[fresh] = srcVal;
                        map.Add(category, key.Value, fresh);
                    }
                }
            }
            return map;
        }

        private static bool SameTarget(PdfObject a, PdfObject b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is PdfReference ra && b is PdfReference rb) return ra.Equals(rb);
            return false;
        }

        private PdfDictionary EnsureCategory(string category)
        {
            var cat = Resolve(PageResources.GetOptional(category)) as PdfDictionary;
            if (cat == null)
            {
                cat = new PdfDictionary();
                PageResources[category] = cat;
                _localized.Add(category);
                return cat;
            }
            if (_localized.Add(category))
            {
                // First write to a pre-existing (possibly inherited/shared)
                // category dict: clone it page-local before mutating.
                var local = new PdfDictionary();
                foreach (var kvp in cat) local[kvp.Key] = kvp.Value;
                PageResources[category] = local;
                return local;
            }
            return cat;
        }

        private string UniqueName(string category, string baseName)
        {
            var pageCat = Resolve(PageResources.GetOptional(category)) as PdfDictionary;
            while (true)
            {
                string candidate = $"{baseName}_fx{++_counter}";
                if (pageCat == null || !pageCat.ContainsKey(candidate))
                    return candidate;
            }
        }

        /// <summary>
        /// Return the page's own /Resources, creating a page-local dictionary
        /// (shallow-copying any inherited entries) when the page relies on an
        /// inherited Resources node, so we never mutate a shared parent.
        /// </summary>
        private static PdfDictionary EnsurePageOwnedResources(PdfPage page)
        {
            var own = page.Document.Resolve(page.Dictionary.GetOptional("Resources")!) as PdfDictionary;
            if (own != null) return own;

            var local = new PdfDictionary();
            var inherited = page.Resources;
            if (inherited != null)
                foreach (var kvp in inherited) local[kvp.Key] = kvp.Value;
            page.Dictionary["Resources"] = local;
            return local;
        }
    }

    /// <summary>Per-level resource name remapping, keyed by (category, oldName).</summary>
    private sealed class RenameMap
    {
        private readonly Dictionary<string, Dictionary<string, string>> _byCategory = new();

        public bool IsEmpty => _byCategory.Count == 0;

        public void Add(string category, string oldName, string newName)
        {
            if (!_byCategory.TryGetValue(category, out var inner))
                _byCategory[category] = inner = new Dictionary<string, string>();
            inner[oldName] = newName;
        }

        public bool TryGet(string category, string oldName, out string newName)
        {
            newName = oldName;
            return _byCategory.TryGetValue(category, out var inner) &&
                   inner.TryGetValue(oldName, out newName!);
        }
    }
}
