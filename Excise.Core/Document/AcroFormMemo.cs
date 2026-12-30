using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// The form last read from a document and what it was read from (#2889). Anyone may write to a field's
/// dictionaries directly, so nothing announces a change: <see cref="IsCurrent"/> compares instead.
/// </summary>
internal sealed class AcroFormMemo(PdfAcroForm form, PdfDictionary source, FormReads reads)
{
    public PdfAcroForm Form { get; } = form;

    public bool IsCurrent(PdfDictionary acroForm) =>
        ReferenceEquals(acroForm, source) && reads.AreCurrent();
}

/// <summary>
/// Resolves objects while a form is read and notes each dictionary and array with its number of writes.
/// The number is noted before the object is read, so a write made meanwhile shows as a change.
/// </summary>
internal sealed class FormReads(PdfDocument document)
{
    public PdfDocument Document { get; } = document;

    private readonly int _objectTableChanges = document.ObjectTableChanges;
    private readonly int _pageLoads = document.Pages.LoadCount;
    private readonly Dictionary<PdfDictionary, int> _dictionaries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfArray, int> _arrays = new(ReferenceEqualityComparer.Instance);
    private IReadOnlySet<string>? _xfaMultilineNames;

    /// <summary>The multi-line fields the form's XFA template names (#1898).</summary>
    public IReadOnlySet<string> XfaMultilineNames => _xfaMultilineNames ??= XfaSupport.Current.MultilineFieldNames(Document);

    public PdfObject Resolve(PdfObject obj)
    {
        var resolved = Document.Resolve(obj);
        if (resolved is PdfDictionary dictionary)
            Note(dictionary);
        else if (resolved is PdfArray array)
            _arrays.TryAdd(array, array.MutationCount);
        return resolved;
    }

    public bool TryGetPageNumber(PdfObject? page, out int pageNumber) => Document.TryGetPageNumber(page, out pageNumber);

    public void Note(PdfDictionary dictionary) => _dictionaries.TryAdd(dictionary, dictionary.MutationCount);

    public bool AreCurrent()
    {
        if (Document.ObjectTableChanges != _objectTableChanges || Document.Pages.LoadCount != _pageLoads)
            return false;
        foreach (var (dictionary, writes) in _dictionaries)
        {
            if (dictionary.MutationCount != writes)
                return false;
        }
        foreach (var (array, writes) in _arrays)
        {
            if (array.MutationCount != writes)
                return false;
        }
        // The names are a kept set of their own: the same one comes back while the template is the same.
        return _xfaMultilineNames == null || ReferenceEquals(XfaSupport.Current.MultilineFieldNames(Document), _xfaMultilineNames);
    }
}
