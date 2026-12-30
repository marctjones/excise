using ReactiveUI;
using System.Reactive;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Interchange;
using Excise.Objects.Encryption;
using Excise.Objects.IO;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// File ▸ Export ▸ Comments… and Form Data…, and File ▸ Import Comments or Form Data…: FDF and XFDF files,
/// which carry what was added to a PDF without the PDF. Nothing in such a file is run, followed or fetched.
/// </summary>
internal sealed class FormsDataActions
{
    private const int MaxLinesShown = 12;

    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly IFilePicker _filePicker;
    private readonly OutgoingCopyActions _outgoing;
    private readonly EditHistoryService _history;
    private readonly DocumentStateManager _fileState;
    private readonly AnnotationEdits _annotationEdits;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly IFormFieldHost _host;
    private readonly OpenDocument _open;

    public FormsDataActions(
        ILogger logger,
        PdfDocumentService documentService,
        IFilePicker filePicker,
        OutgoingCopyActions outgoing,
        EditHistoryService history,
        DocumentStateManager fileState,
        AnnotationEdits annotationEdits,
        IUserDialogService dialogService,
        ToastService toastService,
        IFormFieldHost host,
        OpenDocument open)
    {
        _logger = logger;
        _documentService = documentService;
        _filePicker = filePicker;
        _outgoing = outgoing;
        _history = history;
        _fileState = fileState;
        _annotationEdits = annotationEdits;
        _dialogService = dialogService;
        _toastService = toastService;
        _host = host;
        _open = open;
        ExportCommentsCommand = ReactiveCommand.CreateFromTask(() => ExportCommentsAsync());
        ExportFormDataCommand = ReactiveCommand.CreateFromTask(() => ExportFormDataAsync());
        ImportFormsDataCommand = ReactiveCommand.CreateFromTask(() => ImportAsync());
    }

    public ReactiveCommand<Unit, Unit> ExportCommentsCommand { get; }

    public ReactiveCommand<Unit, Unit> ExportFormDataCommand { get; }

    public ReactiveCommand<Unit, Unit> ImportFormsDataCommand { get; }

    internal Task ExportCommentsAsync() => ExportAsync(
        Strings.ExportComments, Strings.ExportingComments, "_comments", FormsDataExport.Comments, file => file.Annotations.Count,
        Strings.ThisPDFHasNoCommentsTo);

    internal Task ExportFormDataAsync() => ExportAsync(
        Strings.ExportFormData, Strings.ExportingFormData, "_data", FormsDataExport.FormValues, file => file.Fields.Count,
        Strings.ThisPDFHasNoFormFields);

    private async Task ExportAsync(
        string title, string action, string suffix, Func<PdfDocument, string, FormsDataFile> read, Func<FormsDataFile, int> count, string nothing)
    {
        if (!_documentService.IsDocumentLoaded || !_host.EnsureDocumentPermission(DocumentAction.Extract, action))
            return;

        var marked = MarkedAreasDecision.Cancel;
        try
        {
            // An area marked for redaction may lie over a comment or an answer.
            marked = await _outgoing.AskAsync();
            if (marked == MarkedAreasDecision.Cancel)
                return;
            using (var now = read(_documentService.GetCurrentDocument()!, _host.CurrentFilePath))
            {
                if (count(now) == 0)
                {
                    await _dialogService.ShowMessageAsync(title, Lines([nothing, .. now.Notes]));
                    return;
                }
            }

            var path = await _outgoing.PickNewFileAsync(() => _filePicker.SaveFileAsync(new SaveFileRequest
            {
                Title = title,
                SuggestedFileName = Path.GetFileNameWithoutExtension(_host.CurrentFilePath) + suffix + ".fdf",
                Filters = [FilePickerFilters.Fdf, FilePickerFilters.Xfdf],
                DefaultExtension = "fdf",
                IsDelivered = true,
            }));
            if (path == null)
                return;

            var delivered = false;
            try
            {
                delivered = await WriteAsync(path);
            }
            finally
            {
                if (!delivered)
                    await _filePicker.AbandonAsync(path);
            }
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Title} failed", title);
            _toastService.ShowError(Strings.TheFileWasNotExported, ex.Message);
        }
#pragma warning restore CA1031

