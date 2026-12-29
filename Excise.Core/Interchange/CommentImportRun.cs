using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Interchange;

/// <summary>
/// One import of comments into a PDF: <see cref="Add"/> each comment of the file, then <see cref="LinkReplies"/>,
/// because a reply can come before the comment it answers, then <see cref="Finish"/>.
/// </summary>
internal sealed class CommentImportRun(PdfDocument document, FormsDataFile file)
{
    private readonly PdfDocument _document = document;
    private readonly FormsDataFile _file = file;
    private readonly PdfObjectCloner _cloner = new(document);
    private readonly Dictionary<(int, int), PdfReference> _cloned = [];
    private readonly List<AddedComment> _added = [];
    /// <summary>By page and by the name in the file: what a reply there answers.</summary>
    private readonly Dictionary<(int Page, string Name), PdfReference> _byName = [];
    /// <summary>The comments each page had before the import, by name.</summary>
    private readonly Dictionary<int, Dictionary<string, PdfAnnotation>> _existing = [];
    /// <summary>Review states that found no comment to belong to.</summary>
    private readonly List<CommentPlace> _lost = [];
    private readonly CommentImportProblems _problems = new();
    private int _alreadyThere;

    /// <param name="From">The comment in the file.</param>
    /// <param name="To">The annotation made from it.</param>
    /// <param name="Name">The annotation's name, which can differ from the one in the file.</param>
    private readonly record struct AddedComment(FormsDataAnnotation From, PdfReference To, string Name)
    {
        internal CommentPlace Place => new(From.PageIndex + 1, Name);
    }

    internal void Add(FormsDataAnnotation from)
    {
        var subtype = NameOf(from, "Subtype") ?? "";
        if (KindLeftOut(subtype) is { } leftOut)
        {
            _problems.LeftOut(leftOut);
            return;
        }
        var page = from.PageIndex + 1;
        if (page < 1 || page > _document.PageCount)
        {
            _problems.MissingPages++;
            return;
        }

        // Read even for a comment without a name: the page must not have the import's own comments yet.
        var existing = Existing(page);
        var nameInFile = Text(from, "NM") ?? "";
        var known = nameInFile.Length > 0 ? existing.GetValueOrDefault(nameInFile) : null;
        if (known != null && IsSame(from, subtype, known))
        {
            _byName[(page, nameInFile)] = PdfAnnotationAuthoring.ReferenceTo(_document, page, known.RawDictionary);
            _alreadyThere += IsState(from) ? 0 : 1;
            return;
        }
        if (known != null)
            _problems.Changed++;

        var isFree = nameInFile.Length > 0 && known == null && !_byName.ContainsKey((page, nameInFile));
        var name = isFree ? nameInFile : CommentNames.New();
        if (Copy(page, from, name) is not { } copy)
        {
            _problems.Damaged++;
            return;
        }
        var to = PdfAnnotationAuthoring.ListOnPage(_document, page, copy, CardOf(from, subtype));
        _added.Add(new(from, to, name));
        if (nameInFile.Length > 0)
            _byName.TryAdd((page, nameInFile), to);
    }

    /// <summary>
    /// Tie each reply and review state to its comment. A reply without one stands alone; a review state
    /// without one says nothing, so it is taken out again.
    /// </summary>
    internal void LinkReplies()
    {
        foreach (var comment in _added)
        {
            if (Text(comment.From, "IRT") is not { Length: > 0 } answered)
                continue;
            if (Answered(comment.Place.PageNumber, answered) is { } parent && parent.ObjectNum != comment.To.ObjectNum)
            {
                var reply = (PdfDictionary)_document.Resolve(comment.To);
                reply["IRT"] = parent;
                reply.SetName("RT", NameOf(comment.From, "RT") == "Group" ? "Group" : "R");
            }
            else if (IsState(comment.From))
            {
                _lost.Add(comment.Place);
            }
            else
            {
                _problems.Orphans++;
            }
        }
        if (_lost.Count > 0)
            CommentImport.Remove(_document, _lost);
    }

    internal CommentImportResult Finish()
    {
        _problems.LostStates = _lost.Count;
        return new(_added.Select(a => a.Place).Except(_lost).ToList(),
            _added.Count(a => !IsState(a.From)), _alreadyThere, _problems.Sentences());
    }

    /// <summary>The comment a reply names: one of the file's first, then one the page had.</summary>
    private PdfReference? Answered(int page, string name) =>
        _byName.GetValueOrDefault((page, name))
        ?? (Existing(page).TryGetValue(name, out var there)
            ? PdfAnnotationAuthoring.ReferenceTo(_document, page, there.RawDictionary) : null);

