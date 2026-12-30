using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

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
    /// True when any object this page's <c>/Contents</c> names (the stream,
    /// the array, or an array element) is also named by another page's.
    /// Compared by object number, so no other page's stream is loaded. A page
    /// tree that cannot be walked counts as shared: a stream of this page's
    /// own is correct either way.
    /// </summary>
    private bool ContentsSharedWithAnotherPage()
    {
        var mine = ContentsObjectNumbers(_pageDict);
        if (mine.Count == 0) return false;

        try
        {
            foreach (var other in _document.GetPages())
            {
                if (ReferenceEquals(other._pageDict, _pageDict)) continue;
                foreach (var number in ContentsObjectNumbers(other._pageDict))
                    if (mine.Contains(number)) return true;
            }
        }
        catch (PdfParseException ex) when (!ex.IsResourceGuard)
        {
            return true;
        }
        return false;
    }

    private HashSet<int> ContentsObjectNumbers(PdfDictionary pageDict)
    {
        var numbers = new HashSet<int>();
        var contents = pageDict.GetOptional("Contents");
        if (contents is PdfReference reference)
            numbers.Add(reference.ObjectNum);
        // A stream is resolved only to learn it is not an array; nothing is decoded.
        var array = contents as PdfArray
            ?? (contents is PdfReference r && _document.Resolve(r) is PdfArray resolved ? resolved : null);
        if (array != null)
            foreach (var element in array)
                if (element is PdfReference elementRef)
                    numbers.Add(elementRef.ObjectNum);
        return numbers;
    }
}
