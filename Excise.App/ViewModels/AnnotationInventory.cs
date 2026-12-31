using System;
using System.Threading.Tasks;
using Excise.Annotations;
using Excise.App.Services;
using Excise.Core.Document;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// What one walk of the open document's annotations tells the window (<see cref="PdfCommentInventory"/>):
/// how many unapplied <c>/Redact</c> marks there are, for the notice that reports them (#1021, #2077),
/// and the comments, for the pane that lists them (#2372).
/// </summary>
internal sealed class AnnotationInventory : ViewModelBase
{
    private readonly PdfDocumentService _documentService;
    private int _version;

    public AnnotationInventory(PdfDocumentService documentService)
    {
        _documentService = documentService;
    }

    /// <summary>The comments were read again; the pane lists them.</summary>
    internal event EventHandler<IReadOnlyList<PdfComment>>? CommentsRead;

    private int _redactMarkCount;

    /// <summary>
    /// How many <c>/Redact</c> annotations the open document carries — regions
    /// somebody has MARKED for redaction but not applied (§12.5.6.23).
    /// </summary>
    /// <remarks>
    /// ⚠️ Reported, never acted on (#1021). A <c>/Redact</c> annotation is an
    /// instruction to a processor, and applying somebody else's marks is
    /// destructive and irreversible — excise will not do it silently or
    /// otherwise. Surfacing the count is the "surface, don't guess" carrier
    /// policy: the reviewer learns the marks exist and decides.
    /// </remarks>
    public int RedactMarkCount
    {
        get => _redactMarkCount;
        private set => this.RaiseAndSetIfChanged(ref _redactMarkCount, value);
    }

    private bool _hasSignaturePictures;

    /// <summary>A signature picture is on a page (#2589).</summary>
    public bool HasSignaturePictures
    {
        get => _hasSignaturePictures;
        private set => this.RaiseAndSetIfChanged(ref _hasSignaturePictures, value);
    }

    /// <summary>
    /// A sentence for the UI when the document carries redaction marks, or null
    /// when it does not. Null rather than an empty string so a binding can hide
    /// the whole notice.
    /// </summary>
    public string? RedactMarkNotice => RedactMarkCount <= 0
        ? null
        : UiText.Plural(nameof(Strings.ThisDocumentContainsRedactionMarksThat_Other), RedactMarkCount);

    /// <summary>
    /// Read the document again after an edit. Milliseconds for a thousand pages once they are loaded,
    /// because links and form fields are passed over, so it runs where the edit does.
    /// </summary>
    internal void Refresh()
    {
        _version++;
        Publish(Read(_documentService.GetCurrentDocument()));
    }

    /// <summary>Read the document again if <paramref name="change"/> can have changed its comments.</summary>
    internal void Follow(DocumentChange change)
    {
        if ((change.Kinds & (DocumentChangeKinds.Comments | DocumentChangeKinds.PageOrder)) != 0)
            Refresh();
    }

    /// <summary>
    /// Read a document just opened off the UI thread (#2077): its first walk loads every page of a book.
    /// The result is published on the UI context, unless the document changed or an edit read it meanwhile.
    /// </summary>
    internal async Task RefreshAsync()
    {
        var document = _documentService.GetCurrentDocument();
        var version = ++_version;
        var inventory = await Task.Run(() => Read(document));
        if (version == _version && ReferenceEquals(document, _documentService.GetCurrentDocument()))
            Publish(inventory);
    }

    private static PdfCommentInventory Read(PdfDocument? document)
    {
        try
        {
            return document == null ? PdfCommentInventory.Empty : PdfCommentInventory.Read(document);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            // A document excise cannot fully parse must not break opening it;
            // the notice and the list are information, not a gate.
            return PdfCommentInventory.Empty;
        }
    }

    private void Publish(PdfCommentInventory inventory)
    {
        RedactMarkCount = inventory.RedactMarkCount;
        HasSignaturePictures = inventory.HasSignaturePictures;
        this.RaisePropertyChanged(nameof(RedactMarkNotice));
        CommentsRead?.Invoke(this, inventory.Comments);
    }
}