        async Task<bool> WriteAsync(string path)
        {
            using var copy = await _outgoing.PrepareAsync(marked);
            if (copy == null)
                return false;
            using var file = read(copy.Document, _host.CurrentFilePath);
            var bytes = FormsDataFile.IsXfdfName(path) ? XfdfFormat.Write(file) : FdfFormat.Write(file);
            await Task.Run(() => AtomicFileReplace.Write(path, stream => stream.Write(bytes)));
            await _filePicker.DeliverAsync(path);
            _logger.LogInformation("{Title}: wrote {Count} item(s)", title, count(file));
            _toastService.ShowSuccess(UiText.Format(Strings.ExportedTo, Path.GetFileName(path)), file.Notes.Count > 0 ? Lines(file.Notes) : null);
            await _outgoing.ReportAsync(copy, path);
            return true;
        }
    }

    internal async Task ImportAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;
        var picked = await _filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = Strings.ImportCommentsOrFormData,
            Filters = [FilePickerFilters.FormsData],
        });
        if (picked.Count > 0)
            await ImportFileAsync(picked[0]);
    }

    /// <summary>
    /// The PDF a data file is for: the one it names, if that is beside it; one that is open; or the one the
    /// user picks. Only the last part of the name counts, so the file can't point at another folder or a server.
    /// Null when there is none, and the user knows.
    /// </summary>
    internal async Task<string?> FindPdfAsync(string path, Func<FormsDataFile, string?> findOpen)
    {
        try
        {
            using var file = await Task.Run(() => FormsDataFile.Load(path));
            var name = FileNameIn(file.PdfName);
            if (name != null && Path.Combine(Path.GetDirectoryName(path)!, name) is var beside && File.Exists(beside))
                return beside;
            if (findOpen(file) is { } open)
                return open;

            var named = name == null ? "" : (" " + UiText.Format(Strings.ItWasMadeForWhichIs, name));
            if (!await _dialogService.ShowConfirmAsync(Strings.ChooseThePDF,
                    UiText.Format(Strings.HasOnlyCommentsOrFormData, Path.GetFileName(path), named)))
            {
                return null;
            }
            var picked = await _filePicker.OpenFilesAsync(new OpenFilesRequest
            {
                Title = Strings.ChooseThePDF,
                Filters = [FilePickerFilters.Pdf],
            });
            return picked.Count > 0 ? picked[0] : null;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Opening a data file failed");
            await _dialogService.ShowMessageAsync(Strings.CannotOpen, UiText.Format(Strings.CouldntBeOpened, Path.GetFileName(path), ex.Message));
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary>The PDF's file name at the end of a name, path or address, or null when there is none.</summary>
    internal static string? FileNameIn(string? pdf)
    {
        if (pdf == null)
            return null;
        // An address writes a space as %20, and a slash as %2F, so it is decoded before it is cut.
        var text = pdf.Contains("://", StringComparison.Ordinal) ? Uri.UnescapeDataString(pdf) : pdf;
        var name = text[(text.LastIndexOfAny(['/', '\\', ':']) + 1)..].Trim();
        return name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            ? name
            : null;
    }

    /// <summary>Import what the file holds into the open PDF, as one undo step. Nothing is saved.</summary>
    internal async Task ImportFileAsync(string path)
    {
        try
        {
            await _outgoing.FinishTyping();
            var (data, file) = await Task.Run(() => Load(path));
            using (file)
                await ImportAsync(data, file);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Importing a data file failed");
            await _dialogService.ShowMessageAsync(Strings.CannotImport, UiText.Format(Strings.WasNotImported, Path.GetFileName(path), ex.Message));
        }
#pragma warning restore CA1031
    }

    private static (byte[] Data, FormsDataFile File) Load(string path)
    {
        if (new FileInfo(path).Length > FormsDataFile.MaxBytes)
            return ([], FormsDataFile.Load(path)); // refuses it
        var data = File.ReadAllBytes(path);
        return (data, FormsDataFile.Read(data));
    }

    private async Task ImportAsync(byte[] data, FormsDataFile file)
    {
        if (file.Fields.Count == 0 && file.Annotations.Count == 0)
        {
            await _dialogService.ShowMessageAsync(Strings.NothingToImport, Lines([Strings.TheFileHasNoCommentsAnd, .. file.Notes]));
            return;
        }
        var withFields = file.Fields.Count > 0 && _host.EnsureDocumentPermission(DocumentAction.FillForms, Strings.ImportingFormData);
        var withComments = file.Annotations.Count > 0 && _host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.ImportingComments);
        if (!withFields && !withComments)
            return;
        if (withComments && file.BelongsTo(_documentService.GetCurrentDocument()!) == false
            && !await _dialogService.ShowConfirmAsync(Strings.CommentsFromAnotherPDF,
                Strings.TheseCommentsWereMadeOnA))
        {
            return;
        }

        var (form, comments) = await _open.WhileBusyAsync(Strings.Importing, _host, async Task<(FormImportResult?, CommentImportResult?)> () =>
        {
            // The question may have been open while the document was closed.
            if (_documentService.GetCurrentDocument() is not { } document)
                return (null, null);
            return (withFields ? await RunAsync(FormImport.ApplyInSteps(document, file)) : new FormImportResult([], 0, []),
                withComments ? await RunAsync(CommentImport.ApplyInSteps(document, file)) : new CommentImportResult([], 0, 0, []));
        });
        if (form == null || comments == null)
            return;
        if (form.Changes.Count > 0 || comments.Added.Count > 0)
        {
            Record(data, form.Changes, comments.Added);
            Count(form.Changes.Count > 0, comments.Added.Count > 0, +1);
            await _host.RefreshAfterContentChangeAsync();
        }
        _logger.LogInformation("Imported {Fields} field value(s) and {Comments} comment(s); {Problems} problem(s)",
            form.Filled, comments.Comments, form.Problems.Count + comments.Problems.Count);

        await ReportAsync(form, comments, [.. form.Problems, .. comments.Problems, .. file.Notes]);
    }

    /// <summary>
    /// Take the steps of an import with pauses in which the window draws and scrolls (#2896). They change the document,
    /// which the window reads, so they stay on its thread.
    /// </summary>
    /// <returns>What the last step gave.</returns>
    private static async Task<T> RunAsync<T>(IEnumerable<T?> steps) where T : class
    {
        T? result = null;
        var sincePause = Stopwatch.StartNew();
        foreach (var step in steps)
        {
            result = step;
            if (sincePause.ElapsedMilliseconds < 15)
                continue;
            await Task.Delay(1);
            sincePause.Restart();
        }
        return result!;
    }

    private void Record(byte[] data, IReadOnlyList<FieldChange> fields, IReadOnlyList<CommentPlace> added)
    {
        _history.Push(fields.Count == 0 ? Strings.ImportComments : added.Count == 0 ? Strings.ImportFormData : Strings.ImportCommentsAndFormData,
            undo: () => ReplayAsync(document =>
            {
                CommentImport.Remove(document, added);
                FormImport.Restore(document, fields, before: true);
            }, -1),
            redo: () => ReplayAsync(document =>
            {
                FormImport.Restore(document, fields, before: false);
                if (added.Count == 0)
                    return;
                using var again = FormsDataFile.Read(data);
                added = CommentImport.Apply(document, again).Added;
            }, +1),
            isFormAnswer: added.Count == 0);

        async Task ReplayAsync(Action<PdfDocument> change, int step)
        {
            // A save replaces the document, so it is looked up each time.
            if (_documentService.GetCurrentDocument() is not { } document)
                return;
            change(document);
            Count(fields.Count > 0, added.Count > 0, step);
            await _host.RefreshAfterContentChangeAsync();
        }
    }

    private void Count(bool fields, bool comments, int step)
    {
        if (fields)
            _fileState.FormFieldEditsCount = Math.Max(0, _fileState.FormFieldEditsCount + step);
        if (comments)
            _annotationEdits.AdjustAnnotationBookkeeping(step, pageNumber: null);
        _host.RaiseDirtyStateChanged();
    }

    private async Task ReportAsync(FormImportResult form, CommentImportResult comments, IReadOnlyList<string> leftOut)
    {
        var done = new List<string>();
        if (form.Filled > 0)
            done.Add(UiText.Plural(nameof(Strings.Fields_Other), form.Filled));
        if (comments.Comments > 0)
            done.Add(UiText.Plural(nameof(Strings.Comments3_Other), comments.Comments));
        var summary = done.Count > 0 ? UiText.Format(Strings.Imported, UiText.List(done)) : Strings.NothingNewWasImported;
        var there = comments.AlreadyThere switch
        {
            0 => null,
            _ => UiText.Plural(nameof(Strings.CommentsWereAlreadyInThePDF_Other), comments.AlreadyThere),
        };
        if (leftOut.Count == 0)
        {
            _toastService.ShowSuccess(summary, there);
            return;
        }
        await _dialogService.ShowMessageAsync(Strings.NotEverythingWasImported,
            $"{summary}.\n\n" + Lines(there == null ? leftOut : [there, .. leftOut]));
    }

    /// <summary>One line each, the first ones only: a data file can name thousands of fields.</summary>
    private static string Lines(IReadOnlyList<string> lines)
    {
        const int longest = 400;
        var shown = lines.Take(MaxLinesShown).Select(l => l.Length > longest ? l[..longest] + "…" : l);
        return string.Join('\n', lines.Count > MaxLinesShown ? shown.Append(UiText.Format(Strings.AndMore2, lines.Count - MaxLinesShown)) : shown);
    }
}
