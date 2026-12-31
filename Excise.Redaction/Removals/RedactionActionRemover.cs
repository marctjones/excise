using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Removals;

/// <summary>
/// Removes JavaScript and external-effect actions by walking the reachable graph (#1581, #1586).
/// </summary>
internal static class RedactionActionRemover
{
    /// <summary>Actions whose whole point is to reach outside this document.</summary>
    internal static readonly string[] ExternalActionTypes =
        { "Launch", "SubmitForm", "ImportData", "GoToR", "GoToE" };

    // ───────────────────────── actions ─────────────────────────

    /// <summary>
    /// Remove every removable action reachable from the document, by WALKING
    /// THE OBJECT GRAPH rather than visiting a list of known locations.
    /// </summary>
    /// <remarks>
    /// <para>The enumerate-the-locations approach is what #1581 is: the old
    /// <c>PdfDocumentSanitizer.ScrubJavaScript</c> knew about the document
    /// JavaScript name tree, <c>/OpenAction</c> and the catalog <c>/AA</c>, and
    /// four traps sat in the places it did not know about — a widget's
    /// <c>/AA /K</c>, a widget's <c>/AA /F</c> holding the script as a STREAM,
    /// a non-terminal field's <c>/A</c>, and a link's <c>/Launch /F</c>. A new
    /// location invented by a producer would have made a fifth.</para>
    /// <para>So: every reachable dictionary is asked whether it holds an action
    /// slot (<c>/A</c>, <c>/AA</c>, <c>/OpenAction</c>), and the <c>/Next</c>
    /// chain of each SURVIVING action is pruned too — a kept <c>/GoTo</c>
    /// whose <c>/Next</c> is a script would otherwise run the script.</para>
    /// </remarks>
    /// <param name="keepAttachments">
    /// When true, an embedded file that the REMOVED action was the only route
    /// to is re-anchored on the catalog <c>/AF</c> array instead of being
    /// silently orphaned.
    /// </param>
    /// <remarks>
    /// <para><b>Why the re-anchoring exists.</b> A <c>/GoToE</c> link's
    /// <c>/T</c> target names an embedded file, and dropping the action drops
    /// the only reference to it — so the file falls out of the saved document.
    /// For the default (attachments are removed anyway) that is fine. For a
    /// caller who passed <c>KeepAttachments</c> it is a silent loss of the
    /// thing they explicitly asked to keep: measured on
    /// <c>AttachmentRedactionTests</c>' all-routes fixture, the attachment
    /// report went from 6 files to 5 with nothing saying which one went or
    /// why.</para>
    /// <para>Re-anchoring keeps both promises — the action is gone, the file
    /// is still there and still listed — and it is REPORTED, because moving an
    /// attachment from an action target to a document-level associated file is
    /// a structural change the caller did not ask for.</para>
    /// </remarks>
    internal static (int Scripts, int External, int ReanchoredFiles) RemoveActions(
        PdfDocument document, bool removeScripts, bool removeExternal, bool keepAttachments,
        List<PdfDictionary> reachable)
    {
        int scripts = 0, external = 0;
        // Filespecs reached only through an action we are about to remove.
        var orphanedFileSpecs = new List<PdfObject>();

        void Salvage(PdfDictionary action)
        {
            if (!keepAttachments) return;
            foreach (var spec in RedactionAttachmentAnchor.FileSpecsUnder(document, action))
                orphanedFileSpecs.Add(spec);
        }

        bool Removable(PdfDictionary action, out bool isScript)
        {
            isScript = action.ResolveName(document, "S") == "JavaScript";
            if (isScript) return removeScripts;
            var type = action.ResolveName(document, "S");
            return removeExternal && type != null && ExternalActionTypes.Contains(type, StringComparer.Ordinal);
        }

        void Count(bool isScript) { if (isScript) scripts++; else external++; }

        // A kept action's /Next chain (§12.6.1) — a list or a single action.
        // Walked with a worklist and a visited set, not recursion with a depth
        // cap: the cap used to stop at 33 actions and leave a script further
        // down the chain in place, unreported. The visited set is the cycle
        // guard (an action whose /Next leads back to itself is pruned once).
        var prunedChains = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void PruneNext(PdfDictionary head)
        {
            var pending = new Stack<PdfDictionary>();
            pending.Push(head);
            while (pending.TryPop(out var action))
            {
                if (!prunedChains.Add(action)) continue;
                var next = action.GetOptional("Next");
                if (next == null) continue;
                switch (RedactionObjectGraph.Resolve(document, next))
                {
                    case PdfDictionary single when single.GetOptional("S") != null:
                        if (Removable(single, out var isScript))
                        {
                            Salvage(single);
                            // Drop the rest of the chain with it: the actions after
                            // a removed one were sequenced to run after it, and
                            // re-splicing them would change what the document does
                            // in a way nobody asked for.
                            action.Remove("Next");
                            Count(isScript);
                        }
                        else pending.Push(single);
                        break;

                    case PdfArray array:
                        var keep = new List<PdfObject>();
                        foreach (var item in array)
                        {
                            if (RedactionObjectGraph.Resolve(document, item) is PdfDictionary a && a.GetOptional("S") != null)
                            {
                                if (Removable(a, out var s)) { Salvage(a); Count(s); continue; }
                                pending.Push(a);
                            }
                            keep.Add(item);
                        }
                        if (keep.Count == 0) action.Remove("Next");
                        else if (keep.Count != array.Count) action["Next"] = new PdfArray(keep);
                        break;
                }
            }
        }

        // One action slot: owner[key] is an action, or (for /AA) a dictionary of
        // event name -> action.
        void PruneSlot(PdfDictionary owner, string key, bool isAdditionalActions)
        {
            var value = owner.GetOptional(key);
            if (value == null) return;
            if (RedactionObjectGraph.Resolve(document, value) is not PdfDictionary dict) return;

            if (dict.GetOptional("S") != null)
            {
                // A real action. /OpenAction may instead be a destination
                // ARRAY, which Resolve gives us as PdfArray and we never reach.
                if (Removable(dict, out var isScript)) { Salvage(dict); owner.Remove(key); Count(isScript); }
                else PruneNext(dict);
                return;
            }

            if (!isAdditionalActions) return;

            // #2059: a field that formats its value keeps showing it formatted
            // after its script is gone; the term scrub must still know.
            if (dict.GetOptional("F") != null || dict.GetOptional("K") != null)
                document.RedactionLedger.RecordFormatAction(owner);

            // /AA: §12.6.3 Table 197-200 event names. Prune each slot; drop the
            // dictionary when nothing is left, so no empty /AA survives to look
            // like a document that never had one.
            foreach (var eventKey in dict.Keys.Select(k => k.Value).ToList())
                PruneSlot(dict, eventKey, isAdditionalActions: false);
            if (dict.Count == 0) owner.Remove(key);
        }

        foreach (var dict in reachable)
        {
            PruneSlot(dict, "A", isAdditionalActions: false);
            PruneSlot(dict, "AA", isAdditionalActions: true);
            PruneSlot(dict, "OpenAction", isAdditionalActions: false);
        }

        // The document-level JavaScript name tree (§12.6.4.17 /Names
        // /JavaScript): its VALUES are actions the walk above already removed
        // from their own dictionaries, but the tree still names them. Drop the
        // tree — an empty name tree is not a carrier and not navigation.
        if (removeScripts
            && RedactionObjectGraph.Resolve(document, document.Catalog.GetOptional("Names") ?? PdfNull.Instance)
                is PdfDictionary names
            && names.GetOptional("JavaScript") != null)
        {
            names.Remove("JavaScript");
            scripts++;
            if (names.Count == 0) document.Catalog.Remove("Names");
        }

        return (scripts, external, RedactionAttachmentAnchor.ReanchorOrphanedFiles(document, orphanedFileSpecs));
    }
}
