using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Attachments;

/// <summary>
/// Finds and removes every embedded file a PDF can carry (#1572). What a
/// redaction does with the files it keeps is
/// <c>Excise.Redaction.AttachedFiles.AttachmentCarrierScrubber</c>'s job.
/// </summary>
/// <remarks>
/// <para><b>Why one walker.</b> Embedded files reach a reader by more routes
/// than the catalog name tree: the catalog's and each page's <c>/AF</c>
/// arrays (§14.13), a <c>/FileAttachment</c> annotation's own <c>/FS</c>
/// (§12.5.6.15), a RichMedia annotation's assets, a Screen or Movie
/// annotation's media clip, a Sound annotation's sound stream, and any other
/// file specification with an <c>/EF</c> entry (a <c>/GoToE</c> or
/// <c>/Launch</c> action, a form XObject's or structure element's
/// <c>/AF</c>). <c>ScrubEmbeddedFiles</c> used to remove only the first two
/// catalog entries and reported "attachments scrubbed" over a file that still
/// carried the rest.</para>
/// <para><b>Detach AND strip.</b> The writer saves only objects reachable from
/// the catalog, so detaching an attachment drops it — unless something else
/// still points at it (a structure element's <c>/OBJR</c> keeps an annotation
/// reachable after it leaves <c>/Annots</c>). Every file specification found
/// therefore also loses its <c>/EF</c>, <c>/RF</c> and <c>/Desc</c> in place,
/// and a final walk of the reachable graph strips any <c>/EF</c> the named
/// routes did not reach.</para>
/// </remarks>
internal static class PdfAttachmentGraph
{
    private static readonly string[] PayloadKeys = { "UF", "F", "DOS", "Mac", "Unix" };

    // Keys a local walk from an annotation must not follow: they lead back to
    // the page, the page tree or other annotations, i.e. the whole document.
    private static readonly HashSet<string> LocalWalkStopKeys = new(StringComparer.Ordinal)
    {
        "P", "Parent", "Popup", "IRT", "Dest", "Next", "Prev", "First", "Last",
    };

    /// <summary>One embedded file and how it is attached.</summary>
    internal sealed class Found
    {
        internal Found(string name, string location, PdfDictionary? fileSpec, PdfStream? payload)
        {
            Name = name;
            Location = location;
            FileSpec = fileSpec;
            Payload = payload;
        }

        internal string Name { get; }
        internal string Location { get; }
        internal PdfDictionary? FileSpec { get; }
        internal PdfStream? Payload { get; }

        /// <summary>The dictionary to strip <see cref="OwnerKey"/> from (a Sound or RichMedia annotation).</summary>
        internal PdfDictionary? Owner { get; init; }
        internal string? OwnerKey { get; init; }

        /// <summary>The 1-based page it is attached to; null for the document or a place without a page.</summary>
        internal int? PageNumber { get; init; }

        /// <summary>The key in the document's <c>/EmbeddedFiles</c> name tree, when listed there (#1582).</summary>
        internal string? NameTreeKey { get; init; }
    }

    // ───────────────────────── enumeration ─────────────────────────

    /// <summary>A file attached to the document as a whole, in its list of files or its <c>/AF</c>.</summary>
    /// <param name="Entry">Its specification as the list holds it, usually a reference.</param>
    /// <param name="Key">Its name in the list; null when only <c>/AF</c> has it.</param>
    /// <param name="IsLocked">Encrypted, with no password given for attachments.</param>
    internal sealed record DocumentFile(string Name, PdfObject Entry, string? Key, bool IsAssociated, bool IsLocked);

    /// <summary>The files attached to the document as a whole, once each. Unlike <see cref="Enumerate"/> it reads no page.</summary>
    internal static List<DocumentFile> OfDocument(PdfDocument document)
    {
        var associated = (document.Catalog.ResolveArray(document, "AF") ?? new PdfArray())
            .Select(entry => (Entry: entry, Spec: document.Resolve(entry) as PdfDictionary)).Where(a => a.Spec != null).ToList();
        var names = ResolveDict(document, document.Catalog.GetOptional("Names"));
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var files = new List<DocumentFile>();
        foreach (var (key, value) in PdfNameTree.Enumerate(document, names?.GetOptional("EmbeddedFiles")))
            Add(value, (document.Resolve(key) as PdfString)?.Value);
        foreach (var (entry, _) in associated)
            Add(entry, null);
        return files;

        void Add(PdfObject entry, string? key)
        {
            if (document.Resolve(entry) is not PdfDictionary spec || !seen.Add(spec) || PayloadOf(document, spec) is not { } payload)
                return;
            files.Add(new(NameOf(document, spec, key), entry, key,
                associated.Exists(a => ReferenceEquals(a.Spec, spec)), document.IsLocked(payload)));
        }
    }

