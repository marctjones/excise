using Excise.Attachments;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Safety;

/// <summary>
/// Looks at the names of attached files. The files themselves are not unpacked, so unlike
/// <see cref="PdfAttachmentGraph.Enumerate"/> it costs nothing in a large document.
/// </summary>
internal sealed class AttachmentCheck(PdfDocument document, SafetyFindings findings)
{
    private readonly HashSet<PdfDictionary> _seen = new(ReferenceEqualityComparer.Instance);

    /// <summary>The files attached to the document as a whole.</summary>
    public void OfDocument()
    {
        var names = document.Catalog.ResolveDictionary(document, "Names");
        foreach (var (_, file) in PdfNameTree.Enumerate(document, names?.GetOptional("EmbeddedFiles")))
            Add(file, page: null);
        AddAll(document.Catalog, page: null);
    }

    public void OfPage(PdfDictionary page, int number) => AddAll(page, number);

    public void OfComment(PdfDictionary comment, int page)
    {
        Add(comment.GetOptional("FS"), page);
        AddAll(comment, page);
    }

    /// <summary>The files associated with a part of the document (ISO 32000-2, 14.13).</summary>
    private void AddAll(PdfDictionary owner, int? page)
    {
        foreach (var file in owner.ResolveArray(document, "AF") ?? new PdfArray())
            Add(file, page);
    }

    /// <summary>Looks at <paramref name="entry"/> if it is a file specification that holds a file, once.</summary>
    public void Add(PdfObject? entry, int? page)
    {
        if (document.ResolveUndecoded(entry ?? PdfNull.Instance) is not PdfDictionary file || file is PdfStream
            || file.ResolveDictionary(document, "EF") == null || !_seen.Add(file))
            return;
        findings.Add(SafetyFindingKind.Attachments, page: page);
        if (OutsideName.OfFile(document, file) is not { } name)
            return;
        if (UnicodeTextSafety.ContainsBidiControl(name))
            findings.Add(SafetyFindingKind.MisleadingAttachmentName, name, page);
        else if (OutsideName.IsProgram(name))
            findings.Add(SafetyFindingKind.AttachedProgram, name, page);
    }
}
