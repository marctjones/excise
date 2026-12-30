using Excise.Assembly;
using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.Signatures;
using Excise.Xfa;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Excise.App.Services;

/// <summary>
/// Owns the currently-loaded <see cref="PdfDocument"/> and exposes
/// load / save / page-manipulation / rotation operations to the GUI.
/// Pure Excise.Core — no other PDF library.
/// </summary>
internal class PdfDocumentService
{
    private readonly ILogger<PdfDocumentService> _logger;
    private PdfDocument? _currentDocument;
    private string? _currentFilePath;
    private string? _currentUserPassword;
    private PdfDocument? _readFromCurrentFile;

    /// <summary>
    /// Whether the current document reads the file as it is on disk now. Not after an undo went back past a
    /// save (#2617): it then reads the version that save replaced.
    /// </summary>
    internal bool ReadsCurrentFile => _currentDocument != null && ReferenceEquals(_currentDocument, _readFromCurrentFile);

    /// <summary>
    /// How long laying out a dynamic XFA form may take on open (#1547) before
    /// excise gives up and shows the document's own pages.
    /// </summary>
    internal static readonly TimeSpan XfaLayoutTimeLimit = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Run a dynamic XFA form's scripts, FormCalc and JavaScript (#1570, #2754).
    /// The Preferences setting; on by default, as in the library.
    /// </summary>
    internal bool RunFormCalc { get; set; } = true;

    /// <summary>The layout options a dynamic XFA form is opened with.</summary>
    internal XfaLayoutOptions XfaLayoutOptionsForOpen() =>
        new() { TimeLimit = XfaLayoutTimeLimit, RunFormCalc = RunFormCalc, ImageDecoder = XfaImageDecoder.Instance };

    public int PageCount => _currentDocument?.PageCount ?? 0;

    /// <summary>The loaded document's file; null when none is loaded.</summary>
    internal string? CurrentFilePath => _currentFilePath;

    /// <summary>
    /// #1547: what happened when the current document's dynamic XFA form was
    /// laid out on open. Null when the document is not a dynamic XFA form.
    /// </summary>
    public XfaLayoutResult? XfaLayout { get; internal set; }

    /// <summary>
    /// #2024: what the last <see cref="SaveDocument"/> (or an earlier save of the same document
    /// instance, such as a print) removed of the form's certification; empty when nothing was.
    /// </summary>
    internal IReadOnlyList<string> LastSaveCertificationRemovals { get; private set; } = Array.Empty<string>();

    /// <summary>What the last save could not bring up to date in the XFA copy of the answers (#2013), one line each.</summary>
    internal IReadOnlyList<string> LastSaveStaleXfaAnswers { get; private set; } = Array.Empty<string>();
    public bool IsDocumentLoaded => _currentDocument != null;

    /// <summary>
    /// Whether the currently-loaded document's source was encrypted. When
    /// true, <see cref="SaveDocument"/> re-encrypts the output with the same
    /// algorithm/permissions and the password the document was opened with
    /// (#643) — dropping protection is only done via the explicit Security
    /// dialog "Remove Protection" action (#641).
    /// </summary>
    public bool IsEncrypted => _currentDocument?.IsEncrypted ?? false;

    /// <summary>
    /// Encryption options that preserve the current document's source
    /// protection on save (#643): same algorithm (RC4 sources upgraded to
    /// AES-256), same permissions, same metadata-coverage choice, and the
    /// password the document was opened with. Null when no document is
    /// loaded or the source was not encrypted — safe to pass straight to
    /// <see cref="PdfDocument.Save(string, Excise.Objects.Encryption.PdfEncryptionOptions?)"/>.
    /// </summary>
    public Excise.Objects.Encryption.PdfEncryptionOptions? GetReEncryptionOptions()
        => _currentDocument?.GetReEncryptionOptions(_currentUserPassword);

    /// <summary>
    /// Whether the currently-loaded document already has a signed /Sig field.
    /// A cheap in-memory check, not cryptographic verification -- an ordinary
    /// save rewrites the file and invalidates any signature in it, so this is
    /// what the GUI's edit/save flow uses to decide whether to warn the user
    /// first (#1415).
    /// </summary>
    public bool HasSignatures => _currentDocument != null && SignedFieldDetector.HasSignedField(_currentDocument);