    /// <summary>Every embedded file in <paramref name="document"/>, once each.</summary>
    internal static List<Found> Enumerate(PdfDocument document)
    {
        var found = new List<Found>();
        var specs = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var streams = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        int? onPage = null;

        void AddSpec(PdfDictionary fs, string? key, string location)
        {
            if (!specs.Add(fs)) return;
            var payload = PayloadOf(document, fs);
            if (payload != null && !streams.Add(payload)) return;
            found.Add(new Found(NameOf(document, fs, key), location, fs, payload) { NameTreeKey = key, PageNumber = onPage });
        }

        void AddSpecArray(PdfObject? value, string location)
        {
            if (document.Resolve(value ?? PdfNull.Instance) is not PdfArray array) return;
            foreach (var item in array)
                if (document.Resolve(item) is PdfDictionary fs)
                    AddSpec(fs, null, location);
        }

        var names = ResolveDict(document, document.Catalog.GetOptional("Names"));
        foreach (var (key, value) in PdfNameTree.Enumerate(document, names?.GetOptional("EmbeddedFiles")))
        {
            if (document.Resolve(value) is PdfDictionary fs)
                AddSpec(fs, (document.Resolve(key) as PdfString)?.Value, "document");
        }
        AddSpecArray(names?.GetOptional("AF"), "document (associated file)");
        AddSpecArray(document.Catalog.GetOptional("AF"), "document (associated file)");

        for (var pageNumber = 1; pageNumber <= document.PageCount; pageNumber++)
        {
            var page = document.GetPage(pageNumber);
            onPage = pageNumber;
            AddSpecArray(page.Dictionary.GetOptional("AF"), $"page {pageNumber} (associated file)");

            if (page.Dictionary.ResolveArray(document, "Annots") is not { } annots)
                continue;
            foreach (var annotObj in annots)
            {
                if (document.Resolve(annotObj) is not PdfDictionary annot) continue;
                var subtype = annot.ResolveName(document, "Subtype") ?? "unknown";
                var where = $"page {pageNumber} ({subtype} annotation)";

                switch (subtype)
                {
                    case "FileAttachment":
                        if (ResolveDict(document, annot.GetOptional("FS")) is { } attachedSpec)
                            AddSpec(attachedSpec, null, $"page {pageNumber} (file attachment annotation)");
                        break;
                    case "Sound":
                        if (annot.ResolveStream(document, "Sound") is { } sound
                            && streams.Add(sound))
                        {
                            found.Add(new Found("(sound clip)", where, null, sound)
                            {
                                Owner = annot,
                                OwnerKey = "Sound",
                                PageNumber = onPage,
                            });
                        }
                        break;
                }

                if (subtype is "RichMedia" or "Screen" or "Movie" or "FileAttachment")
                {
                    foreach (var mediaSpec in LocalFileSpecs(document, annot))
                        AddSpec(mediaSpec, null, where);
                }

                AddSpecArray(annot.GetOptional("AF"), $"{where}, associated file");
            }
        }

        onPage = null;

        // Anything the named routes did not reach: actions, form XObject and
        // structure element /AF, and whatever a future producer invents.
        foreach (var fs in ReachableFileSpecs(document))
            AddSpec(fs, null, "elsewhere in the document (an action, form XObject or structure element)");

        return found;
    }

    /// <summary>
    /// True when the annotation plays or carries an embedded file and goes
    /// with it on removal.
    /// </summary>
    private static bool AnnotationCarriesEmbeddedFile(PdfDocument document, PdfDictionary annot)
    {
        switch (annot.ResolveName(document, "Subtype"))
        {
            case "FileAttachment":
            case "RichMedia":
                return true;
            case "Sound":
                return annot.GetOptional("Sound") != null;
            case "Screen":
            case "Movie":
                return LocalFileSpecs(document, annot).Any();
            default:
                return false;
        }
    }

    // ───────────────────────── removal ─────────────────────────

