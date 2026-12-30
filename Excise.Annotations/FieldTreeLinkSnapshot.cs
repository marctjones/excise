using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Annotations;

/// <summary>
/// The form-side lists that name a widget (and the fields above it): the arrays of
/// <c>/AcroForm /Fields</c>, each field's <c>/Kids</c>, and <c>/AcroForm /CO</c>, as they were before
/// the widget was deleted (#2015).
/// </summary>
/// <remarks>
/// A save cuts every reference to a deleted annotation (#2012), including its place in the field
/// tree, and a field left without a widget goes with it. Undoing the delete puts the widget back on
/// its page; without this it stays out of the field tree, an orphan widget that other readers do not
/// list as a field. <see cref="Restore"/> puts each captured list back exactly as it was (order
/// included), so it is the inverse of the cut whether or not a save happened in between. Only lists
/// that name the widget or one of its ancestor fields are captured, so the cost is one walk of the
/// field tree per deleted widget.
/// </remarks>
internal sealed class FieldTreeLinkSnapshot
{
    private readonly PdfDocument _document;
    private readonly List<(PdfArray Array, int? Owner, PdfObject[] Items)> _lists;

    private FieldTreeLinkSnapshot(PdfDocument document, List<(PdfArray, int?, PdfObject[])> lists)
    {
        _document = document;
        _lists = lists;
    }

    /// <summary>Number of lists captured; zero when the annotation is not a form widget.</summary>
    internal int ListCount => _lists.Count;

    /// <summary>
    /// Capture the lists that name <paramref name="annotation"/> (a page annotation dictionary) or a
    /// field above it. Call before the annotation is removed.
    /// </summary>
    internal static FieldTreeLinkSnapshot Capture(PdfDocument document, PdfDictionary annotation)
    {
        var lists = new List<(PdfArray, int?, PdfObject[])>();
        var snapshot = new FieldTreeLinkSnapshot(document, lists);

        var chain = FieldTree.SelfAndAbove(document.Resolve, annotation)
            .Select(document.GetReferenceTo).OfType<PdfReference>().Select(reference => reference.ObjectNum).ToHashSet();
        if (chain.Count == 0)
            return snapshot;

        foreach (var (items, owner, _) in FieldTree.Lists(document, "Fields", "CO"))
        {
            if (items.Any(item => item is PdfReference reference && chain.Contains(reference.ObjectNum)))
                lists.Add((items, owner, items.ToArray()));
        }
        return snapshot;
    }

    /// <summary>Put every captured list back as it was.</summary>
    internal void Restore()
    {
        var edited = new HashSet<int>();
        foreach (var (array, owner, items) in _lists)
        {
            while (array.Count > 0)
                array.RemoveAt(array.Count - 1);
            foreach (var item in items)
                array.Add(item);
            if (owner is { } number)
                edited.Add(number);
        }

        // An edit inside an array nested in a parsed dictionary does not clear that dictionary's
        // pristine flag, and the object store may evict a pristine object and re-parse the original:
        // re-register each owner, as the scrub that cut these references did.
        foreach (var number in edited)
            _document.ReplaceIndirectObject(number, _document.GetObject(number));
    }
}
