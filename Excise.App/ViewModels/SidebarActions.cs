using System;
using System.ComponentModel;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The left sidebar (#2452, #2814): one sidebar, one pane at a time. The view-model keeps
/// the bound property names and forwards.
/// </summary>
internal sealed class SidebarActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;

    internal SidebarActions(MainWindowViewModel vm, OpenDocument document)
    {
        _vm = vm;
        _document = document;
    }

    private bool _isSidebarOpen = true;
    private SidebarPane _chosenSidebarPane = SidebarPane.Thumbnails;
    private bool _isCopyHistoryOffered;
    private bool _isAssistantOffered;
    private SidebarPane? _paneBeforeHiddenContent;

    public bool IsSidebarOpen
    {
        get => _isSidebarOpen;
        set
        {
            if (_isSidebarOpen == value)
                return;
            _isSidebarOpen = value;
            RaiseSidebarChanged();
        }
    }

    public bool IsSidebarVisible => _isSidebarOpen && _document.IsLoaded && !_vm.IsFullScreen;

    public SidebarPane ActiveSidebarPane =>
        IsSidebarPaneAvailable(_chosenSidebarPane) ? _chosenSidebarPane : SidebarPane.Thumbnails;

    public bool IsSidebarPaneAvailable(SidebarPane pane) => pane switch
    {
        SidebarPane.Outline => _vm.HasOutline,
        SidebarPane.Bookmarks => _vm.HasBookmarks,
        SidebarPane.Comments => _vm.HasComments,
        SidebarPane.Attachments => _vm.HasAttachments,
        SidebarPane.CopyHistory => IsCopyHistoryOffered,
        SidebarPane.Assistant => IsAssistantOffered,
        SidebarPane.HiddenContent => IsHiddenContentOffered,
        _ => true,
    };

    public bool HasSidebarPaneChoice => _vm.HasOutline || _vm.HasBookmarks || _vm.HasComments || _vm.HasAttachments || IsCopyHistoryOffered || IsAssistantOffered || IsHiddenContentOffered;

    public bool IsCopyHistoryOffered => _isCopyHistoryOffered;

    public bool IsAssistantOffered => _isAssistantOffered;

    public bool IsHiddenContentOffered => _paneBeforeHiddenContent != null;

    public string SidebarTitle => ActiveSidebarPane switch
    {
        SidebarPane.Outline => "Outline",
        SidebarPane.Bookmarks => "Bookmarks",
        SidebarPane.Comments => "Comments",
        SidebarPane.Attachments => "Attachments",
        SidebarPane.CopyHistory => "Copy History",
        SidebarPane.Assistant => "Assistant",
        SidebarPane.HiddenContent => "Hidden Content",
        _ => "Thumbnails",
    };

    public bool IsThumbnailsSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Thumbnails);
        set => SetSidebarPaneShown(SidebarPane.Thumbnails, value);
    }

    public bool IsOutlineSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Outline);
        set => SetSidebarPaneShown(SidebarPane.Outline, value);
    }

    public bool IsBookmarksSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Bookmarks);
        set => SetSidebarPaneShown(SidebarPane.Bookmarks, value);
    }

    public bool IsCommentsSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Comments);
        set => SetSidebarPaneShown(SidebarPane.Comments, value);
    }

    public bool IsAttachmentsSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Attachments);
        set => SetSidebarPaneShown(SidebarPane.Attachments, value);
    }

    public bool IsCopyHistorySidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.CopyHistory);
        set => SetSidebarPaneShown(SidebarPane.CopyHistory, value);
    }

    public bool IsAssistantSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Assistant);
        set => SetSidebarPaneShown(SidebarPane.Assistant, value);
    }

    public bool IsHiddenContentSidebarVisible => IsSidebarShowing(SidebarPane.HiddenContent);

    public void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    public void ToggleThumbnailsSidebar() => IsThumbnailsSidebarVisible = !IsThumbnailsSidebarVisible;

    public void ToggleOutlineSidebar()
    {
        if (_vm.HasOutline)
            IsOutlineSidebarVisible = !IsOutlineSidebarVisible;
    }

    public void ToggleBookmarksSidebar()
    {
        if (_vm.HasBookmarks)
            IsBookmarksSidebarVisible = !IsBookmarksSidebarVisible;
    }

    public void ToggleCommentsSidebar()
    {
        if (_vm.HasComments)
            IsCommentsSidebarVisible = !IsCommentsSidebarVisible;
    }

    public void ToggleAttachmentsSidebar()
    {
        if (_vm.HasAttachments)
            IsAttachmentsSidebarVisible = !IsAttachmentsSidebarVisible;
    }

    public void ToggleCopyHistorySidebar() => IsCopyHistorySidebarVisible = !IsCopyHistorySidebarVisible;

    public void ToggleAssistantSidebar() => IsAssistantSidebarVisible = !IsAssistantSidebarVisible;

    public void SelectSidebarPane(SidebarPane pane) => SetSidebarPaneShown(pane, true);

    internal void ApplySidebarPreference(bool open, string? pane)
    {
        _isSidebarOpen = open;
        if (Enum.TryParse<SidebarPane>(pane, out var parsed))
            _chosenSidebarPane = parsed;
        _isCopyHistoryOffered = _chosenSidebarPane == SidebarPane.CopyHistory;
        _isAssistantOffered = _chosenSidebarPane == SidebarPane.Assistant;
        if (_isAssistantOffered)
            _vm.Assistant.Refresh();
        RaiseSidebarChanged();
    }

    internal string ChosenSidebarPaneName =>
        (_chosenSidebarPane == SidebarPane.HiddenContent ? _paneBeforeHiddenContent ?? SidebarPane.Thumbnails : _chosenSidebarPane)
        .ToString();

    internal void WithdrawHiddenContentPane()
    {
        if (_paneBeforeHiddenContent == null)
            return;
        if (_chosenSidebarPane == SidebarPane.HiddenContent)
            _chosenSidebarPane = _paneBeforeHiddenContent.Value;
        _paneBeforeHiddenContent = null;
        RaiseSidebarChanged();
    }

    internal void ApplyDocumentPageMode()
    {
        var requested = _document.Pdf?.Catalog.GetNameOrNull("PageMode") switch
        {
            "UseOutlines" => SidebarPane.Outline,
            "UseAttachments" => SidebarPane.Attachments,
            "UseThumbs" => SidebarPane.Thumbnails,
            _ => (SidebarPane?)null,
        };
        if (requested is { } pane && IsSidebarPaneAvailable(pane))
            SetSidebarPaneShown(pane, true);
    }

    private bool IsSidebarShowing(SidebarPane pane) => _isSidebarOpen && ActiveSidebarPane == pane;

    internal void SetSidebarPaneShown(SidebarPane pane, bool shown)
    {
        if (shown)
        {
            if (pane == SidebarPane.HiddenContent && _chosenSidebarPane != SidebarPane.HiddenContent)
                _paneBeforeHiddenContent = _chosenSidebarPane;
            _chosenSidebarPane = pane;
            _isCopyHistoryOffered |= pane == SidebarPane.CopyHistory;
            _isAssistantOffered |= pane == SidebarPane.Assistant;
            if (pane == SidebarPane.Assistant)
                _vm.Assistant.Refresh();
            _isSidebarOpen = true;
        }
        else if (IsSidebarShowing(pane))
        {
            _isSidebarOpen = false;
        }
        RaiseSidebarChanged();
    }

    internal void RaiseSidebarWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.IsDocumentLoaded) or nameof(MainWindowViewModel.HasOutline) or nameof(MainWindowViewModel.HasBookmarks) or nameof(MainWindowViewModel.HasComments) or nameof(MainWindowViewModel.HasAttachments))
            RaiseSidebarChanged();
        if (e.PropertyName is nameof(MainWindowViewModel.IsDocumentLoaded))
        {
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsSelectTextToolSelected));
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.HasSignatures));
        }
    }

    internal void RaiseSidebarChanged()
    {
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsSidebarOpen));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsSidebarVisible));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.ActiveSidebarPane));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.HasSidebarPaneChoice));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.SidebarTitle));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsThumbnailsSidebarVisible));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsOutlineSidebarVisible));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsBookmarksSidebarVisible));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsCommentsSidebarVisible));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.MarkedCommentArea));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsAttachmentsSidebarVisible));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsCopyHistoryOffered));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsCopyHistorySidebarVisible));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsAssistantOffered));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsAssistantSidebarVisible));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsHiddenContentOffered));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsHiddenContentSidebarVisible));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.MarkedHiddenContentArea));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.AttachmentsNoticeMessage));
    }
}