    /// <summary>
    /// The form answers a save can add to the signed file on disk, or why it would have to rewrite the
    /// file and break its signatures (#2593). For a document whose only edits are answers.
    /// </summary>
    public (FormAnswers? Answers, string? Refusal) AnswersForSignedFile()
    {
        if (_currentDocument is not { } document || _currentFilePath is not { } path)
            return (null, null);
        var answers = FormAnswers.Of(document);
        using var onDisk = OpenCurrent(path, _currentUserPassword);
        return answers.RefusalToAddTo(onDisk) is { } refusal ? (null, refusal) : (answers, null);
    }

    /// <summary>
    /// Returns once every page of the current document is in its file, which it is at once for any file but a long
    /// one that is not a PDF (<see cref="PageFileKind.Open"/>). Await it before work on the whole document that
    /// would hold up the window, or that reads the file by its path.
    /// </summary>
    /// <exception cref="OperationCanceledException">The document was closed or replaced meanwhile.</exception>
    internal async Task WaitForAllPagesAsync()
    {
        if (_currentDocument is not { Parts: { Whole.IsCompletedSuccessfully: false } parts } document)
            return;
        await parts.Whole;
        if (!ReferenceEquals(document, _currentDocument))
            throw new OperationCanceledException("The document was closed.");
    }

    /// <summary>The file at <see cref="CurrentFilePath"/> has every page.</summary>
    internal bool HasAllPages => _currentDocument?.Parts is not { Whole.IsCompletedSuccessfully: false };

    /// <summary>
    /// The password the current document was successfully opened with
    /// (null for none/empty). Needed since #643 because a preserving save
    /// writes ENCRYPTED output, so the app's own post-save reload paths
    /// must reopen that output with the same password instead of failing
    /// or re-prompting the user for a password they already entered.
    /// </summary>
    public string? CurrentUserPassword => _currentUserPassword;

    /// <summary>
    /// Current document's declared PDF version (e.g. "1.7"). Empty when
    /// no document is loaded.
    /// </summary>
    public string PdfVersion => _currentDocument?.Version ?? string.Empty;

