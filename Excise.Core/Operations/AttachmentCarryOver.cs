using System.Globalization;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Operations;

/// <summary>
/// The files attached to a document as a whole, when pages of it go into another one (#2755). A combined file
/// takes all of them. Files made of some of the pages, and a document pages are inserted into, do not: they can
/// hold the data of pages that were not taken, so the person is told which were left out. A file attached to a
/// page goes where the page goes.
/// </summary>
internal static class AttachmentCarryOver
{
    /// <summary>What to call each file attached to the document as a whole.</summary>
    public static IReadOnlyList<string> NamesIn(PdfDocument document) =>
        [.. PdfAttachmentGraph.OfDocument(document).Select(f => f.Name)];

    /// <summary>
    /// Copies the attachments of <paramref name="source"/> into <paramref name="target"/>. A name that is
    /// taken gets a number, since a program looking for "factur-x.xml" must find the first file's.
    /// </summary>
    /// <returns>The files left out because they are encrypted and no password was given for them.</returns>
    public static IReadOnlyList<string> Copy(
        PdfDocument target, PdfDocument source, PdfObjectCloner cloner, Dictionary<(int, int), PdfReference> clonedRefs)
    {
        var leftOut = new List<string>();
        var files = PdfAttachmentGraph.OfDocument(source);
        if (files.Count == 0)
            return leftOut;

        var taken = PdfAttachmentGraph.OfDocument(target).SelectMany(f => new[] { f.Name, f.Key }).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = PdfAttachmentGraph.ResolveDict(target, target.Catalog.GetOptional("Names"));
        var tree = PdfAttachmentGraph.ResolveDict(target, names?.GetOptional("EmbeddedFiles"));
        var listed = PdfNameTree.Enumerate(target, tree).ToList();
        var associated = target.Resolve(target.Catalog.GetOptional("AF") ?? PdfNull.Instance) as PdfArray ?? new PdfArray();

        foreach (var file in files)
        {
            if (file.IsLocked)
            {
                leftOut.Add(file.Name);
                continue;
            }
            var copy = cloner.CloneObject(source, file.Entry, clonedRefs);
            var reference = copy as PdfReference ?? target.AddIndirectObject(copy);
            var name = Free(file.Name, taken);
            if (name != file.Name && target.Resolve(reference) is PdfDictionary specification)
            {
                specification.SetString("F", name);
                specification.SetString("UF", name);
            }
            // A file only the catalog's /AF names is listed too, so that every reader shows it.
            listed.Add((new PdfString(name), reference));
            if (file.IsAssociated)
                associated.Add(reference);
        }

        if (names == null)
            target.Catalog["Names"] = names = new PdfDictionary();
        if (tree == null)
            names["EmbeddedFiles"] = target.AddIndirectObject(tree = new PdfDictionary());
        PdfNameTree.Rewrite(target, tree, listed);
        if (associated.Count > 0)
            target.Catalog["AF"] = associated;
        target.InvalidateDerivedState(PdfDocumentDerivedStateScope.Attachments);
        return leftOut;
    }

    private static string Free(string name, HashSet<string> taken)
    {
        var free = name;
        for (var n = 2; !taken.Add(free); n++)
            free = string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        return free;
    }
}
