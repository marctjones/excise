using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// The document open in a window, or none: the instance on screen, the file behind it, and what is
/// unsaved in it. The window's features work on this object and need nothing else of the window for it.
/// </summary>
/// <remarks>
/// Opening, saving and closing change several of these in a fixed order, so a member whose change is
/// not raised by itself says so; the code making the change raises it once the rest fits.
/// </remarks>
internal sealed class OpenDocument : ViewModelBase
{
    private readonly PdfDocumentService _documentService;
    private readonly ILogger _logger;
    private PdfCoreDocument? _pdf;
    private long _renderVersion;

    public OpenDocument(PdfDocumentService documentService, ILogger logger)
    {
        _documentService = documentService;
        _logger = logger;
    }

    /// <summary>The file's paths and kind, and the counts of unsaved edits.</summary>
    public DocumentStateManager FileState { get; } = new();

    /// <summary>
    /// The instance the viewer shows. It is the document service's own instance (#917), except while an
    /// open, a save or an undo past a save is replacing it. Raises its change.
    /// </summary>
    public PdfCoreDocument? Pdf
    {
        get => _pdf;
        set => this.RaiseAndSetIfChanged(ref _pdf, value);
    }

    /// <summary>The document service has a document. Whoever opens or closes one raises the change.</summary>
    public bool IsLoaded => _documentService.IsDocumentLoaded;

    /// <summary>Whoever changes the pages raises the change.</summary>
    public int PageCount => _documentService.PageCount;

    /// <summary>
    /// The PDF the app reads and writes; empty when none is open. For an image, a signed file or another file that is not a PDF it is a private copy.
    /// Whoever sets it raises <see cref="Name"/>.
    /// </summary>
    public string WorkingPath { get; set; } = string.Empty;

    /// <summary>The image, signed <c>.p7m</c> file or other file that is not a PDF, opened as a document (#2380): the app works on a copy and shows the file's own name.</summary>
    public OpenedImage? Image { get; set; }

    /// <summary>The file the user opened or saved: the image, not its converted copy.</summary>
    public string FilePath => Image?.ImagePath ?? WorkingPath;

    /// <summary>Where the names and folders of new files come from: the image's own, as a PDF.</summary>
    public string SuggestionPath => Image?.SuggestionPath ?? WorkingPath;

    public string Name => string.IsNullOrEmpty(WorkingPath) ? Strings.NoDocumentOpen : Path.GetFileName(FilePath);

    /// <inheritdoc cref="DocumentStateManager.GetSaveButtonText"/>
    public string SaveButtonText => FileState.GetSaveButtonText();

    /// <summary>Moves when the pages have to be drawn again although the instance is the same.</summary>
    public long RenderVersion
    {
        get => _renderVersion;
        private set => this.RaiseAndSetIfChanged(ref _renderVersion, value);
    }

    /// <summary>
    /// Done when no save writes this document and no import adds to it (#2890). Whoever changes, saves or closes the
    /// document awaits it.
    /// </summary>
    public Task Ready => _busy?.Task ?? Task.CompletedTask;

    /// <summary>A save or an import works on this document, so nothing else may change it. Raises its change.</summary>
    public bool IsBusy => _busy != null;

    private TaskCompletionSource? _busy;

    /// <summary>
    /// Run <paramref name="work"/> with <see cref="IsBusy"/> set, after other such work. It must not await
    /// <see cref="Ready"/>, which <see cref="PageTyping"/> does.
    /// </summary>
    public async Task<T> WhileBusyAsync<T>(Func<Task<T>> work)
    {
        while (IsBusy)
            await Ready;
        var busy = _busy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        this.RaisePropertyChanged(nameof(IsBusy));
        try
        {
            return await work();
        }
        finally
        {
            _busy = null;
            busy.SetResult();
            this.RaisePropertyChanged(nameof(IsBusy));
        }
    }

