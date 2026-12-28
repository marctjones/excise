using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Interchange;

/// <summary>A comment on a page, found again by its name after the document was saved and read again.</summary>
internal readonly record struct CommentPlace(int PageNumber, string Name);

/// <summary>What importing comments did.</summary>
/// <param name="Added">Every annotation added, the review states too.</param>
/// <param name="Comments">How many of them a reader sees as comments or replies.</param>
/// <param name="AlreadyThere">How many comments the PDF had already.</param>
/// <param name="Problems">What was not imported and why, in sentences for the user.</param>
internal sealed record CommentImportResult(
    IReadOnlyList<CommentPlace> Added, int Comments, int AlreadyThere, IReadOnlyList<string> Problems);

/// <summary>
/// Adds the comments of a data file to a PDF. Only what describes the comment is copied: no action, no
/// script and no link to anything else.
/// </summary>
internal static class CommentImport
{
    internal static CommentImportResult Apply(PdfDocument document, FormsDataFile file)
    {
        var cloner = new PdfObjectCloner(document);
        var cloned = new Dictionary<(int, int), PdfReference>();
        var added = new List<(FormsDataAnnotation From, PdfReference To, string Name)>();
        // By page and by the name in the file: what a reply there answers.
        var byName = new Dictionary<(int, string), PdfReference>();
        var existing = new Dictionary<int, Dictionary<string, PdfAnnotation>>();
        var (missingPage, damaged, orphans, changed, present) = (0, 0, 0, 0, 0);
        var kinds = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var from in file.Annotations)
        {
            var subtype = file.Objects.Resolve(from.Dictionary.GetOptional("Subtype") ?? PdfNull.Instance) is PdfName kind ? kind.Value : "";
            if (KindLeftOut(subtype) is { } leftOut)
            {
                kinds[leftOut] = kinds.GetValueOrDefault(leftOut) + 1;
                continue;
            }
            var page = from.PageIndex + 1;
            if (page < 1 || page > document.PageCount)
            {
                missingPage++;
                continue;
            }
            if (!existing.TryGetValue(page, out var there))
                existing[page] = there = ByName(document, page);

            var nameInFile = Text(file, from, "NM") ?? "";
            var name = nameInFile;
            if (name.Length > 0 && there.TryGetValue(name, out var same))
            {
                if (IsSame(file, from, subtype, same))
                {
                    byName[(page, name)] = PdfAnnotationAuthoring.ReferenceTo(document, page, same.RawDictionary);
                    if (!IsState(file, from))
                        present++;
                    continue;
                }
                changed++;
                name = "";
            }
            if (name.Length == 0 || byName.ContainsKey((page, name)))
                name = CommentNames.New();

            if (Copy(document, page, file, from, name, cloner, cloned) is not { } copy)
            {
                damaged++;
                continue;
            }
            var card = subtype == "Text" && !IsState(file, from) && from.Card is { Width: > 0, Height: > 0 } given ? given : (PdfRectangle?)null;
            var to = PdfAnnotationAuthoring.ListOnPage(document, page, copy, card);
            added.Add((from, to, name));
            if (nameInFile.Length > 0)
                byName.TryAdd((page, nameInFile), to);
        }

        var states = 0;
        var lost = new List<CommentPlace>();
        foreach (var (from, to, name) in added)
        {
            var isState = IsState(file, from);
            states += isState ? 1 : 0;
            if (Text(file, from, "IRT") is not { Length: > 0 } answered)
                continue;
            var page = from.PageIndex + 1;
            var parent = byName.GetValueOrDefault((page, answered))
                ?? (existing[page].TryGetValue(answered, out var there) ? PdfAnnotationAuthoring.ReferenceTo(document, page, there.RawDictionary) : null);
            if (parent != null && parent.ObjectNum != to.ObjectNum)
            {
                var reply = (PdfDictionary)document.Resolve(to);
                reply["IRT"] = parent;
                reply.SetName("RT", file.Objects.Resolve(from.Dictionary.GetOptional("RT") ?? PdfNull.Instance) is PdfName { Value: "Group" } ? "Group" : "R");
            }
            else if (isState)
            {
                lost.Add(new CommentPlace(page, name));
            }
            else
            {
                orphans++;
            }
        }
        if (lost.Count > 0)
            Remove(document, lost);