    /// <summary>The page's own comments by name. The first call has to come before a comment is added to the page.</summary>
    private Dictionary<string, PdfAnnotation> Existing(int page)
    {
        if (!_existing.TryGetValue(page, out var names))
            _existing[page] = names = ByName(_document, page);
        return names;
    }

    /// <summary>Where the comment's window goes. Only a note that is shown as one has it.</summary>
    private PdfRectangle? CardOf(FormsDataAnnotation from, string subtype) =>
        subtype == "Text" && !IsState(from) && from.Card is { Width: > 0, Height: > 0 } card ? card : null;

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

    private string? Text(FormsDataAnnotation from, string key) =>
        from.Dictionary.GetOptional(key) is { } value ? (_file.Objects.Resolve(value) as PdfString)?.Value : null;

    private string? NameOf(FormsDataAnnotation from, string key) =>
        from.Dictionary.GetOptional(key) is { } value ? (_file.Objects.Resolve(value) as PdfName)?.Value : null;

    private bool IsState(FormsDataAnnotation from) => Text(from, "State") != null;

    /// <summary>Line ends differ between FDF, XFDF and the programs that write them.</summary>
    private bool IsSame(FormsDataAnnotation from, string subtype, PdfAnnotation there)
    {
        static string Lines(string? text) => (text ?? "").ReplaceLineEndings("\n");
        return there.RawDictionary.GetNameOrNull("Subtype") == subtype
            && Lines(Text(from, "Contents")) == Lines(there.Contents)
            && Text(from, "State") == there.RawDictionary.GetStringOrNull("State");
    }

    /// <summary>The comment as the PDF will hold it; null when it has no place or cannot be copied.</summary>
    private PdfDictionary? Copy(int pageNumber, FormsDataAnnotation from, string name)
    {
        var trimmed = new PdfDictionary();
        foreach (var key in PdfAnnotationTransfer.Kept.Append("QuadPoints").Append("M"))
            if (key != "RT" && from.Dictionary.GetOptional(key) is { } value)
                trimmed[key] = value;
        if (trimmed.GetOptional("Rect") is not { } rect || _file.Objects.Resolve(rect) is not PdfArray { Count: 4 } sides
            || !sides.Select(_file.Objects.Resolve).All(s => s is PdfInteger or PdfReal)
            || !AppearanceImport.TryPrepare(trimmed, _file.Objects))
            return null;

        var copy = (PdfDictionary)_cloner.CloneObject(_file.Objects, trimmed, _cloned);
        copy["Type"] = new PdfName("Annot");
        copy["NM"] = PdfString.FromUnicode(name);
        var isState = IsState(from);
        const PdfAnnotationFlags state =
            PdfAnnotationFlags.Hidden | PdfAnnotationFlags.Print | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate;
        copy.SetInt("F", (int)(isState ? state
            : (PdfAnnotationFlags)copy.GetInt("F", (int)PdfAnnotationFlags.Print) & ~PdfAnnotationTransfer.Cleared));

        GiveLook(pageNumber, from, copy, isState);
        return copy;
    }

    /// <summary>The look the file gives the comment, when it can be taken over; otherwise one of our own.</summary>
    private void GiveLook(int pageNumber, FormsDataAnnotation from, PdfDictionary copy, bool isState)
    {
        if (from.Dictionary.GetOptional("AP") is { } ap && _file.Objects.Resolve(ap) is PdfDictionary looks
            && looks.GetOptional("N") is { } normal && _file.Objects.Resolve(normal) is PdfDictionary found
            && (found is not PdfStream form || form.ContainsKey("BBox"))
            && AppearanceImport.TryPrepare(normal, _file.Objects))
        {
            var look = _cloner.CloneObject(_file.Objects, normal, _cloned);
            if (_document.Resolve(look) is PdfStream && look is not PdfReference)
                look = _document.AddIndirectObject(look);
            CommentImport.CutTies(look, _document);
            copy["AP"] = new PdfDictionary { ["N"] = look };
        }
        else if (isState || (Text(from, "IRT") is { Length: > 0 } && copy.GetNameOrNull("Subtype") == "Text"))
        {
            // Read in the thread it belongs to, not on the page (Table 172).
            copy["AP"] = PdfAnnotationAuthoring.EmptyLook(_document, AppearanceImport.Rect(_document, copy));
        }
        else
        {
            AppearanceImport.Draw(_document, pageNumber, copy);
        }
    }
}
