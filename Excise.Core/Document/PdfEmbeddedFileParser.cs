using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Parser for document-level embedded files (PDF 2.0 §7.7).
/// Walks the /Catalog/Names/EmbeddedFiles name tree (or legacy /Catalog/Names/AF array
/// and /Catalog/AF) to extract file specifications for portfolio and associated files.
/// </summary>
internal static class PdfEmbeddedFileParser
{
    /// <summary>
    /// Parse all embedded files from the document catalog.
    /// Checks /Catalog/Names/EmbeddedFiles (PDF 2.0 name tree) first,
    /// then falls back to legacy /Catalog/Names/AF and /Catalog/AF arrays.
    /// Returns empty list if no embedded files are found.
    /// </summary>
    public static IReadOnlyList<PdfEmbeddedFile> ParseEmbeddedFiles(PdfDocument doc)
    {
        var result = new List<PdfEmbeddedFile>();

        // Try modern PDF 2.0: /Catalog/Names/EmbeddedFiles name tree
        var names = doc.Resolve(doc.Catalog.GetOptional("Names") ?? PdfNull.Instance) as PdfDictionary;
        foreach (var (key, value) in PdfNameTree.Enumerate(doc, names?.GetOptional("EmbeddedFiles")))
        {
            if (key is PdfString name
                && doc.Resolve(value) is PdfDictionary fsDict
                && ParseFileSpecification(doc, fsDict, name.Value) is { } file)
                result.Add(file);
        }
        var foundCatalogLevel = result.Count > 0;

        // Fall back to legacy PDF 1.7: /Catalog/Names/AF array or /Catalog/AF array
        // These are less common but still valid per PDF 2.0 §7.7.4. Only tried when
        // the modern tree found nothing -- an /AF array conventionally just POINTS
        // BACK at entries already reachable from /Names/EmbeddedFiles (§14.13), so
        // walking it too would double-count them.
        if (!foundCatalogLevel)
        {
            var afObj = names?.GetOptional("AF") ?? doc.Catalog.GetOptional("AF");

            if (afObj != null && doc.Resolve(afObj) is PdfArray afArray)
            {
                foreach (var fsObj in afArray)
                {
                    if (doc.Resolve(fsObj) is PdfDictionary fsDict)
                    {
                        // For legacy arrays, we don't have explicit names, so use a generated name.
                        var name = $"_AF_{result.Count}";
                        var file = ParseFileSpecification(doc, fsDict, name);
                        if (file != null)
                            result.Add(file);
                    }
                }
            }
        }

        // A /FileAttachment annotation carries its OWN /FS directly (§12.5.6.15) —
        // it is never registered in /Catalog/Names/EmbeddedFiles or /AF, so neither
        // walk above can see it, and (unlike that pair) it is NOT an either/or with
        // catalog-level attachments -- a document can have both, so this always
        // runs, regardless of what was found above. Before this, GetEmbeddedFiles()
        // (and therefore ScrubEmbeddedFiles, HasEmbeddedFiles, and the attachments
        // panel) had no visibility into an annotation-only attachment at all -- its
        // description, filename, and payload bytes all survived redaction undetected.
        WalkAnnotationFileAttachments(doc, result);

        return result;
    }

    private static void WalkAnnotationFileAttachments(PdfDocument doc, List<PdfEmbeddedFile> result)
    {
        for (var pageIndex = 1; pageIndex <= doc.PageCount; pageIndex++)
        {
            var page = doc.GetPage(pageIndex);
            if (doc.Resolve(page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is not PdfArray annots)
                continue;

            foreach (var annotObj in annots)
            {
                if (doc.Resolve(annotObj) is not PdfDictionary annot)
                    continue;
                if (annot.GetNameOrNull("Subtype") != "FileAttachment")
                    continue;
                if (doc.Resolve(annot.GetOptional("FS") ?? PdfNull.Instance) is not PdfDictionary fsDict)
                    continue;

                var name = $"_Annotation_{pageIndex}_{result.Count}";
                var file = ParseFileSpecification(doc, fsDict, name);
                if (file != null)
                    result.Add(file with { PageNumber = pageIndex });
            }
        }
    }

    /// <summary>
    /// Parse a single file specification dictionary (§7.11.2 / §7.7).
    /// The FS dict may contain /UF (Unicode filename), /F (legacy filename), /EF (embedded file stream),
    /// /Desc (description), and other metadata.
    /// Returns null if the file specification cannot be parsed.
    /// </summary>
    internal static PdfEmbeddedFile? ParseFileSpecification(
        PdfDocument doc,
        PdfDictionary fsDict,
        string name)
    {
        // /UF preferred (Unicode), /F is legacy 7-bit/PDFDocEncoded.
        var fileName = fsDict.GetStringOrNull("UF") ?? fsDict.GetStringOrNull("F");

        // /Desc (description)
        var description = fsDict.GetStringOrNull("Desc");

        // Try to extract the embedded file stream from /EF
        byte[]? bytes = null;
        string? mimeType = null;
        DateTimeOffset? creationDate = null;
        DateTimeOffset? modDate = null;

        if (fsDict.GetOptional("EF") is { } efObj && doc.Resolve(efObj) is PdfDictionary ef)
        {
            // /EF /F (legacy) or /UF (PDF 2.0) → embedded-file stream
            var fileStreamObj = ef.GetOptional("F") ?? ef.GetOptional("UF");
            // #2932: decoded below, outside the lock every other reader of the document waits for.
            if (fileStreamObj != null && doc.ResolveUndecoded(fileStreamObj) is PdfStream stream)
            {
                try { bytes = doc.IsLocked(stream) ? null : stream.DecodedData; }
                catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex)) { bytes = null; }

                mimeType = stream.GetNameOrNull("Subtype");

                // Extract creation/mod dates from /Params
                if (stream.GetOptional("Params") is { } paramsObj && doc.Resolve(paramsObj) is PdfDictionary paramsDict)
                {
                    creationDate = PdfDate.Parse(paramsDict.GetStringOrNull("CreationDate"));
                    modDate = PdfDate.Parse(paramsDict.GetStringOrNull("ModDate"));
                }
            }
        }

        return new PdfEmbeddedFile(
            name: name,
            fileName: fileName,
            description: description,
            bytes: bytes,
            mimeType: mimeType,
            creationDate: creationDate,
            modDate: modDate,
            rawDictionary: fsDict);
    }
}