        var problems = new List<string>();
        void Say(int count, string single, string several)
        {
            if (count > 0)
                problems.Add(count == 1 ? single : $"{count} {several}");
        }
        Say(missingPage, "A comment is for a page this PDF does not have.", "comments are for pages this PDF does not have.");
        foreach (var (kind, count) in kinds)
            problems.Add($"{(count == 1 ? "1 item" : $"{count} items")} not imported: {kind}.");
        Say(damaged, "A comment is damaged and was not imported.", "comments are damaged and were not imported.");
        Say(orphans, "A reply answers a comment that is not there, so it stands alone.", "replies answer comments that are not there, so they stand alone.");
        Say(lost.Count, "A review state belongs to a comment that is not there and was not imported.",
            "review states belong to comments that are not there and were not imported.");
        Say(changed, "A comment in the file differs from the same comment in the PDF. Both are kept.",
            "comments in the file differ from the same comments in the PDF. Both are kept.");
        return new(added.Select(a => new CommentPlace(a.From.PageIndex + 1, a.Name)).Except(lost).ToList(),
            added.Count - states, present, problems);
    }

    /// <summary>Take an import back. Nothing else on the pages is touched.</summary>
    internal static void Remove(PdfDocument document, IReadOnlyList<CommentPlace> places)
    {
        foreach (var page in places.GroupBy(p => p.PageNumber).Where(g => g.Key <= document.PageCount))
        {
            var names = page.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var annotation in document.GetPage(page.Key).GetAnnotations())
                if (annotation.Name is { } name && names.Contains(name))
                    document.RemoveAnnotation(page.Key, annotation);
        }
    }

    /// <summary>What a kind that is not imported is called; null for a comment.</summary>
    private static string? KindLeftOut(string subtype) => subtype switch
    {
        "Text" or "FreeText" or "Line" or "Square" or "Circle" or "Polygon" or "PolyLine" or "Highlight" or "Underline"
            or "Squiggly" or "StrikeOut" or "Stamp" or "Caret" or "Ink" => null,
        "FileAttachment" => "attached files",
        "Link" => "links",
        "Redact" => "redaction marks",
        "Widget" => "form fields",
        "Sound" or "Movie" or "Screen" or "RichMedia" or "3D" => "sound, video and 3D",
        _ => "other annotations",
    };

    private static Dictionary<string, PdfAnnotation> ByName(PdfDocument document, int pageNumber)
    {
        var names = new Dictionary<string, PdfAnnotation>(StringComparer.Ordinal);
        foreach (var (_, annotation) in document.GetPage(pageNumber).GetReviewAnnotations())
            names.TryAdd(CommentNames.Of(annotation, pageNumber), annotation);
        return names;
    }

    private static string? Text(FormsDataFile file, FormsDataAnnotation from, string key) =>
        from.Dictionary.GetOptional(key) is { } value ? (file.Objects.Resolve(value) as PdfString)?.Value : null;

    private static bool IsState(FormsDataFile file, FormsDataAnnotation from) => Text(file, from, "State") != null;

    /// <summary>Line ends differ between FDF, XFDF and the programs that write them.</summary>
    private static bool IsSame(FormsDataFile file, FormsDataAnnotation from, string subtype, PdfAnnotation there)
    {
        static string Lines(string? text) => (text ?? "").ReplaceLineEndings("\n");
        return there.RawDictionary.GetNameOrNull("Subtype") == subtype
            && Lines(Text(file, from, "Contents")) == Lines(there.Contents)
            && Text(file, from, "State") == there.RawDictionary.GetStringOrNull("State");
    }

    /// <summary>The comment as the PDF will hold it; null when it has no place or cannot be copied.</summary>
    private static PdfDictionary? Copy(
        PdfDocument document, int pageNumber, FormsDataFile file, FormsDataAnnotation from, string name,
        PdfObjectCloner cloner, Dictionary<(int, int), PdfReference> cloned)
    {
        var trimmed = new PdfDictionary();
        foreach (var key in PdfAnnotationTransfer.Kept.Append("QuadPoints").Append("M"))
            if (key != "RT" && from.Dictionary.GetOptional(key) is { } value)
                trimmed[key] = value;
        if (trimmed.GetOptional("Rect") is not { } rect || file.Objects.Resolve(rect) is not PdfArray { Count: 4 } sides
            || !sides.Select(file.Objects.Resolve).All(s => s is PdfInteger or PdfReal)
            || !AppearanceImport.TryPrepare(trimmed, file.Objects))
            return null;

        var copy = (PdfDictionary)cloner.CloneObject(file.Objects, trimmed, cloned);
        copy["Type"] = new PdfName("Annot");
        copy["NM"] = PdfString.FromUnicode(name);
        var isState = IsState(file, from);
        const PdfAnnotationFlags state =
            PdfAnnotationFlags.Hidden | PdfAnnotationFlags.Print | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate;
        copy.SetInt("F", (int)(isState ? state
            : (PdfAnnotationFlags)copy.GetInt("F", (int)PdfAnnotationFlags.Print) & ~PdfAnnotationTransfer.Cleared));

        if (from.Dictionary.GetOptional("AP") is { } ap && file.Objects.Resolve(ap) is PdfDictionary looks
            && looks.GetOptional("N") is { } normal && file.Objects.Resolve(normal) is PdfDictionary found
            && (found is not PdfStream form || form.ContainsKey("BBox"))
            && AppearanceImport.TryPrepare(normal, file.Objects))
        {
            var look = cloner.CloneObject(file.Objects, normal, cloned);
            if (document.Resolve(look) is PdfStream && look is not PdfReference)
                look = document.AddIndirectObject(look);
            CutTies(look, document);
            copy["AP"] = new PdfDictionary { ["N"] = look };
        }
        else if (isState || (Text(file, from, "IRT") is { Length: > 0 } && copy.GetNameOrNull("Subtype") == "Text"))
        {
            // Read in the thread it belongs to, not on the page (Table 172).
            copy["AP"] = PdfAnnotationAuthoring.EmptyLook(document, AppearanceImport.Rect(document, copy));
        }
        else
        {
            AppearanceImport.Draw(document, pageNumber, copy);
        }
        return copy;
    }

    /// <summary>Remove what ties an appearance to the document it came from.</summary>
    internal static void CutTies(PdfObject look, PdfDocument document)
    {
        var resolved = document.Resolve(look);
        var forms = resolved is PdfStream one
            ? [one]
            : (resolved as PdfDictionary)?.Values.Select(document.Resolve).OfType<PdfStream>().ToArray() ?? [];
        foreach (var form in forms)
            foreach (var tie in PdfAnnotationTransfer.AppearanceTies)
                form.Remove(tie);
    }
}
