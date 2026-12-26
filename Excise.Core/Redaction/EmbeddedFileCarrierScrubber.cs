using System.Text;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Removes an embedded file whose bytes, name or description hold a term (#1151, #1428, #1852).</summary>
internal static class EmbeddedFileCarrierScrubber
{
    /// <summary>
    /// #1151 — an embedded file is a whole-binary carrier: you cannot surgically
    /// cut a term out of arbitrary bytes without risking corruption, so the safe
    /// action (the carrier policy: under-redaction over fidelity) is to REMOVE
    /// the attachment whose content contains the term — and ONLY that one, not
    /// every attachment. Matches on the decoded content, so an unrelated
    /// attachment survives.
    /// </summary>
    /// <remarks>
    /// ⚠️ <see cref="CarrierScrubMode.Strip"/> and
    /// <see cref="CarrierScrubMode.RemoveWhole"/> are the SAME thing here, and
    /// that is a property of the carrier, not a silent downgrade: an attachment
    /// is opaque bytes plus its name and description — there is no substring to
    /// cut without risking corruption, so a hit always removes the whole file.
    /// <see cref="CarrierScrubMode.ReportOnly"/> detects and leaves it.
    /// </remarks>
    internal static bool ScrubEmbeddedFiles(PdfDocument document, CarrierScrub scrub)
    {
        var files = document.GetEmbeddedFiles();
        if (files.Count == 0) return false;
        var tree = document.Resolve(document.Catalog?.GetOptional("Names") ?? PdfNull.Instance) is PdfDictionary names
            ? document.Resolve(names.GetOptional("EmbeddedFiles") ?? PdfNull.Instance) as PdfDictionary
            : null;

        var remove = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var f in files)
        {
            var hit = false;
            if (f.Bytes is { Length: > 0 } bytes)
            {
                var latin1 = Encoding.Latin1.GetString(bytes);
                var utf8 = Encoding.UTF8.GetString(bytes);
                hit = scrub.Hits(latin1) || scrub.Hits(utf8);
            }
            // #1428: the payload wasn't the only carrier -- an attachment whose
            // /Desc or filename (/F, /UF, read via FileName) carries the term but
            // whose bytes don't was never flagged for removal at all, regardless
            // of whether it came from the catalog or an annotation's own /FS.
            if (!hit && !string.IsNullOrEmpty(f.Description))
                hit = scrub.Hits(f.Description);
            if (!hit && !string.IsNullOrEmpty(f.FileName))
                hit = scrub.Hits(f.FileName);
            if (hit)
                remove.Add(f.RawDictionary);
        }
        // #1852: the /EmbeddedFiles key names the attachment as much as /UF does.
        foreach (var (key, value) in PdfNameTree.Enumerate(document, tree))
            if (document.Resolve(value) is PdfDictionary fs && document.Resolve(key) is PdfString name && scrub.Hits(name.Value))
                remove.Add(fs);
        if (remove.Count == 0) return false;
        if (scrub.Mode == CarrierScrubMode.ReportOnly) return false;   // hit recorded, file kept

        var changed = false;
        if (tree != null)
            changed |= FilterEmbeddedFileTree(document, tree, remove);

        changed |= FilterAssociatedFiles(document, document.Catalog, remove);
        for (var p = 1; p <= document.PageCount; p++)
        {
            var page = document.GetPage(p);
            changed |= FilterAssociatedFiles(document, page.Dictionary, remove);
            // #1428: a /FileAttachment annotation's /FS is not reachable from
            // /Names/EmbeddedFiles or /AF at all -- it can only be removed by
            // dropping the annotation that owns it. An attachment can't be
            // half-removed (its description/filename/bytes are one carrier), so
            // this removes the whole annotation, matching how
            // InteractiveRedactionScrubber.RemoveIntersectingAnnotations treats
            // a matched annotation elsewhere in this pipeline.
            changed |= FilterAnnotationFileAttachments(document, page.Dictionary, remove);
        }
        return changed;
    }

    // Remove /FileAttachment annotations whose /FS resolves into `remove` from a
    // page's /Annots array (§12.5.6.15) -- the whole annotation, since a file
    // attachment can't be partially scrubbed.
    internal static bool FilterAnnotationFileAttachments(PdfDocument document, PdfDictionary pageDict, HashSet<PdfDictionary> remove)
    {
        if (document.Resolve(pageDict.GetOptional("Annots") ?? PdfNull.Instance) is not PdfArray annots)
            return false;

        var changed = false;
        for (var i = annots.Count - 1; i >= 0; i--)
        {
            if (document.Resolve(annots[i]) is not PdfDictionary annot)
                continue;
            if (annot.GetNameOrNull("Subtype") != "FileAttachment")
                continue;
            if (document.Resolve(annot.GetOptional("FS") ?? PdfNull.Instance) is not PdfDictionary fs || !remove.Contains(fs))
                continue;

            annots.RemoveAt(i);
            changed = true;
        }
        return changed;
    }

    // Remove (name, filespec) pairs whose resolved filespec is in `remove` from a
    // /Names/EmbeddedFiles name tree. The rewrite also drops each /Limits, which
    // repeated the removed key (#1852).
    internal static bool FilterEmbeddedFileTree(PdfDocument document, PdfDictionary root, HashSet<PdfDictionary> remove)
    {
        var pairs = PdfNameTree.Enumerate(document, root).ToList();
        var kept = pairs.Where(p => !(document.Resolve(p.Value) is PdfDictionary fs && remove.Contains(fs))).ToList();
        if (kept.Count == pairs.Count) return false;
        PdfNameTree.Rewrite(document, root, kept);
        return true;
    }

    // Remove matching filespecs from an /AF (associated files) array (§7.7.4).
    internal static bool FilterAssociatedFiles(PdfDocument document, PdfDictionary? owner, HashSet<PdfDictionary> remove)
    {
        if (owner == null || document.Resolve(owner.GetOptional("AF") ?? PdfNull.Instance) is not PdfArray af)
            return false;
        var kept = new PdfArray();
        var changed = false;
        foreach (var e in af)
        {
            if (document.Resolve(e) is PdfDictionary fs && remove.Contains(fs)) { changed = true; continue; }
            kept.Add(e);
        }
        if (changed) owner.Set("AF", kept);
        return changed;
    }
}