    /// <summary>The same, and <paramref name="status"/> says what goes on once it takes a moment; most work is done sooner.</summary>
    public Task<T> WhileBusyAsync<T>(string text, IOperationStatus status, Func<Task<T>> work) => WhileBusyAsync(async () =>
    {
        var running = work();
        if (!running.IsCompleted && await Task.WhenAny(running, Task.Delay(QuietTime)) != running)
            status.OperationStatus = text;
        try
        {
            return await running;
        }
        finally
        {
            if (status.OperationStatus == text)
                status.OperationStatus = string.Empty;
        }
    });

    private static readonly TimeSpan QuietTime = TimeSpan.FromMilliseconds(300);

    /// <summary>The unsaved edits counted in <see cref="FileState"/> changed.</summary>
    public event EventHandler? EditsChanged;

    public void RaiseEditsChanged() => EditsChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// An edit changed the document. What is made from it (Find's index and results, the thumbnails, the comment
    /// list) follows this, so an edit reports itself here and refreshes none of them.
    /// </summary>
    public event EventHandler<DocumentChange>? Edited;

    /// <summary>Tell everything made from the document that an edit changed it. Called once the edit is done.</summary>
    /// <param name="pages">The numbers (from 1) of the pages it changed, or null when that is not known.</param>
    public void ReportChange(DocumentChangeKinds kinds, IReadOnlyCollection<int>? pages = null)
    {
        if (Pdf is not { } pdf)
            return;
        // An annotation can be changed through its own dictionary, which knows no page to tell.
        foreach (var number in pages ?? [])
        {
            if (number >= 1 && number <= pdf.PageCount)
                pdf.GetPage(number).InvalidateTextExtractionCache();
        }
        Edited?.Invoke(this, new DocumentChange(kinds, pages));
    }

    /// <summary>Draw the pages again: an edit changed what they show.</summary>
    public void RequestRender() => RenderVersion++;

    /// <summary>The PDF to load for <paramref name="filePath"/>: itself, or the copy made of another kind of file or taken out of a signed one.</summary>
    public async Task<string> ResolveWorkingPdfAsync(string filePath)
    {
        if (!OpenedImage.IsNeededFor(filePath))
            return filePath;
        var opened = await Task.Run(() => OpenedImage.Create(filePath));
        Image = opened;
        WorkingPath = opened.PdfPath;
        FileState.IsTemporaryCopy = true;
        this.RaisePropertyChanged(nameof(Name));
        this.RaisePropertyChanged(nameof(SaveButtonText));
        return opened.PdfPath;
    }

    /// <summary>The text of a page as it is in the file, or as it is open while the file does not have every page yet.</summary>
    /// <param name="extraction">Reads the file.</param>
    /// <param name="pageIndex">Counted from 0.</param>
    public string ReadPageText(PdfTextExtractionService extraction, int pageIndex) =>
        _documentService.HasAllPages || Pdf is not { } pdf
            ? extraction.ExtractTextFromPage(WorkingPath, pageIndex)
            : pdf.GetPage(pageIndex + 1).Text;

    public void ReleaseImage(OpenedImage? image)
    {
        if (ReferenceEquals(image, Image))
            Image = null;
        image?.Dispose();
    }

    /// <summary>What a save can add to the signed file on disk, or why it would break the signatures in it.</summary>
    public (FormAnswers? Answers, string? Reason) AnswersForSignedFile()
    {
        var others = new List<string>();
        if (FileState.RemovedPagesCount + FileState.PageEditsCount > 0)
            others.Add(Strings.Pages2);
        if (FileState.AnnotationEditsCount > 0)
            others.Add(Strings.Comments2);
        if (FileState.TypewriterEditsCount + FileState.FlattenedTypewriterEditsCount > 0)
            others.Add(Strings.TextOnThePage);
        if (FileState.PendingRedactionsCount + FileState.AppliedRedactionsCount > 0)
            others.Add(Strings.Redactions);
        if (others.Count > 0)
            return (null, UiText.Format(Strings.OnlyAnswersInAFormCan, UiText.List(others)));
        if (FileState.UndoneSavedEditsCount > 0) // #2617
            return (null, Strings.OnlyAnswersInAFormCanBeAdded);
        try
        {
            return _documentService.AnswersForSignedFile();
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Could not read the signed file again");
            return (null, null);
        }
    }
}