    /// <summary>
    /// Remove every embedded file. <paramref name="undo"/>, when given,
    /// receives one action per mutation; run them in reverse order to restore.
    /// </summary>
    internal static IReadOnlyList<AttachmentRedactionResult> RemoveAll(
        PdfDocument document, List<Action>? undo = null)
    {
        var found = Enumerate(document);

        var names = ResolveDict(document, document.Catalog.GetOptional("Names"));
        if (names != null)
        {
            RemoveKey(names, "EmbeddedFiles", undo);
            RemoveKey(names, "AF", undo);
        }
        RemoveKey(document.Catalog, "AF", undo);

        for (var pageNumber = 1; pageNumber <= document.PageCount; pageNumber++)
        {
            var page = document.GetPage(pageNumber);
            RemoveKey(page.Dictionary, "AF", undo);

            if (page.Dictionary.ResolveArray(document, "Annots") is not { } annots)
                continue;
            for (var i = annots.Count - 1; i >= 0; i--)
            {
                if (document.Resolve(annots[i]) is not PdfDictionary annot) continue;
                RemoveKey(annot, "AF", undo);
                if (!AnnotationCarriesEmbeddedFile(document, annot)) continue;

                var index = i;
                var removed = annots[i];
                annots.RemoveAt(i);
                page.InvalidateTextExtractionCache();
                undo?.Add(() =>
                {
                    annots.Insert(index, removed);
                    page.InvalidateTextExtractionCache();
                });

                // A structure element may still reach the annotation through
                // /OBJR, which keeps it in the saved file. Reduce it to a stub
                // so nothing it carried — its note, its media, its file — is
                // written with it.
                foreach (var key in annot.Keys.Select(k => k.Value).ToList())
                {
                    if (key is not ("Type" or "Subtype" or "Rect"))
                        RemoveKey(annot, key, undo);
                }
            }
        }

        // #2655: found lists each payload once, but several file specifications can share one,
        // and any of them left with its /EF keeps the file.
        var payloads = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        foreach (var spec in found.Select(f => f.FileSpec).OfType<PdfDictionary>().Concat(ReachableFileSpecs(document))
                     .Distinct<PdfDictionary>(ReferenceEqualityComparer.Instance).ToList())
        {
            payloads.UnionWith(EmbeddedStreams(document, spec).Select(s => s.Stream));
            RemoveKey(spec, "EF", undo);
            RemoveKey(spec, "RF", undo);
            RemoveKey(spec, "Desc", undo);
        }
        foreach (var file in found)
        {
            if (file.Payload != null) payloads.Add(file.Payload);
            if (file.Owner != null && file.OwnerKey != null)
                RemoveKey(file.Owner, file.OwnerKey, undo);
        }
        var stillReached = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        if (payloads.Count > 0)
        {
            var reachable = document.ComputeReachableObjects();
            stillReached.UnionWith(payloads.Where(p => p.ObjectNumber is { } n && reachable.Contains(n)));
        }

        document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Attachments);
        if (undo != null)
            undo.Add(() => document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Attachments));

        return found
            .Select(f => f.Payload != null && stillReached.Contains(f.Payload)
                ? new AttachmentRedactionResult(f.Name, SizeOf(document, f), f.Location, AttachmentDisposition.KeptNotClean,
                    "it is no longer listed as an attachment, but something else in the PDF still points to its content")
                : new AttachmentRedactionResult(f.Name, SizeOf(document, f), f.Location, AttachmentDisposition.Removed))
            .ToList();
    }

    /// <summary>
    /// The PDF-portfolio refusal (#1572): a catalog <c>/Collection</c> means
    /// the attachments ARE the document.
    /// </summary>
    internal static void ThrowIfPortfolio(PdfDocument document)
    {
        if (document.Catalog.GetOptional("Collection") != null)
            throw new PdfPortfolioRedactionException();
    }

    // ───────────────────────── helpers ─────────────────────────

    internal static byte[]? DecodedBytes(PdfStream? stream)
    {
        if (stream == null) return null;
        try { return stream.DecodedData; }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return null; }
    }

    internal static long? SizeOf(PdfDocument document, Found file)
    {
        if (file.Payload == null) return null;
        if (ResolveDict(document, file.Payload.GetOptional("Params")) is { } parameters
            && document.Resolve(parameters.GetOptional("Size") ?? PdfNull.Instance) is PdfInteger size
            && size.Value >= 0)
            return size.Value;
        return DecodedBytes(file.Payload)?.Length ?? file.Payload.EncodedData.Length;
    }

    /// <summary>
    /// Every distinct stream a file specification embeds: one per platform key of <c>/EF</c>, and the related
    /// files of <c>/RF</c> (§7.11.4.3), each with a label for a report.
    /// </summary>
    internal static List<(string Label, PdfStream Stream)> EmbeddedStreams(PdfDocument document, PdfDictionary fs)
    {
        var streams = new List<(string, PdfStream)>();
        var seen = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        if (ResolveDict(document, fs.GetOptional("EF")) is { } ef)
            foreach (var key in PayloadKeys)
                if (ef.ResolveStream(document, key) is { } stream && seen.Add(stream))
                    streams.Add(($"{key} version", stream));
        if (ResolveDict(document, fs.GetOptional("RF")) is { } related)
            foreach (var (_, value) in related)
                if (document.Resolve(value) is PdfArray files)
                    foreach (var item in files)
                        if (document.Resolve(item) is PdfStream stream && seen.Add(stream))
                            streams.Add(("related file", stream));
        return streams;
    }

    /// <summary>The reachable file specifications that embed one of <paramref name="fileSpec"/>'s streams, itself included.</summary>
    internal static List<PdfDictionary> SpecsSharingAStream(PdfDocument document, PdfDictionary fileSpec)
    {
        var streams = EmbeddedStreams(document, fileSpec).Select(s => s.Stream).ToHashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        return ReachableFileSpecs(document)
            .Where(fs => EmbeddedStreams(document, fs).Any(s => streams.Contains(s.Stream)))
            .Append(fileSpec).Distinct<PdfDictionary>(ReferenceEqualityComparer.Instance).ToList();
    }

    private static PdfStream? PayloadOf(PdfDocument document, PdfDictionary fs)
    {
        if (ResolveDict(document, fs.GetOptional("EF")) is not { } ef) return null;
        foreach (var key in PayloadKeys)
            if (ef.ResolveStream(document, key) is { } stream)
                return stream;
        return null;
    }

    private static string NameOf(PdfDocument document, PdfDictionary fs, string? key)
    {
        foreach (var k in new[] { "UF", "F" })
            if (document.Resolve(fs.GetOptional(k) ?? PdfNull.Instance) is PdfString s && s.Value.Length > 0)
                return s.Value;
        return string.IsNullOrEmpty(key) ? "(unnamed attachment)" : key;
    }

    internal static PdfDictionary? ResolveDict(PdfDocument document, PdfObject? value)
        => value == null ? null : document.Resolve(value) as PdfDictionary;

    internal static void RemoveKey(PdfDictionary dictionary, string key, List<Action>? undo)
    {
        if (dictionary.GetOptional(key) is not { } value) return;
        dictionary.Remove(key);
        undo?.Add(() => dictionary.Set(key, value));
    }

    /// <summary>File specifications with <c>/EF</c> reachable from an annotation without leaving it.</summary>
    private static IEnumerable<PdfDictionary> LocalFileSpecs(PdfDocument document, PdfDictionary annot)
    {
        var result = new List<PdfDictionary>();
        var visitedObjects = new HashSet<int>();
        var visitedDirect = new HashSet<object>(ReferenceEqualityComparer.Instance);

        void Walk(PdfObject obj, int depth)
        {
            if (depth > 12) return;
            if (obj is PdfReference reference)
            {
                if (!visitedObjects.Add(reference.ObjectNum)) return;
                PdfObject resolved;
                try { resolved = document.Resolve(reference); }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return; }
                Walk(resolved, depth + 1);
                return;
            }
            if (!visitedDirect.Add(obj)) return;

            switch (obj)
            {
                case PdfDictionary dict:
                    var type = dict.ResolveName(document, "Type");
                    if (type is "Page" or "Pages" or "Catalog") return;
                    if (ResolveDict(document, dict.GetOptional("EF")) != null && !ReferenceEquals(dict, annot))
                        result.Add(dict);
                    foreach (var (key, value) in dict)
                    {
                        if (LocalWalkStopKeys.Contains(key.Value)) continue;
                        Walk(value, depth + 1);
                    }
                    break;
                case PdfArray array:
                    foreach (var item in array) Walk(item, depth + 1);
                    break;
            }
        }

        Walk(annot, 0);
        return result;
    }

    /// <summary>Every file specification with <c>/EF</c> reachable from the trailer.</summary>
    private static List<PdfDictionary> ReachableFileSpecs(PdfDocument document)
    {
        var result = new List<PdfDictionary>();
        HashSet<int> reachable;
        try { reachable = document.ComputeReachableObjects(); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return result; }

        var visitedDirect = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Walk(PdfObject obj, int depth)
        {
            // References are separate objects, enumerated by number below.
            if (depth > 64 || obj is PdfReference || !visitedDirect.Add(obj)) return;
            switch (obj)
            {
                case PdfDictionary dict:
                    if (ResolveDict(document, dict.GetOptional("EF")) != null)
                        result.Add(dict);
                    foreach (var (_, value) in dict) Walk(value, depth + 1);
                    break;
                case PdfArray array:
                    foreach (var item in array) Walk(item, depth + 1);
                    break;
            }
        }

        foreach (var objectNumber in reachable.OrderBy(n => n))
        {
            PdfObject obj;
            try { obj = document.GetObject(objectNumber); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { continue; }
            Walk(obj, 0);
        }
        return result;
    }
}
