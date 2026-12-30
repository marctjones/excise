using System.Reactive;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Excise.Attachments;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.IO;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;

namespace Excise.App.ViewModels;

/// <summary>
/// #1414 / #1563 — the Attachments pane: disclosure, save, and stripping of
/// embedded files.
/// </summary>
/// <remarks>
/// <para>
/// An attachment can carry the very data the visible page was redacted of
/// (ZUGFeRD/Factur-X invoices embed a full XML copy of the document), and it is
/// invisible in the page view. #1414 made attachments reachable through a
/// dialog; #1563 puts them in a sidebar pane that is visible by default, so a
/// user sees them without looking for them.
/// </para>
/// <para>
/// excise never opens or runs an attachment. An embedded file is arbitrary
/// content chosen by whoever made the PDF; handing it to the operating system
/// to "open with" is the attack that made PDF attachments notorious. Saving to
/// a location the user picks is the only way an attachment leaves excise, and the saved file is
/// marked as downloaded (<see cref="DownloadedFileMark"/>).
/// </para>
/// <para>
/// Split out of <c>MainWindowViewModel</c> (#2150). The views and the macOS menu bind to it directly;
/// it reaches the window only through <see cref="IDocumentAttachmentsHost"/>.
/// </para>
/// </remarks>
internal sealed class DocumentAttachmentsViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly IFilePicker _filePicker;
    private readonly ToastService _toastService;
    private readonly DocumentStateManager _fileState;
    private readonly EditHistoryService _history;
    private readonly IDocumentAttachmentsHost _host;

    public DocumentAttachmentsViewModel(
        ILogger logger,
        PdfDocumentService documentService,
        IFilePicker filePicker,
        ToastService toastService,
        DocumentStateManager fileState,
        EditHistoryService history,
        IDocumentAttachmentsHost host,
        DocumentLifecycle? lifecycle = null)
    {
        _logger = logger;
        _documentService = documentService;
        _filePicker = filePicker;
        _toastService = toastService;
        _fileState = fileState;
        _history = history;
        _host = host;
        if (lifecycle != null)
            lifecycle.Closing += (_, _) =>
            {
                // #1563: not a refresh; the previous document is still current here.
                ClearAttachments();
                ClearAttachmentsNotice();
            };
        // Always invocable, like Undo/Redo: each no-ops when there is nothing
        // to act on, and the pane binds IsEnabled to the same state. A
        // WhenAnyValue gate would force ReactiveUI's global initialization,
        // which the window's view-model deliberately does not depend on (see MainWindowViewModel.History.cs).
        AttachmentsCommand = ReactiveCommand.CreateFromTask(ShowAttachmentsPaneAsync);
        SaveSelectedAttachmentCommand = ReactiveCommand.CreateFromTask(SaveSelectedAttachmentAsync);
        SaveSelectedAttachmentCommand.ThrownExceptions.Subscribe(ex =>
        {
            _logger.LogError(ex, "SaveSelectedAttachmentCommand threw exception");
            _toastService.ShowError(Strings.CouldNotSaveAttachment, ex.Message);
        });
        SaveAllAttachmentsCommand = ReactiveCommand.CreateFromTask(SaveAllAttachmentsAsync);
        SaveAllAttachmentsCommand.ThrownExceptions.Subscribe(ex =>
        {
            _logger.LogError(ex, "SaveAllAttachmentsCommand threw exception");
            _toastService.ShowError(Strings.CouldNotSaveAttachments, ex.Message);
        });
        RemoveAllAttachmentsCommand = ReactiveCommand.Create(StripAllAttachments);
        RemoveAllAttachmentsCommand.ThrownExceptions.Subscribe(ex =>
        {
            _logger.LogError(ex, "RemoveAllAttachmentsCommand threw exception");
            _toastService.ShowError(Strings.CouldNotRemoveAttachments, ex.Message);
        });
    }

    /// <summary>#1414 — view, save, or strip embedded files.</summary>
    public ReactiveCommand<Unit, Unit> AttachmentsCommand { get; }

    /// <summary>#1563 — Attachments pane: save the selected attachment.</summary>
    public ReactiveCommand<Unit, Unit> SaveSelectedAttachmentCommand { get; }

    /// <summary>#1563 — Attachments pane: save every attachment into a folder.</summary>
    public ReactiveCommand<Unit, int> SaveAllAttachmentsCommand { get; }

    /// <summary>#1563 — Attachments pane: strip the embedded files (undoable pending edit).</summary>
    public ReactiveCommand<Unit, Unit> RemoveAllAttachmentsCommand { get; }

    /// <summary>Embedded files in the open document, refreshed on open.</summary>
    public ObservableCollection<AttachmentEntry> Attachments { get; } = new();

    /// <summary>True when the open document carries at least one embedded file.</summary>
    public bool HasAttachments => Attachments.Count > 0;

    /// <summary>One-line summary of what the document carries.</summary>
    public string AttachmentsSummary => Attachments.Count switch
    {
        0 => Strings.ThisDocumentHasNoAttachments,
        var count => UiText.Plural(nameof(Strings.ThisDocumentCarriesAttachments_Other), count),
    };

    /// <summary>Count shown beside the pane title; empty when there are none.</summary>
    public string AttachmentsCountText => Attachments.Count == 0 ? string.Empty : Attachments.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Raised when Document ▸ Attachments asks for the pane to take keyboard
    /// focus. Focus is view mechanics, so the view subscribes and moves it.
    /// </summary>
    public event EventHandler? AttachmentsPaneFocusRequested;

    private AttachmentEntry? _selectedAttachment;

    /// <summary>
    /// The row the user has selected. Selecting an attachment that belongs to a
    /// page annotation navigates to that page, the same way selecting an outline
    /// entry does.
    /// </summary>
    public AttachmentEntry? SelectedAttachment
    {
        get => _selectedAttachment;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedAttachment, value);
            if (value?.PageNumber is int page && page >= 1 && page <= _documentService.PageCount)
                _host.CurrentPageIndex = page - 1;
        }
    }

    /// <summary>
    /// Test seam for the "where do I save this attachment?" picker, mirroring
    /// <c>MainWindowViewModel.PickSavePdfPathOverride</c>. Headless has no storage provider,
    /// so without this the save path is unreachable from a test.
    /// </summary>
    internal Func<string, Task<string?>>? PickAttachmentSavePathOverride { get; set; }

    /// <summary>The attachments of a document just opened are listed. Not raised when it closed first.</summary>
    internal event EventHandler? ListedOnOpen;

    /// <summary>
    /// List the attachments of a document just opened, and say so when there are any.
    /// They are read off the UI thread, because that looks at every page (#2886).
    /// </summary>
    internal async Task ListOnOpenAsync()
    {
        if (_documentService.GetCurrentDocument() is not { } document)
            return;

        await Task.Run(() => ReadEmbeddedFiles(document));
        if (!ReferenceEquals(document, _documentService.GetCurrentDocument()))
            return;

        RefreshAttachments(); // the document keeps what was just read
        ListedOnOpen?.Invoke(this, EventArgs.Empty);
        ShowAttachmentsNoticeOnOpen();
    }

    private IReadOnlyList<PdfEmbeddedFile> ReadEmbeddedFiles(PdfDocument document)
    {
        try
        {
            return document.GetEmbeddedFiles();
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            // A malformed name tree must not stop the document opening.
            _logger.LogError(ex, "Failed to read embedded files");
            return [];
        }
    }

    /// <summary>
    /// Re-read the document's embedded files into <see cref="Attachments"/>.
    /// With no document loaded this empties the list.
    /// </summary>
    internal void RefreshAttachments()
    {
        Attachments.Clear();
        SelectedAttachment = null;

        if (_documentService.GetCurrentDocument() is { } document)
        {
            foreach (var file in ReadEmbeddedFiles(document))
                Attachments.Add(ToEntry(file));
        }

        RaiseAttachmentsChanged();
    }

    /// <summary>
    /// Empty the list without reading the document. The open path uses this
    /// before the new document is current: <see cref="RefreshAttachments"/>
    /// there would re-list the document being replaced.
    /// </summary>
    internal void ClearAttachments()
    {
        Attachments.Clear();
        SelectedAttachment = null;
        RaiseAttachmentsChanged();
    }

    private void RaiseAttachmentsChanged()
    {
        this.RaisePropertyChanged(nameof(HasAttachments));
        this.RaisePropertyChanged(nameof(AttachmentsSummary));
        this.RaisePropertyChanged(nameof(AttachmentsCountText));
        this.RaisePropertyChanged(nameof(AttachmentsNoticeMessage));
    }

    private static AttachmentEntry ToEntry(PdfEmbeddedFile file) => new(
        Name: file.Name,
        FileName: string.IsNullOrWhiteSpace(file.FileName) ? file.Name : file.FileName!,
        Description: file.Description,
        MimeType: file.MimeType,
        // Derived from the DECODED bytes, not from /Params /Size:
        // a producer's declared size is a claim, not evidence.
        SizeInBytes: file.Bytes?.Length,
        ModifiedDate: file.ModDate,
        PageNumber: file.PageNumber);

    /// <summary>
    /// The embedded file a row stands for. Matched by position first, because
    /// a name tree may repeat a key, then by name.
    /// </summary>
    private PdfEmbeddedFile? ResolveAttachment(PdfDocument document, AttachmentEntry entry)
    {
        var files = document.GetEmbeddedFiles();
        var index = Attachments.IndexOf(entry);
        if (index >= 0 && index < files.Count && string.Equals(files[index].Name, entry.Name, StringComparison.Ordinal))
            return files[index];
        return files.FirstOrDefault(f => string.Equals(f.Name, entry.Name, StringComparison.Ordinal));
    }

    /// <summary>/P bit 5: an attachment's bytes are document content leaving excise.</summary>
    private bool EnsureAttachmentExtractionPermitted(string actionDescription) =>
        _host.EnsureDocumentPermission(DocumentAction.Extract, actionDescription);

    /// <summary>
    /// Save one attachment to <paramref name="outputPath"/>. Writes the decoded
    /// bytes exactly; never opens or runs them.
    /// </summary>
    public async Task<bool> SaveAttachmentAsync(AttachmentEntry entry, string outputPath)
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null)
            return false;

        if (!EnsureAttachmentExtractionPermitted(Strings.SavingAnAttachment))
            return false;

        var file = ResolveAttachment(document, entry);
        if (file?.Bytes == null)
        {
            _logger.LogWarning("Attachment {Name} has no decodable bytes; nothing saved", entry.Name);
            _toastService.ShowError(Strings.CouldNotSaveAttachment, UiText.Format(Strings.CouldNotBeDecoded, entry.DisplayName));
            return false;
        }

        try
        {
            var bytes = file.Bytes;
            await Task.Run(() => AtomicFileReplace.Write(outputPath, stream => stream.Write(bytes)));
            DownloadedFileMark.Apply(outputPath, _logger);
            _logger.LogInformation("Saved attachment {Name} to {Path}", entry.Name, outputPath);
            _toastService.ShowSuccess(UiText.Format(Strings.Saved2, Path.GetFileName(outputPath)));
            return true;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save attachment {Name} to {Path}", entry.Name, outputPath);
            _toastService.ShowError(Strings.CouldNotSaveAttachment, ex.Message);
            return false;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Save Attachment…: prompt for a destination and save the selected row.
    /// The permission check runs before the picker, so a refused save does not
    /// first ask where to put the file.
    /// </summary>
    public async Task SaveSelectedAttachmentAsync()
    {
        var entry = SelectedAttachment;
        if (entry == null || _documentService.GetCurrentDocument() == null)
            return;

        if (!EnsureAttachmentExtractionPermitted(Strings.SavingAnAttachment))
            return;

        var suggested = AttachmentFileNames.ToSafeFileName(entry.FileName, Attachments.IndexOf(entry) + 1);
        var path = PickAttachmentSavePathOverride != null
            ? await PickAttachmentSavePathOverride(suggested)
            : await PickAttachmentSavePathAsync(suggested);

        if (string.IsNullOrWhiteSpace(path))
            return;

        await SaveAttachmentAsync(entry, path);
    }

    /// <summary>
    /// Save All Attachments…: write every attachment into a folder the user
    /// picks. Names come from <see cref="AttachmentFileNames"/> (no path
    /// traversal, no hidden or reserved names) and never overwrite: a clash
    /// becomes <c>name (2).ext</c>.
    /// </summary>
    /// <returns>How many files were written.</returns>
    public async Task<int> SaveAllAttachmentsAsync()
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null || Attachments.Count == 0)
            return 0;

        if (!EnsureAttachmentExtractionPermitted(Strings.SavingAttachments))
            return 0;

        var folder = await _host.PickFolderAsync(Strings.SaveAllAttachments);
        if (string.IsNullOrWhiteSpace(folder))
            return 0;

        var files = document.GetEmbeddedFiles();
        var saved = 0;
        var failed = new List<string>();
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var displayName = Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(file.FileName ?? file.Name);
            if (file.Bytes == null)
            {
                failed.Add(displayName);
                continue;
            }

            try
            {
                var target = AttachmentFileNames.UniquePathIn(
                    folder, AttachmentFileNames.ToSafeFileName(file.FileName ?? file.Name, i + 1));
                // CreateNew: if something appeared at this path since the
                // uniqueness check, fail rather than overwrite it.
                await using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await stream.WriteAsync(file.Bytes);
                DownloadedFileMark.Apply(target, _logger);
                saved++;
                _logger.LogInformation("Saved attachment {Name} to {Path}", file.Name, target);
            }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save attachment {Name} into {Folder}", file.Name, folder);
                failed.Add(displayName);
            }
