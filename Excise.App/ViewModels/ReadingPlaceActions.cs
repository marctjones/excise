using System;
using System.IO;
using System.Linq;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>The page and zoom a document was last read at: kept when it closes, put back when it opens.</summary>
internal sealed class ReadingPlaceActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PageNavigationViewModel _navigation;
    private readonly ISettingsStore _settings;
    private readonly WriteBackActions _writeBack;

    internal ReadingPlaceActions(
        ILogger logger,
        OpenDocument document,
        PageNavigationViewModel navigation,
        ISettingsStore settings,
        WriteBackActions writeBack)
    {
        _logger = logger;
        _document = document;
        _navigation = navigation;
        _settings = settings;
        _writeBack = writeBack;
    }

    /// <summary>
    /// Restore document state (zoom level and last page index) from persisted settings.
    /// Called after a document is successfully loaded.
    /// </summary>
    internal void Restore(string filePath)
    {
        try
        {
            var docState = _settings.Load().DocumentStates.FirstOrDefault(d =>
                Path.GetFullPath(d.FilePath) == Path.GetFullPath(filePath));

            if (docState != null)
            {
                _logger.LogInformation("Restoring document state: ZoomLevel={Zoom}, LastPageIndex={Page}",
                    docState.ZoomLevel, docState.LastPageIndex);

                // Restore zoom level
                if (docState.ZoomLevel > 0 &&
                    docState.ZoomLevel <= DocumentViewportSession.MaximumZoom)
                {
                    _navigation.RestoreManualZoom(docState.ZoomLevel);
                    _logger.LogDebug("Zoom restored: {Zoom}", docState.ZoomLevel);
                }

                // Restore last page index
                if (docState.LastPageIndex >= 0 && docState.LastPageIndex < _document.PageCount)
                {
                    _navigation.GoToPage(docState.LastPageIndex);
                    _logger.LogDebug("Page restored: {Page}", docState.LastPageIndex);
                }
            }
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to restore document state for {FilePath}", filePath);
            // Don't fail document load if state restoration fails
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Save document state (zoom level and current page) to persistent settings.
    /// Called when the document is being closed.
    /// </summary>
    internal void Save()
    {
        try
        {
            if (string.IsNullOrEmpty(_document.WorkingPath) || !_document.IsLoaded)
                return;

            var filePath = _document.FilePath;
            // On a phone (#2679), 0 leaves the page fitted to the screen, which may have been turned by then.
            var zoom = _writeBack.Copies != null && _navigation.FitMode != ZoomFitMode.Manual ? 0 : _navigation.ZoomLevel;
            var pageIndex = _navigation.CurrentPageIndex;
            _settings.Update(settings => settings.UpdateDocumentState(filePath, zoom, pageIndex));
            _logger.LogDebug("Document state saved for {FilePath}: Zoom={Zoom}, Page={Page}",
                _document.WorkingPath, _navigation.ZoomLevel, _navigation.CurrentPageIndex);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Failed to save document state");
        }
    }
}
