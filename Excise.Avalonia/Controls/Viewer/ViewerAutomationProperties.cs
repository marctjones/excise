using System;
using Avalonia.Automation;
using Avalonia.Automation.Peers;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The viewer's own automation name, status, help text and page-text preview (#631, #2303, #2814).
/// Structure-tree reading stays on <see cref="ViewerAccessibility"/>.
/// </summary>
internal sealed class ViewerAutomationProperties
{
    private readonly PdfViewerControl _viewer;

    internal ViewerAutomationProperties(PdfViewerControl viewer) => _viewer = viewer;

    internal bool PeerCreated { get; set; }

    private object? _announcedTextDocument;
    private int _announcedTextPage = -1;
    private long _announcedTextRenderVersion = -1;
    private object? _helpPreviewDocument;
    private int _helpPreviewPage = -1;
    private long _helpPreviewRenderVersion = -1;
    private string _helpPreview = string.Empty;

    internal void Update()
    {
        string name = _viewer.Document == null
            ? "PDF viewer, no document loaded"
            : $"PDF viewer, page {_viewer.CurrentPage} of {_viewer.Document.PageCount}";
        AutomationProperties.SetName(_viewer, name);

        string status = _viewer.Document == null
            ? $"No document loaded; zoom {_viewer.ZoomLevel:P0}; {ViewModeDescription(_viewer.ViewMode)}"
            : $"Page {_viewer.CurrentPage} of {_viewer.Document.PageCount}; zoom {_viewer.ZoomLevel:P0}; {ViewModeDescription(_viewer.ViewMode)}";
        AutomationProperties.SetItemStatus(_viewer, status);

        AutomationProperties.SetHelpText(_viewer, BuildHelpText());

        NotifyPageTextChangedIfNeeded();
    }

    /// <summary>
    /// A client attached after the page was shown: the help text was built
    /// without its page-text preview (#2303), so build it now. Avalonia
    /// stores the peer only after this factory returns, so FromElement is
    /// still null here; the flag carries the answer instead.
    /// </summary>
    internal AutomationPeer CreatePeer()
    {
        var peer = new Excise.Avalonia.Automation.PdfViewerAutomationPeer(_viewer);
        PeerCreated = true;
        AutomationProperties.SetHelpText(_viewer, BuildHelpText());
        return peer;
    }

    internal void NotifyPageTextChangedIfNeeded()
    {
        if (ReferenceEquals(_announcedTextDocument, _viewer.Document)
            && _announcedTextPage == _viewer.CurrentPage
            && _announcedTextRenderVersion == _viewer.RenderVersion)
            return;

        _announcedTextDocument = _viewer.Document;
        _announcedTextPage = _viewer.CurrentPage;
        _announcedTextRenderVersion = _viewer.RenderVersion;

        (ControlAutomationPeer.FromElement(_viewer) as Excise.Avalonia.Automation.PdfViewerAutomationPeer)
            ?.NotifyPageTextChanged();
    }

    internal void NotifyPageTextChanged()
    {
        (ControlAutomationPeer.FromElement(_viewer) as Excise.Avalonia.Automation.PdfViewerAutomationPeer)
            ?.NotifyPageTextChanged();
    }

    private string BuildHelpText()
    {
        const string keys = "Use Page Up and Page Down to change pages. Use Control plus Plus, Minus, or 0 to change zoom.";
        if (_viewer.Document == null || _viewer.CurrentPage < 1 || _viewer.CurrentPage > _viewer.Document.PageCount)
            return keys;

        if (!PeerCreated)
            return $"{ViewModeDescription(_viewer.ViewMode)}. {keys}";

        string preview = CurrentPageTextPreview();
        return string.IsNullOrWhiteSpace(preview)
            ? $"{ViewModeDescription(_viewer.ViewMode)}. {keys}"
            : $"{ViewModeDescription(_viewer.ViewMode)}. Current page text preview: {preview}. {keys}";
    }

    private string CurrentPageTextPreview()
    {
        if (!ReferenceEquals(_helpPreviewDocument, _viewer.Document)
            || _helpPreviewPage != _viewer.CurrentPage
            || _helpPreviewRenderVersion != _viewer.RenderVersion)
        {
            _helpPreview = ExtractCurrentPageTextPreview(maxLength: 500);
            _helpPreviewDocument = _viewer.Document;
            _helpPreviewPage = _viewer.CurrentPage;
            _helpPreviewRenderVersion = _viewer.RenderVersion;
        }
        return _helpPreview;
    }

    private string ExtractCurrentPageTextPreview(int maxLength)
    {
        try
        {
            if (_viewer.Document == null || _viewer.CurrentPage < 1 || _viewer.CurrentPage > _viewer.Document.PageCount)
                return string.Empty;

            string text = _viewer.Document.GetPage(_viewer.CurrentPage).Text ?? string.Empty;
            text = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length <= maxLength)
                return text;

            return text[..maxLength] + "...";
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return string.Empty;
        }
    }

    private static string ViewModeDescription(PdfViewMode mode) =>
        mode == PdfViewMode.Continuous ? "continuous reading view" : "single-page editing view";
}
