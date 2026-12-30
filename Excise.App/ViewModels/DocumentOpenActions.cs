using System;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.SingleView;
using Microsoft.Extensions.Logging;
using Excise.App.Workspace;

namespace Excise.App.ViewModels;

/// <summary>
/// Open, Open Recent and opening a file a command wrote (#2814): which file, and whether it goes in this
/// window. <see cref="DocumentLoadActions"/> then loads it.
/// </summary>
internal sealed class DocumentOpenActions
{
    private readonly ILogger _logger;
    private readonly DocumentLoadActions _loader;
    private readonly DocumentFilePicker _picker;
    private readonly SessionActions _session;
    private readonly WriteBackActions _writeBack;
    private readonly RecentFilesList _recentFiles;
    private readonly ToastService _toastService;
    private readonly IUnsavedChangesPrompt _prompt;

    internal DocumentOpenActions(
        ILogger logger,
        DocumentLoadActions loader,
        DocumentFilePicker picker,
        SessionActions session,
        WriteBackActions writeBack,
        RecentFilesList recentFiles,
        ToastService toastService,
        IUnsavedChangesPrompt prompt)
    {
        _logger = logger;
        _loader = loader;
        _picker = picker;
        _session = session;
        _writeBack = writeBack;
        _recentFiles = recentFiles;
        _toastService = toastService;
        _prompt = prompt;
    }

    internal async Task OpenFileAsync()
    {
        _logger.LogInformation("Open file command triggered");

        // #1463: in a multi-document workspace the file may open in another
        // window or tab, and then nothing here is discarded.
        var host = _session.SessionHost;
        var opensElsewhere = host?.OpensDocumentsElsewhere == true;

        // #1233: replacing the open document discards its unsaved edits just
        // as surely as closing the window does. Ask BEFORE the picker, so a
        // user who decides to keep the current document isn't made to choose a
        // file first and then be told it was pointless.
        // #2551: Don't Save leaves the document marked unsaved until the new file replaces it,
        // because the picker can still be cancelled. Loading a file resets the count.
        if (!opensElsewhere &&
            await _prompt.AskAboutUnsavedChangesAsync(Strings.OpenADifferentDocument) == UnsavedChangesDecision.Cancel)
            return;

        var files = await _picker.PickDocumentsToOpenAsync(allowMultiple: opensElsewhere);

        if (files.Count == 0)
        {
            _logger.LogInformation("Open dialog cancelled");
            return;
        }

        if (host != null)
        {
            await host.OpenDocumentsAsync(files, replaceConfirmed: !opensElsewhere);
            return;
        }

        var filePath = files[0];

        await _loader.LoadDocumentAsync(filePath);
    }

    internal async Task LoadRecentFileAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            _logger.LogWarning("Recent file path is empty");
            return;
        }

        if (_writeBack.Copies is { } copies && OpenedCopies.Owns(filePath))
        {
            // #2679: only its address was kept.
            if (!await copies.RefreshAsync(filePath))
            {
                _toastService.ShowError(Strings.TheFileCouldNotBeOpened, Strings.ItMayHaveBeenMovedOr);
                _recentFiles.Remove(filePath);
                return;
            }
        }
        else if (!File.Exists(filePath))
        {
            _logger.LogWarning("Recent file not found: {FilePath}", filePath);
            // Issue #25: Remove deleted file from recent files list
            _recentFiles.Remove(filePath);
            return;
        }

        await OpenPathAsync(filePath);
    }

    /// <summary>The Open button on the message after a command wrote a new file (#2603).</summary>
    internal async Task OpenSavedFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            _toastService.ShowError(Strings.TheFileIsNoLongerThere, path);
            return;
        }

        try
        {
            await OpenPathAsync(path);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error opening a file just saved");
            _toastService.ShowError(Strings.FailedToOpenTheFile, ex.Message);
        }
#pragma warning restore CA1031
    }

    internal async Task OpenPathAsync(string filePath)
    {
        // #1463: the workspace decides where the file goes, and asks about
        // unsaved changes only when it replaces this session's document.
        if (_session.SessionHost is { } host)
        {
            await host.OpenDocumentsAsync([filePath], replaceConfirmed: false);
            return;
        }

        // #1233: same document-replacement hazard as File ▸ Open.
        if (!await _prompt.ConfirmDiscardUnsavedChangesAsync(Strings.OpenADifferentDocument))
            return;

        await _loader.LoadDocumentAsync(filePath);
    }
}
