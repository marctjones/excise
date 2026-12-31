using System.Reactive;
using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>The panes the one left sidebar can show, one at a time (#2452).</summary>
internal enum SidebarPane
{
    Thumbnails,
    Outline,
    Bookmarks,
    Comments,
    Attachments,
    CopyHistory,
    HiddenContent,
    RedactionAudit,
    Assistant,
}

/// <summary>
/// The left sidebar (#2452, #2814): one sidebar, one pane at a time. The view-model repeats
/// the property names bindings use.
/// </summary>
internal sealed class SidebarActions : ViewModelBase
{
    private readonly OpenDocument _document;
    private readonly FullScreenMode _fullScreen;
    private readonly DocumentOutline _outline;
    private readonly BookmarksPaneViewModel _bookmarks;
    private readonly CommentsPaneViewModel _comments;
    private readonly DocumentAttachmentsViewModel _attachments;
    private readonly AssistantPaneViewModel _assistant;

    internal SidebarActions(
        OpenDocument document,
        FullScreenMode fullScreen,
        DocumentOutline outline,
        BookmarksPaneViewModel bookmarks,
        CommentsPaneViewModel comments,
        DocumentAttachmentsViewModel attachments,
        AssistantPaneViewModel assistant)
    {
        _document = document;
        _fullScreen = fullScreen;
        _outline = outline;
        _bookmarks = bookmarks;
        _comments = comments;
        _attachments = attachments;
        _assistant = assistant;
        ToggleSidebarCommand = ReactiveCommand.Create(ToggleSidebar);
        SelectSidebarPaneCommand = ReactiveCommand.Create<SidebarPane>(SelectSidebarPane);
        ToggleOutlineCommand = ReactiveCommand.Create(ToggleOutlineSidebar);
        ToggleThumbnailsCommand = ReactiveCommand.Create(ToggleThumbnailsSidebar);
        ToggleBookmarksCommand = ReactiveCommand.Create(ToggleBookmarksSidebar);
        ToggleCommentsCommand = ReactiveCommand.Create(ToggleCommentsSidebar);
        ToggleAttachmentsCommand = ReactiveCommand.Create(ToggleAttachmentsSidebar);
        ToggleCopyHistoryCommand = ReactiveCommand.Create(ToggleCopyHistorySidebar);
        ToggleAssistantCommand = ReactiveCommand.Create(ToggleAssistantSidebar);
    }

    /// <summary>#2452 — View ▸ Sidebar and the toolbar's sidebar button.</summary>
    public ReactiveCommand<Unit, Unit> ToggleSidebarCommand { get; }

    /// <summary>#2452 — the switcher at the top of the sidebar.</summary>
    public ReactiveCommand<SidebarPane, Unit> SelectSidebarPaneCommand { get; }

    /// <summary>View ▸ Outline; the menu item is enabled when the document has an outline (#2452).</summary>
    public ReactiveCommand<Unit, Unit> ToggleOutlineCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleThumbnailsCommand { get; }

    /// <summary>#2379 — View ▸ Bookmarks; the menu item is enabled when the reader has bookmarked a page.</summary>
    public ReactiveCommand<Unit, Unit> ToggleBookmarksCommand { get; }

    /// <summary>#2372 — View ▸ Comments; the menu item is enabled when the document has comments.</summary>
    public ReactiveCommand<Unit, Unit> ToggleCommentsCommand { get; }

    /// <summary>#1563 — View ▸ Attachments; the menu item is enabled when the document has attachments (#2452).</summary>
    public ReactiveCommand<Unit, Unit> ToggleAttachmentsCommand { get; }

    /// <summary>#2540 — View ▸ Copy History.</summary>
    public ReactiveCommand<Unit, Unit> ToggleCopyHistoryCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleAssistantCommand { get; }

    private bool _isSidebarOpen = true;
    private SidebarPane _chosenSidebarPane = SidebarPane.Thumbnails;
    private bool _isCopyHistoryOffered;
    private bool _isAssistantOffered;

    /// <summary>The panes that check the open document. Only their menu items open them, and they go with the document.</summary>
    private readonly HashSet<SidebarPane> _offeredChecks = [];
    private SidebarPane _paneBeforeChecks = SidebarPane.Thumbnails;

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

    public bool IsSidebarVisible => _isSidebarOpen && _document.IsLoaded && !_fullScreen.IsOn;

    public SidebarPane ActiveSidebarPane =>
        IsSidebarPaneAvailable(_chosenSidebarPane) ? _chosenSidebarPane : SidebarPane.Thumbnails;

    public bool IsSidebarPaneAvailable(SidebarPane pane) => pane switch
    {
        SidebarPane.Outline => _outline.HasNodes,
        SidebarPane.Bookmarks => _bookmarks.HasBookmarks,
        SidebarPane.Comments => _comments.HasComments,
        SidebarPane.Attachments => _attachments.HasAttachments,
        SidebarPane.CopyHistory => IsCopyHistoryOffered,
        SidebarPane.Assistant => IsAssistantOffered,
        SidebarPane.HiddenContent or SidebarPane.RedactionAudit => _offeredChecks.Contains(pane),
        _ => true,
    };

    public bool HasSidebarPaneChoice => _outline.HasNodes || _bookmarks.HasBookmarks || _comments.HasComments || _attachments.HasAttachments || IsCopyHistoryOffered || IsAssistantOffered || _offeredChecks.Count > 0;

    public bool IsCopyHistoryOffered => _isCopyHistoryOffered;

    public bool IsAssistantOffered => _isAssistantOffered;

    public bool IsHiddenContentOffered => _offeredChecks.Contains(SidebarPane.HiddenContent);

    public bool IsRedactionAuditOffered => _offeredChecks.Contains(SidebarPane.RedactionAudit);

    private static bool IsCheck(SidebarPane pane) => pane is SidebarPane.HiddenContent or SidebarPane.RedactionAudit;

    public string SidebarTitle => ActiveSidebarPane switch
    {
        SidebarPane.Outline => Strings.Outline,
        SidebarPane.Bookmarks => Strings.Bookmarks,
        SidebarPane.Comments => Strings.Comments,
        SidebarPane.Attachments => Strings.Attachments,
        SidebarPane.CopyHistory => Strings.CopyHistory,
        SidebarPane.Assistant => Strings.Assistant,
        SidebarPane.HiddenContent => Strings.HiddenContent,
        SidebarPane.RedactionAudit => Strings.RedactionAudit_Title,
        _ => Strings.Thumbnails,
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

    public bool IsRedactionAuditSidebarVisible => IsSidebarShowing(SidebarPane.RedactionAudit);

    public void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    public void ToggleThumbnailsSidebar() => IsThumbnailsSidebarVisible = !IsThumbnailsSidebarVisible;

    public void ToggleOutlineSidebar()
    {
        if (_outline.HasNodes)
            IsOutlineSidebarVisible = !IsOutlineSidebarVisible;
    }

    public void ToggleBookmarksSidebar()
    {
        if (_bookmarks.HasBookmarks)
            IsBookmarksSidebarVisible = !IsBookmarksSidebarVisible;
    }

    public void ToggleCommentsSidebar()
    {
        if (_comments.HasComments)
            IsCommentsSidebarVisible = !IsCommentsSidebarVisible;
    }

    public void ToggleAttachmentsSidebar()
    {
        if (_attachments.HasAttachments)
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
            _assistant.Refresh();
        RaiseSidebarChanged();
    }

    internal string ChosenSidebarPaneName =>
        (IsCheck(_chosenSidebarPane) ? _paneBeforeChecks : _chosenSidebarPane).ToString();

    /// <summary>The document closes: the panes that check it go, and the one the user had before them comes back.</summary>
    internal void WithdrawChecks()
    {
        if (_offeredChecks.Count == 0)
            return;
        if (IsCheck(_chosenSidebarPane))
            _chosenSidebarPane = _paneBeforeChecks;
        _offeredChecks.Clear();
        RaiseSidebarChanged();
    }

    /// <summary>
    /// ISO 32000-2 §7.7.2 /PageMode: a document can ask to open on its outline, its attachments or
    /// its thumbnails. That request wins over the remembered pane when the document can fill it.
    /// UseNone (the default) and the full-screen and layer modes leave the user's choice alone:
    /// many producers write UseNone without meaning "close the reader's sidebar".
    /// </summary>
    internal void ApplyDocumentPageMode()
    {
        var requested = _document.Pdf?.Catalog.ResolveName(_document.Pdf, "PageMode") switch
        {
            "UseOutlines" => SidebarPane.Outline,
            "UseThumbs" => SidebarPane.Thumbnails,
            _ => (SidebarPane?)null,
        };
        if (requested is { } pane && IsSidebarPaneAvailable(pane))
            SetSidebarPaneShown(pane, true);
    }

    /// <summary>The same for a document that asks for its attachments, once they are listed.</summary>
    internal void ShowAttachmentsIfRequested()
    {
        if (_document.Pdf?.Catalog.ResolveName(_document.Pdf, "PageMode") == "UseAttachments"
            && IsSidebarPaneAvailable(SidebarPane.Attachments))
            SetSidebarPaneShown(SidebarPane.Attachments, true);
    }

    private bool IsSidebarShowing(SidebarPane pane) => _isSidebarOpen && ActiveSidebarPane == pane;

    internal void SetSidebarPaneShown(SidebarPane pane, bool shown)
    {
        if (shown)
        {
            if (IsCheck(pane))
            {
                if (!IsCheck(_chosenSidebarPane))
                    _paneBeforeChecks = _chosenSidebarPane;
                _offeredChecks.Add(pane);
            }
            _chosenSidebarPane = pane;
            _isCopyHistoryOffered |= pane == SidebarPane.CopyHistory;
            _isAssistantOffered |= pane == SidebarPane.Assistant;
            if (pane == SidebarPane.Assistant)
                _assistant.Refresh();
            _isSidebarOpen = true;
        }
        else if (IsSidebarShowing(pane))
        {
            _isSidebarOpen = false;
        }
        RaiseSidebarChanged();
    }

    /// <summary>What the panes can show, or whether the sidebar shows, may have changed.</summary>
    internal void RaiseSidebarChanged()
    {
        this.RaisePropertyChanged(nameof(IsSidebarOpen));
        this.RaisePropertyChanged(nameof(IsSidebarVisible));
        this.RaisePropertyChanged(nameof(ActiveSidebarPane));
        this.RaisePropertyChanged(nameof(HasSidebarPaneChoice));
        this.RaisePropertyChanged(nameof(SidebarTitle));
        this.RaisePropertyChanged(nameof(IsThumbnailsSidebarVisible));
        this.RaisePropertyChanged(nameof(IsOutlineSidebarVisible));
        this.RaisePropertyChanged(nameof(IsBookmarksSidebarVisible));
        this.RaisePropertyChanged(nameof(IsCommentsSidebarVisible));
        this.RaisePropertyChanged(nameof(IsAttachmentsSidebarVisible));
        this.RaisePropertyChanged(nameof(IsCopyHistoryOffered));
        this.RaisePropertyChanged(nameof(IsCopyHistorySidebarVisible));
        this.RaisePropertyChanged(nameof(IsAssistantOffered));
        this.RaisePropertyChanged(nameof(IsAssistantSidebarVisible));
        this.RaisePropertyChanged(nameof(IsHiddenContentOffered));
        this.RaisePropertyChanged(nameof(IsHiddenContentSidebarVisible));
        this.RaisePropertyChanged(nameof(IsRedactionAuditOffered));
        this.RaisePropertyChanged(nameof(IsRedactionAuditSidebarVisible));
    }
}
