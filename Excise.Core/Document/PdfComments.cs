using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>The states of the Review model (ISO 32000-2:2020 §12.5.6.3 Table 174).</summary>
public enum PdfReviewState
{
    None,
    Accepted,
    Rejected,
    Cancelled,
    Completed,
}

/// <summary>
/// One comment of a review thread: a markup annotation, its latest review state and the replies
/// to it (<c>/IRT</c>, §12.5.6.2), each with its own.
/// </summary>
public sealed class PdfComment
{
    private readonly List<PdfComment> _replies = new();

    internal PdfComment(PdfAnnotation annotation, PdfAnnotationLocator locator)
    {
        Annotation = annotation;
        Locator = locator;
    }

    /// <summary>The annotation that carries the comment.</summary>
    public PdfAnnotation Annotation { get; }

    /// <summary>Where the annotation is, for finding it again later.</summary>
    public PdfAnnotationLocator Locator { get; }

    /// <summary>The state last set on this comment, by anyone; <see cref="PdfReviewState.None"/> when there is none.</summary>
    public PdfReviewState State { get; private set; }

    /// <summary>Who set <see cref="State"/> (<c>/T</c>); null when the file does not say.</summary>
    public string? StateAuthor { get; private set; }

    private DateTimeOffset? _stateDate;

    /// <summary>The replies to this comment, in document order.</summary>
    public IReadOnlyList<PdfComment> Replies => _replies;

    internal void AddReply(PdfComment reply) => _replies.Add(reply);

    internal void ApplyState(PdfReviewState state, PdfAnnotation carrier)
    {
        var date = carrier.ModDate ?? carrier.CreationDate;
        if (date < _stateDate)
            return;
        _stateDate = date ?? _stateDate;
        State = state;
        StateAuthor = state == PdfReviewState.None ? null : carrier.Author;
    }
}

/// <summary>
/// What a reader's comment list shows (#2372): every markup annotation as review threads, and how
/// many <c>/Redact</c> marks there are, read in one walk of the pages.
/// </summary>
public sealed class PdfCommentInventory
{
    /// <summary>The inventory of no document.</summary>
    public static PdfCommentInventory Empty { get; } = new(Array.Empty<PdfComment>(), 0, false);

    private PdfCommentInventory(IReadOnlyList<PdfComment> comments, int redactMarkCount, bool hasSignaturePictures)
    {
        Comments = comments;
        RedactMarkCount = redactMarkCount;
        HasSignaturePictures = hasSignaturePictures;
    }

    /// <summary>The comments that start a thread, in page order and then document order.</summary>
    public IReadOnlyList<PdfComment> Comments { get; }

    /// <summary>How many <c>/Redact</c> annotations the document carries (§12.5.6.23).</summary>
    public int RedactMarkCount { get; }

    /// <summary>Whether a signature picture is on a page (#2589): there is something to fix in place.</summary>
    internal bool HasSignaturePictures { get; }

    /// <summary>Read <paramref name="document"/>. A page that does not parse contributes nothing.</summary>
    public static PdfCommentInventory Read(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var comments = new List<PdfComment>();
        var redactMarks = 0;
        var signaturePictures = false;
        for (var page = 1; page <= document.PageCount; page++)
        {
            try
            {
                var annotations = document.GetPage(page).GetReviewAnnotations();
                if (annotations.Count == 0)
                    continue;
                redactMarks += annotations.Count(a => a.Annotation.Subtype == PdfAnnotationSubtype.Redact);
                signaturePictures |= annotations.Any(a => PdfSignaturePictures.IsSignaturePicture(a.Annotation));
                ReadThreads(document, page, annotations, comments);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // One damaged page must not hide the comments of the others.
            }
        }

        return new PdfCommentInventory(comments, redactMarks, signaturePictures);
    }