    public PdfDocumentService(ILogger<PdfDocumentService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Raised after this service has let go of a loaded document (#1481): the
    /// instance is no longer <see cref="GetCurrentDocument"/>, and is disposed unless a save released it.
    /// Raised on the thread that released it, which for an open is a pool thread. The
    /// argument is the released instance (#2384), so work still running on it can be awaited.
    /// </summary>
    internal event Action<DocumentReleaseReason, PdfDocument>? DocumentReleased;

    /// <summary>Load a PDF from disk. Replaces any previously-loaded document.</summary>
    public void LoadDocument(string filePath, string? userPassword = null) => LoadDocument(filePath, userPassword, changes: null);

    /// <summary>Load a PDF with the unsaved changes a crash left behind put back (#2664).</summary>
    internal void LoadDocument(string filePath, string? userPassword, DocumentChanges? changes) =>
        LoadDocument(filePath, userPassword, changes, opened: null);

    /// <summary>Take over a document that is open already and reads <paramref name="filePath"/>. It is disposed also when this fails.</summary>
    internal void LoadDocument(string filePath, PdfDocument opened)
    {
        try
        {
            LoadDocument(filePath, userPassword: null, changes: null, opened);
        }
        catch when (!ReferenceEquals(_currentDocument, opened))
        {
            opened.Dispose();
            throw;
        }
    }

    private void LoadDocument(string filePath, string? userPassword, DocumentChanges? changes, PdfDocument? opened)
    {
        _logger.LogInformation("Loading PDF document from: {FilePath}", filePath);
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"PDF file not found: {filePath}");

        var previous = _currentDocument;
        bool replacing = DisposeIfLoaded(previous);
        XfaLayout = null;
        var prefetched = opened == null && userPassword == null && changes == null ? StartupDocumentPrefetch.TryTake(filePath) : null;
        if (prefetched != null)
            _logger.LogInformation("Using the document parsed during start-up (#2520)");
        _currentDocument = opened ?? prefetched ?? OpenCurrent(filePath, userPassword, changes);
        _readFromCurrentFile = _currentDocument;
        _currentFilePath = filePath;
        _currentUserPassword = userPassword;
        XfaLayout = LayOutDynamicXfa(_currentDocument);

        _logger.LogInformation(
            "PDF loaded. Pages: {PageCount}, Version: {Version}, File: {FileName}",
            PageCount, PdfVersion, Path.GetFileName(filePath));

        // A failed open throws above and leaves the disposed previous instance
        // current; the caller's CloseDocument then reports it as Closed.
        if (replacing)
            DocumentReleased?.Invoke(DocumentReleaseReason.Replaced, previous!);
    }

    /// <summary>
    /// #1547: replace a dynamic XFA form's placeholder pages with the form's
    /// layout, before anything else reads the document. Every other document
    /// costs one <see cref="PdfXfaDetection.DetectXfaForm"/> call and nothing
    /// more. A form that cannot be laid out keeps its own pages.
    /// </summary>
    private XfaLayoutResult? LayOutDynamicXfa(PdfDocument document)
    {
        try
        {
            if (document.DetectXfaForm() != PdfXfaFormKind.Dynamic)
                return null;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "XFA detection failed");
            return null;
        }

        try
        {
            using var timeout = new System.Threading.CancellationTokenSource(XfaLayoutTimeLimit);
            var result = document.ApplyXfaLayout(XfaLayoutOptionsForOpen(), timeout.Token);
            _logger.LogInformation(
                "Dynamic XFA form: {Status}, {Pages} page(s), omissions [{Omissions}], scripts run [{Ran}], not run [{Scripts}], failed [{Failures}], reason {Reason}",
                result.Status, result.PageCount, string.Join("; ", result.Omissions),
                string.Join(", ", result.ScriptsRun.Select(kv => $"{kv.Key}={kv.Value}")),
                string.Join(", ", result.ScriptsNotRun.Select(kv => $"{kv.Key}={kv.Value}")),
                string.Join("; ", result.ScriptFailures),
                result.FailureReason);
            return result;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("XFA layout timed out after {Seconds} s", XfaLayoutTimeLimit.TotalSeconds);
            return FailedXfaLayout(document, Strings.LayingOutTheFormTookToo, timedOut: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A layout defect must never stop the document opening.
            _logger.LogWarning(ex, "XFA layout failed");
            return FailedXfaLayout(document, ex.Message);
        }
    }

    private static XfaLayoutResult FailedXfaLayout(PdfDocument document, string reason, bool timedOut = false)
        => new()
        {
            Status = XfaLayoutStatus.Failed,
            PageCount = document.PageCount,
            FailureReason = reason,
            TimedOut = timedOut,
        };

    /// <summary>
    /// The current document reads from the file on demand (#1567). Until this
    /// it was opened from <c>File.ReadAllBytes</c> so the file stayed freely
    /// writable, which cost one live array the size of the file for the life
    /// of the document — 122 MB on the Altona suite, the largest single item on
    /// the GUI's heap. The share mode keeps the file writable and replaceable:
    /// a save back onto it goes through a sibling temp and a rename
    /// (<c>AtomicFileReplace</c>), after which this stream keeps reading the old
    /// inode until the reload. What is NOT protected is another program
    /// rewriting the file IN PLACE while it is open — a torn read until the
    /// next open, the same exposure Preview has through its file mapping.
    /// </summary>
    internal static PdfDocument OpenCurrent(string path, string? userPassword, DocumentChanges? changes = null)
    {
        var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1 << 16, FileOptions.None);
        try
        {
            return PdfDocument.Open(stream, new PdfOpenOptions { UserPassword = userPassword, OwnsStream = true, Changes = changes });
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Dispose without leaving the instance in a caller's local: the release
    /// event hands off to a collection that may run while the caller's frame
    /// is still on the stack, and an unoptimised local keeps the document alive.
    /// </summary>
    private static bool DisposeIfLoaded(PdfDocument? document)
    {
        if (document == null)
            return false;
        document.Dispose();
        return true;
    }

    /// <summary>
    /// Save the current document. If <paramref name="filePath"/> is null,
    /// saves back to the file the document was loaded from. An
    /// encrypted-source document saves encrypted with the same parameters
    /// and password it was opened with (#643). The saved file is reopened: the
    /// saved instance is disposed and <see cref="GetCurrentDocument"/> is a new
    /// one, which the caller must show from then on (#1877).
    /// </summary>
    /// <param name="answers">The only changes to a signed form: added to the file, which keeps its signatures valid (#2593).</param>
    public void SaveDocument(string? filePath = null, FormAnswers? answers = null) =>
        SaveKeepingPrevious(filePath, answers).Dispose();

    /// <summary>
    /// <see cref="SaveDocument"/>, but the instance that was written comes back open, so that Undo can
    /// return to it (#2617). The caller owns it: <see cref="Exchange"/> it or dispose it.
    /// </summary>
    internal HeldDocument SaveKeepingPrevious(string? filePath, FormAnswers? answers) =>
        ShowWritten(PlanWrite(filePath, answers)());

    /// <summary>
    /// A save in two steps (#2890): the function returned here writes the current document and opens the written
    /// file. It runs on any thread, and nothing may change the document until it is done.
    /// <see cref="ShowWritten"/> then makes that file the current document.
    /// </summary>
    internal Func<WrittenDocument> PlanWrite(string? filePath, FormAnswers? answers)
    {
        var document = _currentDocument ?? throw new InvalidOperationException(Strings.NoDocumentLoaded);
        var openPath = _currentFilePath;
        var savePath = filePath ?? openPath ?? throw new ArgumentException("File path is required");
        var password = _currentUserPassword;
        var encryption = GetReEncryptionOptions();
        return () =>
        {
            if (answers != null)
                answers.Save(openPath!, savePath, document.SourceFileState);
            else
                document.Save(savePath, encryption);
            _logger.LogInformation("PDF saved to: {FilePath}", savePath);

            // Opened again to reset in-memory state from the persisted bytes.
            var reopened = OpenCurrent(savePath, password);
            // #1547: the saved copy is marked (so this is a no-op re-check), or a
            // redaction removed its XFA form (so the result goes back to null).
            return new WrittenDocument(document, savePath, reopened, LayOutDynamicXfa(reopened));
        };
    }

    /// <summary>Make the written file the current document. The instance that was written comes back open.</summary>
    internal HeldDocument ShowWritten(WrittenDocument written)
    {
        if (!ReferenceEquals(written.Source, _currentDocument))
            throw new InvalidOperationException(Strings.AnotherDocumentWasOpenedDuringThe);

        // #2024: the reopened copy no longer carries what was removed.
        LastSaveCertificationRemovals = written.Source.CertificationRemovals?.ToArray() ?? Array.Empty<string>();
        LastSaveStaleXfaAnswers = written.Source.XfaStaticDataSync?.NotUpdated.ToArray() ?? Array.Empty<string>();

        var previous = new HeldDocument(written.Source, XfaLayout);
        _currentDocument = written.Reopened;
        _readFromCurrentFile = _currentDocument;
        _currentFilePath = written.Path;
        XfaLayout = written.XfaLayout;
        DocumentReleased?.Invoke(DocumentReleaseReason.SaveReload, previous.Document);
        return previous;
    }

    /// <summary>
    /// The current document changed while it was written, so it stays open and the next save writes it again. Its own
    /// file may be the one just written.
    /// </summary>
    internal void KeepInsteadOf(WrittenDocument written)
    {
        if (ReferenceEquals(written.Source, _currentDocument)
            && written.Reopened.SourceFileState is { } file && written.Source.SourceFileState?.IsSameFileAs(file.FullPath) == true)
        {
            written.Source.SourceFileState = file;
            _readFromCurrentFile = null;
        }
        written.Reopened.Dispose();
    }

    /// <summary>
    /// Make the document in <paramref name="held"/> the current one and hold the current one there
    /// instead (#2617). The file stays the same, and so does what is known of it on disk.
    /// </summary>
    internal void Exchange(HeldDocument held)
    {
        var current = _currentDocument ?? throw new InvalidOperationException(Strings.NoDocumentLoaded);
        held.Document.SourceFileState = current.SourceFileState;
        _currentDocument = held.Document;
        (held.XfaLayout, XfaLayout) = (XfaLayout, held.XfaLayout);
        held.Document = current;
    }

    /// <summary>Remove a single page by 0-based index.</summary>
    public void RemovePage(int pageIndex, bool ignorePermissions = false) =>
        RemovePages(new[] { pageIndex }, ignorePermissions);

    /// <summary>Remove multiple pages by 0-based indices (in any order).</summary>
    public void RemovePages(IEnumerable<int> pageIndices, bool ignorePermissions = false)
    {
        var document = RequireAssemble(ignorePermissions, Strings.RemovingPages);
        foreach (var index in pageIndices.OrderByDescending(i => i))
        {
            if (index < 0 || index >= PageCount)
                throw new ArgumentOutOfRangeException(nameof(pageIndices));

            document.Pages.RemoveAt(index);
            _logger.LogInformation("Page {PageIndex} removed; remaining: {Count}", index, PageCount);
        }
    }

    /// <summary>Move a page from one 0-based position to another.</summary>
    public void MovePage(int fromIndex, int toIndex, bool ignorePermissions = false)
    {
        var document = RequireAssemble(ignorePermissions, Strings.MovingPages);
        if (fromIndex < 0 || fromIndex >= PageCount)
            throw new ArgumentOutOfRangeException(nameof(fromIndex));
        if (toIndex < 0 || toIndex >= PageCount)
            throw new ArgumentOutOfRangeException(nameof(toIndex));

        document.Pages.Move(fromIndex, toIndex);
        _logger.LogInformation("Moved page from {FromIndex} to {ToIndex}", fromIndex, toIndex);
    }

    /// <summary>Move selected pages one position earlier or later while preserving their relative order.</summary>
    public IReadOnlyList<int> MovePages(IEnumerable<int> pageIndices, int delta, bool ignorePermissions = false)
    {
        var document = RequireAssemble(ignorePermissions, Strings.MovingPages);
        if (delta is not (-1 or 1))
            throw new ArgumentOutOfRangeException(nameof(delta), "Delta must be -1 or 1.");

        var selected = pageIndices
            .Where(i => i >= 0 && i < PageCount)
            .Distinct()
            .OrderBy(i => i)
            .ToList();

        if (selected.Count == 0)
            return Array.Empty<int>();

        var selectedPositions = selected.ToHashSet();
        var traversal = delta < 0
            ? selected
            : selected.OrderByDescending(i => i).ToList();

        foreach (var index in traversal)
        {
            if (!selectedPositions.Contains(index))
                continue;

            var target = index + delta;
            if (target < 0 || target >= PageCount || selectedPositions.Contains(target))
                continue;

            document.Pages.Move(index, target);
            selectedPositions.Remove(index);
            selectedPositions.Add(target);
        }

        var newPositions = selectedPositions.OrderBy(i => i).ToList();
        _logger.LogInformation("Moved {Count} selected page(s) by delta {Delta}", newPositions.Count, delta);
        return newPositions;
    }

    /// <summary>
    /// Insert a blank page at a 0-based position, the size and orientation the page at
    /// <paramref name="likePageIndex"/> is shown at (#2375).
    /// </summary>
    public void InsertBlankPage(int insertAtIndex, int likePageIndex, bool ignorePermissions = false)
    {
        var document = RequireAssemble(ignorePermissions, Strings.InsertingAPage);
        if (insertAtIndex < 0 || insertAtIndex > PageCount)
            throw new ArgumentOutOfRangeException(nameof(insertAtIndex));

        var like = document.GetPage(likePageIndex + 1);
        var (width, height, userUnit) = (like.VisualWidth, like.VisualHeight, like.UserUnit);
        document.Pages.InsertBlank(insertAtIndex, width, height).UserUnit = userUnit;
        _logger.LogInformation("Inserted a blank {Width}x{Height} pt page at {Index}", width, height, insertAtIndex);
    }

    /// <summary>
    /// Crop pages (#2375): the margins that <paramref name="keep"/> trims from
    /// <paramref name="drawnOnPageIndex"/>, as that page is shown, are trimmed from every page of
    /// <paramref name="pageIndices"/>. Only /CropBox changes, so nothing is removed from the file.
    /// A page smaller than the margins is left alone.
    /// </summary>
    /// <returns>The pages cropped, each with the /CropBox it had, for <see cref="RestoreCropBoxes"/>.</returns>
    public IReadOnlyList<PageCropBox> CropPages(
        PdfRectangle keep, int drawnOnPageIndex, IEnumerable<int> pageIndices, bool ignorePermissions = false)
    {
        var document = _currentDocument ?? throw new InvalidOperationException(Strings.NoDocumentLoaded);
        PermissionGate(DocumentAction.ModifyContents, ignorePermissions)(document, Strings.CroppingPages);

        var drawnOn = document.GetPage(drawnOnPageIndex + 1);
        var margins = PageCropMargins.FromKeptArea(drawnOn, keep);
        var previous = new List<PageCropBox>();
        foreach (var index in pageIndices.Distinct().OrderBy(i => i))
        {
            var page = document.GetPage(index + 1);
            if (margins.KeptArea(page) is not { } box)
                continue;
            previous.Add(new PageCropBox(index, page.Dictionary.GetOptional("CropBox")));
            page.CropBox = box;
        }

        _logger.LogInformation("Cropped {Count} page(s)", previous.Count);
        return previous;
    }

    /// <summary>
    /// Put back the /CropBox each page had and return the ones replaced, so undo and redo are the
    /// same call.
    /// </summary>
    public IReadOnlyList<PageCropBox> RestoreCropBoxes(IReadOnlyList<PageCropBox> boxes)
    {
        var document = _currentDocument ?? throw new InvalidOperationException(Strings.NoDocumentLoaded);
        var replaced = new List<PageCropBox>(boxes.Count);
        foreach (var (index, box) in boxes)
        {
            var dictionary = document.GetPage(index + 1).Dictionary;
            replaced.Add(new PageCropBox(index, dictionary.GetOptional("CropBox")));
            if (box == null)
                dictionary.Remove("CropBox");
            else
                dictionary["CropBox"] = box;
        }
        return replaced;
    }

    /// <summary>
    /// Insert the pages of open documents, one after the other, at a 0-based position. Like
    /// merge, /P bit 11 gates this document and every source, before any page goes in.
    /// </summary>
    /// <param name="pageIndices">The pages to take from each source; null for all of them.</param>
    /// <returns>The files attached to the sources as a whole, which do not come along (#2755).</returns>
    public IReadOnlyList<string> InsertPages(
        IReadOnlyList<(PdfDocument Document, string Name)> sources, int insertAtIndex,
        IEnumerable<int>? pageIndices = null, bool ignorePermissions = false)
    {
        var document = RequireAssemble(ignorePermissions, Strings.InsertingPages);
        if (insertAtIndex < 0 || insertAtIndex > PageCount)
            throw new ArgumentOutOfRangeException(nameof(insertAtIndex));
        foreach (var (source, name) in sources)
            AssembleGate(ignorePermissions)(source, UiText.Format(Strings.InsertingPagesFrom, name));

        var chosen = pageIndices?.ToList();
        var cursor = insertAtIndex;
        foreach (var (source, _) in sources)
        {
            var pages = (chosen ?? Enumerable.Range(0, source.PageCount))
                .Where(index => index >= 0 && index < source.PageCount)
                .Select(index => source.GetPage(index + 1))
                .ToList();
            document.Pages.InsertCopies(cursor, pages);
            cursor += pages.Count;
            AssembledFileClaims.PagesInserted(document, source);
        }

        _logger.LogInformation(
            "Inserted {Count} page(s) from {Sources} source(s) at {Index}; total now: {Total}",
            cursor - insertAtIndex, sources.Count, insertAtIndex, PageCount);
        return [.. sources.SelectMany(s => AttachmentCarryOver.NamesIn(s.Document))];
    }

    /// <summary>
    /// Save selected pages to a new PDF. Page indices are 0-based and emitted
    /// in the caller-provided order. An encrypted source's copy stays encrypted
    /// (#1829), and /P bit 11 gates it as it gates merge and split.
    /// </summary>
    /// <param name="copy">What to extract from (#2565); null for the loaded document as it is.</param>
    /// <returns>The files attached to the document as a whole, which the new file does not have (#2755).</returns>
    public IReadOnlyList<string> ExtractPagesToPdf(
        string outputPath, IEnumerable<int> pageIndices, bool ignorePermissions = false, OutgoingCopy? copy = null)
    {
        // The gate and the protection are the open document's: a prepared copy has neither.
        var original = copy?.Original ?? _currentDocument ?? throw new InvalidOperationException(Strings.NoDocumentLoaded);
        AssembleGate(ignorePermissions)(original, Strings.ExtractingPages);
        var document = copy?.Document ?? original;
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path is required", nameof(outputPath));

        var indices = pageIndices
            .Distinct()
            .Where(i => i >= 0 && i < document.PageCount)
            .ToList();

        if (indices.Count == 0)
            throw new ArgumentException("At least one valid page index is required", nameof(pageIndices));

        // Reuse split's catalog allowlist and batch page-reference remapping (#1948).
        using var extracted = PdfDocumentSplitter.ExtractPages(document, indices);
        extracted.Save(outputPath, copy != null ? copy.Encryption : GetReEncryptionOptions());
        _logger.LogInformation(
            "Extracted {Count} page(s) to {OutputPath}", indices.Count, outputPath);
        return AttachmentCarryOver.NamesIn(document);
    }

    /// <summary>
    /// Merge every page of each source, in order, into a new file (see
    /// <see cref="PdfDocumentAssembly"/>). An image or other file that is not a PDF becomes pages (<see cref="PageFiles"/>). Does not touch the currently-loaded document.
    /// </summary>
    public MergeDocumentsResult MergeDocumentsToPdf(
        IReadOnlyList<string> sourcePaths, string outputPath, bool ignorePermissions = false,
        Func<string, string?>? userPasswordForSource = null)
    {
        var result = PdfDocumentAssembly.Merge(
            sourcePaths, outputPath, AssembleGate(ignorePermissions), userPasswordForSource ?? (static _ => null),
            static path => PageFiles.ToDocument(path));
        _logger.LogInformation(
            "Merged {Count} source document(s) into {OutputPath}; catalog entries not conserved: [{Dropped}]",
            sourcePaths.Count, result.OutputPath, string.Join(", ", result.DroppedCatalogEntries));
        return result;
    }

    /// <summary>
    /// Split the currently-loaded document, as it is in memory, into files under
    /// <paramref name="outputFolder"/> (see <see cref="PdfDocumentAssembly.Split"/>).
    /// </summary>
    /// <param name="copy">What to split (#2565); null for the loaded document as it is.</param>
    public SplitDocumentResult SplitDocument(
        string outputFolder, SplitDocumentSpecification specification, bool ignorePermissions = false,
        OutgoingCopy? copy = null)
    {
        var original = copy?.Original ?? _currentDocument ?? throw new InvalidOperationException(Strings.NoDocumentLoaded);
        var baseName = SplitBaseName(copy != null ? copy.SourcePath : _currentFilePath);
        var result = PdfDocumentAssembly.Split(
            copy?.Document ?? original, original, copy != null ? copy.Encryption : GetReEncryptionOptions(),
            specification, outputFolder, baseName,
            AssembleGate(ignorePermissions), replaceExisting: true);
        _logger.LogInformation(
            "Split document into {Count} file(s) in {OutputFolder}; catalog entries not conserved: [{Dropped}]",
            result.WrittenPaths.Count, outputFolder, string.Join(", ", result.DroppedCatalogEntries));
        return result;
    }

    /// <summary>The files <see cref="SplitDocument"/> writes for <paramref name="copy"/> (#2617).</summary>
    public static IReadOnlyList<string> SplitPaths(
        OutgoingCopy copy, string outputFolder, SplitDocumentSpecification specification) =>
        PdfDocumentAssembly.SplitPaths(copy.Document, specification, outputFolder, SplitBaseName(copy.SourcePath));

    private static string SplitBaseName(string? path) =>
        path != null ? Path.GetFileNameWithoutExtension(path) : "document";

    /// <summary>The loaded document, once <see cref="AssembleGate"/> admits <paramref name="operation"/> on it.</summary>
    private PdfDocument RequireAssemble(bool ignorePermissions, string operation)
    {
        var document = _currentDocument ?? throw new InvalidOperationException(Strings.NoDocumentLoaded);
        AssembleGate(ignorePermissions)(document, operation);
        return document;
    }

    /// <summary>
    /// The /P page-assembly gate (bit 11) for every page operation: remove, insert, move, rotate,
    /// extract, merge and split. <paramref name="ignorePermissions"/> is
    /// <c>DocumentPermissionGate.IgnoreDocumentPermissions</c>; an override is logged.
    /// </summary>
    private Action<PdfDocument, string> AssembleGate(bool ignorePermissions) =>
        PermissionGate(DocumentAction.AssembleDocument, ignorePermissions);

    private Action<PdfDocument, string> PermissionGate(DocumentAction action, bool ignorePermissions) => (document, operation) =>
    {
        var permissions = document.EffectivePermissions;
        if (permissions.Allows(action))
            return;
        if (!ignorePermissions)
        {
            throw new InvalidOperationException(
                UiText.Format(Strings.BlockedByDocumentPermissionsRequiresWhich, operation, action.Requirement(), permissions));
        }
        _logger.LogWarning(
            "Overriding document permissions ({Permissions}): {Action} proceeds because " +
            "IgnoreDocumentPermissions is set", permissions, operation);
    };

    /// <summary>
    /// Whether <paramref name="candidate"/> matches the password that
    /// successfully opened the currently-loaded document (empty/null for an
    /// empty user password — the common case). Used by the Security dialog
    /// (#641) to gate changing/removing password protection on a re-entered
    /// "current password" before writing anything.
    ///
    /// This is NOT a fresh cryptographic re-derivation against the
    /// document's own <c>/Encrypt</c> dictionary — it compares against
    /// <see cref="_currentUserPassword"/>, which <see cref="LoadDocument"/>
    /// already proved correct via <see cref="PdfDocument.Open(byte[], PdfOpenOptions?)"/>'s
    /// own <c>PdfStandardSecurityHandler</c> verification. Re-deriving here
    /// would mean re-resolving the trailer's <c>/Encrypt</c> dictionary
    /// through the document's normal (decrypting) object resolver, which
    /// risks running the dictionary's own ciphertext /O /U strings back
    /// through string-decryption a second time — comparing against the
    /// already-verified password is exactly as strong and avoids that.
    /// Returns <c>true</c> unconditionally when the document isn't
    /// encrypted (nothing to verify).
    /// </summary>
    public bool VerifyPassword(string? candidate)
    {
        if (_currentDocument == null || !_currentDocument.IsEncrypted) return true;
        return string.Equals(candidate ?? string.Empty, _currentUserPassword ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Get the current document for advanced operations. Null when unloaded.</summary>
    public PdfDocument? GetCurrentDocument() => _currentDocument;

    /// <summary>
    /// Rotate a page by the given number of degrees (added to the
    /// existing rotation). Must be a multiple of 90.
    /// </summary>
    public void RotatePage(int pageIndex, int degrees, bool ignorePermissions = false)
    {
        var document = RequireAssemble(ignorePermissions, Strings.RotatingPages);
        if (pageIndex < 0 || pageIndex >= PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageIndex));

        degrees = ((degrees % 360) + 360) % 360;
        if (degrees != 0 && degrees != 90 && degrees != 180 && degrees != 270)
            throw new ArgumentException("Rotation must be 0, 90, 180, or 270 degrees", nameof(degrees));

        var page = document.GetPage(pageIndex + 1);
        page.Rotation = (page.Rotation + degrees) % 360;
    }

    /// <summary>Dispose the current document and clear state.</summary>
    public void CloseDocument()
    {
        var closed = _currentDocument;
        bool closing = DisposeIfLoaded(closed);
        _currentDocument = null;
        _readFromCurrentFile = null;
        _currentFilePath = null;
        XfaLayout = null;
        if (closing)
            DocumentReleased?.Invoke(DocumentReleaseReason.Closed, closed!);
    }
}

/// <summary>A document written to a file, and that file opened; see <see cref="PdfDocumentService.PlanWrite"/>.</summary>
internal sealed record WrittenDocument(PdfDocument Source, string Path, PdfDocument Reopened, XfaLayoutResult? XfaLayout);

/// <summary>An open document that is not the current one, kept so that Undo can go back past a save (#2617).</summary>
internal sealed class HeldDocument(PdfDocument document, XfaLayoutResult? xfaLayout) : IDisposable
{
    public PdfDocument Document { get; set; } = document;
    public XfaLayoutResult? XfaLayout { get; set; } = xfaLayout;

    public void Dispose() => Document.Dispose();
}

/// <summary>Why <see cref="PdfDocumentService"/> released a document (#1481).</summary>
internal enum DocumentReleaseReason
{
    /// <summary>A different load replaced it.</summary>
    Replaced,

    /// <summary>The document was closed.</summary>
    Closed,

    /// <summary>A save reopened the document from the bytes it just wrote. Undo may still hold the released one (#2617).</summary>
    SaveReload,
}