#pragma warning restore CA1031
        }

        if (failed.Count == 0)
            _toastService.ShowSuccess(UiText.Plural(nameof(Strings.SavedAttachments_Other), saved));
        else
            _toastService.ShowError(
                Strings.SomeAttachmentsWereNotSaved,
                UiText.Format(Strings.SavedOfNotSaved, saved, files.Count, string.Join(", ", failed)));
        return saved;
    }

    /// <summary>
    /// Test seam kept from the dialog era: when set, Document ▸ Attachments calls
    /// it after revealing the pane, so a headless test can observe the command.
    /// </summary>
    internal Func<Task>? ShowAttachmentsPaneOverride { get; set; }

    /// <summary>
    /// Document ▸ Attachments: re-read the list, show the pane, and ask the view
    /// to focus it.
    /// </summary>
    internal async Task ShowAttachmentsPaneAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // Re-read rather than trusting the list captured at open: a strip, a
        // save-as or a reload may have changed it since.
        RefreshAttachments();
        if (!HasAttachments)
            return;
        _host.ShowAttachmentsPane();
        AttachmentsPaneFocusRequested?.Invoke(this, EventArgs.Empty);

        if (ShowAttachmentsPaneOverride != null)
            await ShowAttachmentsPaneOverride();
    }

    /// <summary>
    /// The real "save attachment as" picker. Unlike
    /// <c>PickSavePdfPathAsync</c> this must NOT force a .pdf extension —
    /// an attachment is arbitrary content (XML, images, spreadsheets), and
    /// renaming a ZUGFeRD invoice to .pdf on the way out would be a
    /// corruption we invented.
    /// </summary>
    private async Task<string?> PickAttachmentSavePathAsync(string suggestedName)
    {
        // No DefaultExtension and no filter, deliberately: see the summary above.
        return await _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = Strings.SaveAttachment,
            SuggestedFileName = suggestedName,
        });
    }

    /// <summary>
    /// Remove All Attachments: strip every embedded file from the in-memory
    /// document, as an undoable pending edit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deliberately does NOT write the file. The removal becomes a pending edit
    /// like any other, so it goes out through the ordinary save routing — which
    /// means an ORIGINAL source is preserved and the stripped document is
    /// written as a copy (#1233). Stripping attachments in place on someone's
    /// only copy would be destroying data to protect it.
    /// </para>
    /// <para>
    /// Since #1572 the strip covers every route an attachment takes — the
    /// document-level tree and <c>/AF</c> arrays AND page
    /// <c>/FileAttachment</c> annotations (plus embedded media) — so the count
    /// is what the strip itself reports removing, which can exceed the rows the
    /// pane lists. The list is still re-read afterwards, and anything left
    /// there is reported rather than hidden.
    /// </para>
    /// </remarks>
    public void StripAllAttachments()
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null || Attachments.Count == 0)
            return;

        var (removedFiles, restore) = document.ScrubEmbeddedFilesReversibly();
        RefreshAttachments();
        var removed = removedFiles.Count;

        if (removed <= 0)
        {
            // The strip found nothing to remove: leave the document clean and say so.
            restore();
            RefreshAttachments();
            _toastService.ShowWarning(
                Strings.NoAttachmentsRemoved,
                Strings.ExciseFoundNoEmbeddedFileIt);
            return;
        }

        // Count it as a page edit so HasUnsavedChanges is true and the save
        // routing treats the document as modified.
        _fileState.PageEditsCount++;
        RaiseStripBookkeeping();

        var description = removed == 1 ? Strings.RemoveAttachment : Strings.RemoveAttachments;
        _history.Push(
            description,
            undo: () =>
            {
                restore();
                _fileState.PageEditsCount = Math.Max(0, _fileState.PageEditsCount - 1);
                RefreshAttachments();
                RaiseStripBookkeeping();
            },
            redo: () =>
            {
                (_, restore) = document.ScrubEmbeddedFilesReversibly();
                _fileState.PageEditsCount++;
                RefreshAttachments();
                RaiseStripBookkeeping();
            });

        _logger.LogInformation("Stripped {Count} embedded file(s); save to persist", removed);
        var message = UiText.Plural(nameof(Strings.AttachmentsRemovedSaveToPersist_Other), removed);
        if (Attachments.Count > 0)
        {
            // Not expected since #1572; if it happens the user must know.
            _toastService.ShowWarning(
                message,
                UiText.Plural(nameof(Strings.AttachmentsCouldNotBeRemoved_Other), Attachments.Count));
        }
        else
        {
            _toastService.ShowSuccess(message);
        }
    }

    private void RaiseStripBookkeeping()
    {
        _host.RaiseDirtyStateChanged();
        _host.ReportAttachmentsChanged();
    }

    /// <summary>Title of the attachments banner.</summary>
    internal static string AttachmentsNoticeTitleText => Strings.DocumentHasAttachments;

    /// <summary>Title of the attachments banner, for the view to bind to.</summary>
    public string AttachmentsNoticeTitle => AttachmentsNoticeTitleText;

    private bool _isAttachmentsNoticeOpen;

    /// <summary>
    /// Whether the attachments banner is showing. The banner's close button
    /// writes false back through the two-way binding.
    /// </summary>
    public bool IsAttachmentsNoticeOpen
    {
        get => _isAttachmentsNoticeOpen;
        set => this.RaiseAndSetIfChanged(ref _isAttachmentsNoticeOpen, value);
    }

    /// <summary>What the document carries, and where to look at it.</summary>
    public string AttachmentsNoticeMessage
    {
        get
        {
            if (!HasAttachments)
                return string.Empty;

            var what = UiText.Plural(nameof(Strings.EmbeddedFilesTravelWithThisPDF_Other), Attachments.Count);
            // The host re-raises this when the sidebar changes pane (#2452).
            var where = _host.IsAttachmentsPaneShown
                ? Strings.SeeTheAttachmentsPane
                : Strings.ShowThemWithViewAttachments;
            return what + " " + where;
        }
    }

    /// <summary>
    /// The banner shown when an opened document carries attachments (#1414's
    /// "warn when their presence is not otherwise obvious").
    /// </summary>
    /// <remarks>
    /// A PERSISTENT, closable banner, not a toast (#1619), modelled on the XFA
    /// notice beside it. Two reasons, one measured and one about the warning
    /// itself:
    /// <list type="bullet">
    /// <item>The notices row sits above the document, so a toast's 5 s
    /// auto-dismiss re-laid out the window and shifted the page under the
    /// reader five seconds after it opened. Measured on
    /// irs-1040-instructions (the one reader-bench document with an embedded
    /// file): the #1544 launch-drawn tail was that dismissal and nothing else —
    /// the process used 0.0% of a core from 3.0 s until the timer fired at
    /// STEP 13 + 5.002 s.</item>
    /// <item>What it warns about — a carrier the page view cannot show, which
    /// can hold a full copy of the data the page was redacted of — does not
    /// stop being true after five seconds. It now stays until the reader
    /// dismisses it or the document changes, exactly like the XFA notice.</item>
    /// </list>
    /// </remarks>
    private void ShowAttachmentsNoticeOnOpen()
    {
        if (!HasAttachments)
            return;

        this.RaisePropertyChanged(nameof(AttachmentsNoticeMessage));
        IsAttachmentsNoticeOpen = true;
    }

    /// <summary>The banner's text names the pane when it is shown, so it follows the sidebar (#2452).</summary>
    internal void RaiseNoticeMessage() => this.RaisePropertyChanged(nameof(AttachmentsNoticeMessage));

    /// <summary>Hide the banner; the document it described is gone or replaced.</summary>
    internal void ClearAttachmentsNotice() => IsAttachmentsNoticeOpen = false;
}
