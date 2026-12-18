using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// #2166: copy-on-write for page content that another page also draws.
/// </summary>
/// <remarks>
/// Two pages may name the same <c>/Contents</c> stream, the same array, or
/// arrays that share elements (ISO 32000-2 §7.7.3.3 does not forbid it). Writing
/// one page's edit into the shared object made it the other page's content too:
/// a box redaction on page 1 removed page 2's unmarked text, and a term
/// redaction on page 2 then judged letters read from bytes page 1 had already
/// rewritten. A page that writes shared content gets objects of its own instead,
/// so each page's output is its own input minus its own delta. The shared
/// original stays only as long as another page still draws it; the writer saves
/// only reachable objects.
/// </remarks>
public partial class PdfPage
{
    /// <summary>
    /// True when any object this page's <c>/Contents</c> resolves through (the
    /// stream, the array, or an array element) is also in another page's.
    /// </summary>
    private bool ContentsSharedWithAnotherPage()
    {
        var mine = ContentsObjects(_pageDict);
        if (mine.Count == 0) return false;

        foreach (var other in _document.GetPages())
        {
            if (ReferenceEquals(other._pageDict, _pageDict)) continue;
            foreach (var obj in ContentsObjects(other._pageDict))
                if (mine.Contains(obj)) return true;
        }
        return false;
    }

    private HashSet<PdfObject> ContentsObjects(PdfDictionary pageDict)
    {
        var objects = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var contents = pageDict.GetOptional("Contents");
        if (contents == null) return objects;

        var resolved = _document.Resolve(contents);
        if (resolved == null) return objects;
        objects.Add(resolved);
        if (resolved is PdfArray array)
        {
            foreach (var element in array)
                if (_document.Resolve(element) is PdfStream stream)
                    objects.Add(stream);
        }
        return objects;
    }
}
