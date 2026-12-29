using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.IO;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Interchange;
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
    }

    internal Task ExportCommentsAsync() => ExportAsync(
        "Export Comments", "Exporting comments", "_comments", FormsDataExport.Comments, file => file.Annotations.Count,
        "This PDF has no comments to export.");

    internal Task ExportFormDataAsync() => ExportAsync(
        "Export Form Data", "Exporting form data", "_data", FormsDataExport.FormValues, file => file.Fields.Count,
        "This PDF has no form fields.");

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
            _toastService.ShowError("The file was not exported", ex.Message);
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
            _toastService.ShowSuccess($"Exported to {Path.GetFileName(path)}", file.Notes.Count > 0 ? Lines(file.Notes) : null);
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
            Title = "Import Comments or Form Data",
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

            var named = name == null ? "" : $" It was made for “{name}”, which is not in the same folder.";
            if (!await _dialogService.ShowConfirmAsync("Choose the PDF",
                    $"“{Path.GetFileName(path)}” has only comments or form data, not the PDF they belong to.{named}\n\nChoose the PDF now?"))
            {
                return null;
            }
            var picked = await _filePicker.OpenFilesAsync(new OpenFilesRequest
            {
                Title = "Choose the PDF",
                Filters = [FilePickerFilters.Pdf],
            });
            return picked.Count > 0 ? picked[0] : null;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Opening a data file failed");
            await _dialogService.ShowMessageAsync("Cannot Open", $"“{Path.GetFileName(path)}” couldn't be opened. {ex.Message}");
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
            await _dialogService.ShowMessageAsync("Cannot Import", $"“{Path.GetFileName(path)}” was not imported. {ex.Message}");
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
            await _dialogService.ShowMessageAsync("Nothing to Import", Lines(["The file has no comments and no form data.", .. file.Notes]));
            return;
        }
        var withFields = file.Fields.Count > 0 && _host.EnsureDocumentPermission(DocumentAction.FillForms, "Importing form data");
        var withComments = file.Annotations.Count > 0 && _host.EnsureDocumentPermission(DocumentAction.Annotate, "Importing comments");
        if (!withFields && !withComments)
            return;
        if (withComments && file.BelongsTo(_documentService.GetCurrentDocument()!) == false
            && !await _dialogService.ShowConfirmAsync("Comments from Another PDF",
                "These comments were made on a different PDF, so they may land in the wrong places.\n\nImport them anyway?"))
        {
            return;
        }

        var (form, comments) = await _open.WhileBusyAsync("Importing…", _host, async Task<(FormImportResult?, CommentImportResult?)> () =>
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
        var what = fields.Count == 0 ? "Comments" : added.Count == 0 ? "Form Data" : "Comments and Form Data";
        _history.Push($"Import {what}",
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
            _annotationEdits.AdjustAnnotationBookkeeping(step);
        _host.RaiseDirtyStateChanged();
    }

    private async Task ReportAsync(FormImportResult form, CommentImportResult comments, IReadOnlyList<string> leftOut)
    {
        var done = new List<string>();
        if (form.Filled > 0)
            done.Add(form.Filled == 1 ? "1 field" : $"{form.Filled} fields");
        if (comments.Comments > 0)
            done.Add(comments.Comments == 1 ? "1 comment" : $"{comments.Comments} comments");
        var summary = done.Count > 0 ? $"Imported {string.Join(" and ", done)}" : "Nothing new was imported";
        var there = comments.AlreadyThere switch
        {
            0 => null,
            1 => "1 comment was already in the PDF.",
            _ => $"{comments.AlreadyThere} comments were already in the PDF.",
        };
        if (leftOut.Count == 0)
        {
            _toastService.ShowSuccess(summary, there);
            return;
        }
        await _dialogService.ShowMessageAsync("Not Everything Was Imported",
            $"{summary}.\n\n" + Lines(there == null ? leftOut : [there, .. leftOut]));
    }

    /// <summary>One line each, the first ones only: a data file can name thousands of fields.</summary>
    private static string Lines(IReadOnlyList<string> lines)
    {
        const int longest = 400;
        var shown = lines.Take(MaxLinesShown).Select(l => l.Length > longest ? l[..longest] + "…" : l);
        return string.Join('\n', lines.Count > MaxLinesShown ? shown.Append($"and {lines.Count - MaxLinesShown} more") : shown);
    }
}