    private static void ReadThreads(
        PdfDocument document,
        int pageNumber,
        IReadOnlyList<(int Index, PdfAnnotation Annotation)> annotations,
        List<PdfComment> roots)
    {
        var byDictionary = new Dictionary<PdfDictionary, PdfAnnotation>(ReferenceEqualityComparer.Instance);
        foreach (var (_, annotation) in annotations)
            byDictionary.TryAdd(annotation.RawDictionary, annotation);

        PdfAnnotation? ParentOf(PdfAnnotation annotation) =>
            annotation.RawDictionary.ResolveDictionary(document, "IRT") is { } parent
            && byDictionary.TryGetValue(parent, out var found)
                ? found
                : null;

        // The nearest listed ancestor: a state chain and a hidden or grouped annotation in between
        // are passed over. A cycle in a damaged file ends the walk.
        PdfAnnotation? ListedAncestorOf(PdfAnnotation annotation)
        {
            var seen = new HashSet<PdfAnnotation>(ReferenceEqualityComparer.Instance) { annotation };
            for (var parent = ParentOf(annotation); parent != null && seen.Add(parent); parent = ParentOf(parent))
                if (IsListed(document, parent, hasParent: ParentOf(parent) != null))
                    return parent;
            return null;
        }

        var listed = new Dictionary<PdfAnnotation, PdfComment>(ReferenceEqualityComparer.Instance);
        foreach (var (index, annotation) in annotations)
            if (IsListed(document, annotation, ParentOf(annotation) != null))
                listed[annotation] = new PdfComment(
                    annotation, new PdfAnnotationLocator(pageNumber, index, annotation.Name));

        foreach (var (_, annotation) in annotations)
        {
            var ancestor = ListedAncestorOf(annotation);
            if (listed.TryGetValue(annotation, out var comment))
            {
                if (ancestor != null && !IsInCycle(annotation, ParentOf))
                    listed[ancestor].AddReply(comment);
                else
                    roots.Add(comment);
            }
            else if (ancestor != null && ReviewStateOf(document, annotation) is { } state)
            {
                listed[ancestor].ApplyState(state, annotation);
            }
        }
    }

    private static bool IsInCycle(PdfAnnotation annotation, Func<PdfAnnotation, PdfAnnotation?> parentOf)
    {
        var seen = new HashSet<PdfAnnotation>(ReferenceEqualityComparer.Instance);
        for (var a = annotation; a != null; a = parentOf(a))
            if (!seen.Add(a))
                return true;
        return false;
    }

    /// <summary>
    /// A markup annotation (Table 171) the reader can see. A state annotation is a property of its
    /// target, a subordinate of a <c>/RT /Group</c> is part of its primary (Table 172), and a
    /// <c>/FileAttachment</c> is a comment only when it says something.
    /// </summary>
    private static bool IsListed(PdfDocument document, PdfAnnotation annotation, bool hasParent)
    {
        if ((annotation.Flags & PdfAnnotationFlags.Hidden) != 0 || IsStateCarrier(annotation))
            return false;
        if (hasParent && annotation.RawDictionary.ResolveName(document, "RT") == "Group")
            return false;
        return annotation.Subtype switch
        {
            PdfAnnotationSubtype.Redact => false,
            PdfAnnotationSubtype.FileAttachment => !string.IsNullOrWhiteSpace(annotation.Contents),
            _ => true,
        };
    }

    internal static bool IsStateCarrier(PdfAnnotation annotation) =>
        annotation.Subtype == PdfAnnotationSubtype.Text
        && annotation.RawDictionary.GetOptional("State") != null;

    /// <summary>The Review state an annotation sets, or null: the Marked model (Table 174) is not a review state.</summary>
    internal static PdfReviewState? ReviewStateOf(PdfDocument document, PdfAnnotation annotation)
    {
        if (!IsStateCarrier(annotation) || annotation.RawDictionary.ResolveString(document, "StateModel") == "Marked")
            return null;
        return annotation.RawDictionary.ResolveString(document, "State") switch
        {
            "None" => PdfReviewState.None,
            "Accepted" => PdfReviewState.Accepted,
            "Rejected" => PdfReviewState.Rejected,
            "Cancelled" => PdfReviewState.Cancelled,
            "Completed" => PdfReviewState.Completed,
            _ => null,
        };
    }

    /// <summary>The subtypes the walk reads; links, widgets and popups are never comments and never parsed.</summary>
    internal static bool IsReviewSubtype(PdfAnnotationSubtype subtype) => subtype is
        PdfAnnotationSubtype.Text or PdfAnnotationSubtype.FreeText or PdfAnnotationSubtype.Line
        or PdfAnnotationSubtype.Square or PdfAnnotationSubtype.Circle
        or PdfAnnotationSubtype.Polygon or PdfAnnotationSubtype.PolyLine
        or PdfAnnotationSubtype.Highlight or PdfAnnotationSubtype.Underline
        or PdfAnnotationSubtype.Squiggly or PdfAnnotationSubtype.StrikeOut
        or PdfAnnotationSubtype.Stamp or PdfAnnotationSubtype.Caret or PdfAnnotationSubtype.Ink
        or PdfAnnotationSubtype.FileAttachment or PdfAnnotationSubtype.Redact;
}
