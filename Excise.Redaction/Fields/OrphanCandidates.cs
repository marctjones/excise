using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fields;

/// <summary>
/// The objects a scrub may leave unreachable. Whatever is about to be cut from a field or a page is
/// watched first, while it can still be walked; when the scrub is done, what nothing else holds is freed.
/// </summary>
internal sealed class OrphanCandidates
{
    private readonly PdfDocument _document;
    private readonly HashSet<int> _objectNumbers = new();

    public OrphanCandidates(PdfDocument document) => _document = document;

    /// <summary>Watch <paramref name="obj"/> and every object it leads to.</summary>
    public void Watch(PdfObject? obj)
    {
        if (obj != null)
            Collect(obj, new HashSet<int>());
    }

    private void Collect(PdfObject obj, HashSet<int> visited)
    {
        switch (obj)
        {
            case PdfReference reference:
                if (!visited.Add(reference.ObjectNum))
                    return;

                _objectNumbers.Add(reference.ObjectNum);
                try
                {
                    Collect(_document.GetObject(reference), visited);
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                {
                    // An object that will not load cannot be walked further. The
                    // candidates only decide what the in-memory store drops
                    // early: the writer ships what is reachable from the trailer,
                    // so a candidate missed here is still unreachable in the file.
                }
                break;

            case PdfStream stream:
                foreach (var value in stream.Values)
                    Collect(value, visited);
                break;

            case PdfDictionary dictionary:
                foreach (var value in dictionary.Values)
                    Collect(value, visited);
                break;

            case PdfArray array:
                foreach (var value in array)
                    Collect(value, visited);
                break;
        }
    }

    /// <summary>Free the watched objects that nothing reaches any more.</summary>
    public void FreeUnreachable()
    {
        if (_objectNumbers.Count == 0) return;
        HashSet<int> reachable;
        try { reachable = _document.ComputeReachableObjects(); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Pruning is a tidy-up of the in-memory store; the save path computes
            // its own reachability, so an orphan left here is not written.
            return;
        }

        foreach (var objectNumber in _objectNumbers)
        {
            if (!reachable.Contains(objectNumber))
                _document.RemoveObject(objectNumber);
        }
    }
}
