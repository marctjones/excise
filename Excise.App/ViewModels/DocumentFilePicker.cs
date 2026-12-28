using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.App.Services.Host;

namespace Excise.App.ViewModels;

/// <summary>The file and folder pickers of the window's document commands: titles, filters and the picked paths.</summary>
internal sealed class DocumentFilePicker
{
    private readonly IFilePicker _filePicker;

    public DocumentFilePicker(IFilePicker filePicker)
    {
        _filePicker = filePicker;
    }

    // ── Test seams for the file/folder-picker page-organization commands (#816).
    //    Headless tests have no desktop ApplicationLifetime (GetMainWindow →
    //    null) AND Avalonia's IStorageProvider/IStorageFile are sealed against
    //    user implementation, so a fake provider is impossible. Instead these
    //    delegates intercept at the picked-PATH boundary: when set, the picker
    //    methods below return the injected paths and skip the real dialog,
    //    letting a test drive the actual COMMAND end-to-end. All null in
    //    production — the real storage provider is always used. ────────────────
    internal Func<bool, Task<IReadOnlyList<string>>>? PickPdfFilesOverride { get; set; }
    internal Func<Task<string?>>? PickSavePdfPathOverride { get; set; }
    internal Func<Task<string?>>? PickFolderOverride { get; set; }

    /// <summary>
    /// The Open picker, shared by File &gt; Open and by the tab strip's "+"
    /// button (#1628) so both offer the same filters and the same title.
    /// </summary>
    public Task<IReadOnlyList<string>> PickDocumentsToOpenAsync(bool allowMultiple) =>
        _filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = "Open",
            AllowMultiple = allowMultiple,
            Filters = [FilePickerFilters.PdfsAndImages],
        });

    /// <summary>
    /// Shows the picker for PDFs and images whose pages are wanted (#2375) and returns the selected local paths, or
    /// an empty list if cancelled / unavailable. Honors <see cref="PickPdfFilesOverride"/> in tests.
    /// </summary>
    public async Task<IReadOnlyList<string>> PickPageFilesAsync(string title, bool allowMultiple)
    {
        if (PickPdfFilesOverride != null)
            return await PickPdfFilesOverride(allowMultiple);

        return await _filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = title,
            AllowMultiple = allowMultiple,
            Filters = new[] { FilePickerFilters.PdfsAndImages },
        });
    }

    /// <summary>
    /// Shows the "save PDF as" picker and returns the chosen local path, or
    /// null if cancelled / unavailable. Honors <see cref="PickSavePdfPathOverride"/> in tests.
    /// </summary>
    public async Task<string?> PickSavePdfPathAsync(string title, string suggestedName, bool isSaveAs = false)
    {
        if (PickSavePdfPathOverride != null)
            return await PickSavePdfPathOverride();

        return await _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = title,
            DefaultExtension = "pdf",
            SuggestedFileName = suggestedName,
            Filters = new[] { FilePickerFilters.Pdf },
            IsSaveAs = isSaveAs,
        });
    }

    /// <summary>
    /// Shows the folder picker and returns the chosen local path, or null if
    /// cancelled / unavailable. Honors <see cref="PickFolderOverride"/> in tests.
    /// </summary>
    public async Task<string?> PickFolderAsync(string title)
    {
        if (PickFolderOverride != null)
            return await PickFolderOverride();

        return await _filePicker.PickFolderAsync(title);
    }
}
