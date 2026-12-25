using System;
using System.ComponentModel;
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
}

/// <summary>
/// The left sidebar (#2452): one sidebar, one pane at a time, chosen with a switcher, the way
/// Preview, Okular, Evince and SumatraPDF do it. A pane the document cannot fill is not offered:
/// Outline needs an outline, Bookmarks a bookmark of the reader's own (#2379), Comments needs comments (#2372) and Attachments needs embedded files. Thumbnails always can.
/// Copy History (#2540) is off until View ▸ Copy History opens it, and is in the switcher from then on.
/// Hidden Content (#2687) is offered once Tools ▸ Audit opens it, until the document closes. With no
/// document open the sidebar is hidden, so an empty window gives the page area the whole width.
/// </summary>
/// <remarks>
/// <see cref="IsSidebarOpen"/> and the chosen pane are the user's choice and persist in
/// window.json. The pane shown is the chosen one when the document has it, else Thumbnails, so
/// choosing Outline once keeps opening books on their outline without leaving an empty pane for
/// documents that have none.
/// </remarks>
internal partial class MainWindowViewModel
{
    private bool _isSidebarOpen = true;
    private SidebarPane _chosenSidebarPane = SidebarPane.Thumbnails;
    private bool _isCopyHistoryOffered;

    /// <summary>The user's pane from before Hidden Content was opened, which comes back when the document closes.</summary>
    private SidebarPane? _paneBeforeHiddenContent;

    /// <summary>The user's choice: the sidebar is open (it still hides with no document).</summary>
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

    /// <summary>The sidebar host is on screen: the user wants it and there is a document to show.</summary>
    public bool IsSidebarVisible => _isSidebarOpen && IsDocumentLoaded && !IsFullScreen;

    /// <summary>The pane the sidebar shows: the chosen one when the document can fill it, else Thumbnails.</summary>
    public SidebarPane ActiveSidebarPane =>
        IsSidebarPaneAvailable(_chosenSidebarPane) ? _chosenSidebarPane : SidebarPane.Thumbnails;

    /// <summary>Whether the open document can fill <paramref name="pane"/>.</summary>
    public bool IsSidebarPaneAvailable(SidebarPane pane) => pane switch
    {
        SidebarPane.Outline => HasOutline,
        SidebarPane.Bookmarks => HasBookmarks,
        SidebarPane.Comments => HasComments,
        SidebarPane.Attachments => HasAttachments,
        SidebarPane.CopyHistory => IsCopyHistoryOffered,
        SidebarPane.HiddenContent => IsHiddenContentOffered,
        _ => true,
    };

    /// <summary>The switcher shows only when there is more than one pane to switch between.</summary>
    public bool HasSidebarPaneChoice => HasOutline || HasBookmarks || HasComments || HasAttachments || IsCopyHistoryOffered || IsHiddenContentOffered;

    /// <summary>The switcher offers Copy History: the user has opened it, now or when the window was last used (#2540).</summary>
    public bool IsCopyHistoryOffered => _isCopyHistoryOffered;

    /// <summary>The switcher offers Hidden Content: the user has opened it for this document (#2687).</summary>
    public bool IsHiddenContentOffered => _paneBeforeHiddenContent != null;

    /// <summary>The title over the pane, for when the switcher is hidden.</summary>
    public string SidebarTitle => ActiveSidebarPane switch
    {
        SidebarPane.Outline => "Outline",
        SidebarPane.Bookmarks => "Bookmarks",
        SidebarPane.Comments => "Comments",
        SidebarPane.Attachments => "Attachments",
        SidebarPane.CopyHistory => "Copy History",
        SidebarPane.HiddenContent => "Hidden Content",
        _ => "Thumbnails",
    };

    /// <summary>The sidebar is open on Thumbnails. Setting it true opens the sidebar on Thumbnails.</summary>
    public bool IsThumbnailsSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Thumbnails);
        set => SetSidebarPaneShown(SidebarPane.Thumbnails, value);
    }

    /// <summary>The sidebar is open on the Outline. Setting it true chooses Outline.</summary>
    public bool IsOutlineSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Outline);
        set => SetSidebarPaneShown(SidebarPane.Outline, value);
    }

    /// <summary>The sidebar is open on Bookmarks. Setting it true chooses Bookmarks.</summary>
    public bool IsBookmarksSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Bookmarks);
        set => SetSidebarPaneShown(SidebarPane.Bookmarks, value);
    }

    /// <summary>The sidebar is open on Comments. Setting it true chooses Comments.</summary>
    public bool IsCommentsSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Comments);
        set => SetSidebarPaneShown(SidebarPane.Comments, value);
    }

    /// <summary>The sidebar is open on Attachments. Setting it true chooses Attachments.</summary>
    public bool IsAttachmentsSidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.Attachments);
        set => SetSidebarPaneShown(SidebarPane.Attachments, value);
    }

    /// <summary>The sidebar is open on Copy History. Setting it true chooses Copy History.</summary>
    public bool IsCopyHistorySidebarVisible
    {
        get => IsSidebarShowing(SidebarPane.CopyHistory);
        set => SetSidebarPaneShown(SidebarPane.CopyHistory, value);
    }

    /// <summary>The sidebar is open on Hidden Content.</summary>
    public bool IsHiddenContentSidebarVisible => IsSidebarShowing(SidebarPane.HiddenContent);

    /// <summary>View ▸ Sidebar and the toolbar's sidebar button.</summary>
    public void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    /// <summary>View ▸ Thumbnails: shows the pane, or hides the sidebar when it already shows it.</summary>
    public void ToggleThumbnailsSidebar() => IsThumbnailsSidebarVisible = !IsThumbnailsSidebarVisible;

    /// <summary>
    /// View ▸ Outline (Ctrl+Shift+O): shows the pane, or hides the sidebar when it already shows
    /// it. Does nothing when the document has no outline: the menu item is disabled then, and the
    /// shortcut must not open a sidebar on some other pane.
    /// </summary>
    public void ToggleOutlineSidebar()
    {
        if (HasOutline)
            IsOutlineSidebarVisible = !IsOutlineSidebarVisible;
    }

    /// <summary>View ▸ Bookmarks: as <see cref="ToggleOutlineSidebar"/>, for the reader's bookmarks.</summary>
    public void ToggleBookmarksSidebar()
    {
        if (HasBookmarks)
            IsBookmarksSidebarVisible = !IsBookmarksSidebarVisible;
    }

    /// <summary>View ▸ Comments: as <see cref="ToggleOutlineSidebar"/>, for comments.</summary>
    public void ToggleCommentsSidebar()
    {
        if (HasComments)
            IsCommentsSidebarVisible = !IsCommentsSidebarVisible;
    }

    /// <summary>View ▸ Attachments: as <see cref="ToggleOutlineSidebar"/>, for attachments.</summary>
    public void ToggleAttachmentsSidebar()
    {
        if (HasAttachments)
            IsAttachmentsSidebarVisible = !IsAttachmentsSidebarVisible;
    }

    /// <summary>View ▸ Copy History: shows the pane, or hides the sidebar when it already shows it.</summary>
    public void ToggleCopyHistorySidebar() => IsCopyHistorySidebarVisible = !IsCopyHistorySidebarVisible;

    /// <summary>The switcher at the top of the sidebar.</summary>
    public void SelectSidebarPane(SidebarPane pane) => SetSidebarPaneShown(pane, true);

    /// <summary>Restore window.json's sidebar state (called at startup).</summary>
    internal void ApplySidebarPreference(bool open, string? pane)
    {
        _isSidebarOpen = open;
        if (Enum.TryParse<SidebarPane>(pane, out var parsed))
            _chosenSidebarPane = parsed;
        _isCopyHistoryOffered = _chosenSidebarPane == SidebarPane.CopyHistory;
        RaiseSidebarChanged();
    }

    /// <summary>
    /// The chosen pane, as window.json stores it. Never Hidden Content, which only its menu item opens (#2687).
    /// </summary>
    internal string ChosenSidebarPaneName =>
        (_chosenSidebarPane == SidebarPane.HiddenContent ? _paneBeforeHiddenContent ?? SidebarPane.Thumbnails : _chosenSidebarPane)
        .ToString();

    /// <summary>The document closes: the pane goes, and the one the user had before it comes back.</summary>
    private void WithdrawHiddenContentPane()
    {
        if (_paneBeforeHiddenContent == null)
            return;
        if (_chosenSidebarPane == SidebarPane.HiddenContent)
            _chosenSidebarPane = _paneBeforeHiddenContent.Value;
        _paneBeforeHiddenContent = null;
        RaiseSidebarChanged();
    }

    /// <summary>
    /// ISO 32000-2 §7.7.2 /PageMode: a document can ask to open on its outline, its attachments or
    /// its thumbnails. That request wins over the remembered pane when the document can fill it.
    /// UseNone (the default) and the full-screen and layer modes leave the user's choice alone:
    /// many producers write UseNone without meaning "close the reader's sidebar".
    /// </summary>
    private void ApplyDocumentPageMode()
    {
        var requested = PdfCoreDocument?.Catalog.GetNameOrNull("PageMode") switch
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

    private void SetSidebarPaneShown(SidebarPane pane, bool shown)
    {
        if (shown)
        {
            if (pane == SidebarPane.HiddenContent && _chosenSidebarPane != SidebarPane.HiddenContent)
                _paneBeforeHiddenContent = _chosenSidebarPane;
            _chosenSidebarPane = pane;
            _isCopyHistoryOffered |= pane == SidebarPane.CopyHistory;
            _isSidebarOpen = true;
        }
        else if (IsSidebarShowing(pane))
        {
            _isSidebarOpen = false;
        }
        RaiseSidebarChanged();
    }

    /// <summary>What the sidebar shows depends on the document and on what it carries.</summary>
    private void RaiseSidebarWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(HasOutline) or nameof(HasBookmarks) or nameof(HasComments) or nameof(HasAttachments))
            RaiseSidebarChanged();
        // Select is the resting tool only while a document is open.
        if (e.PropertyName is nameof(IsDocumentLoaded))
        {
            this.RaisePropertyChanged(nameof(IsSelectTextToolSelected));
            this.RaisePropertyChanged(nameof(HasSignatures));
        }
    }

    private void RaiseSidebarChanged()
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
        this.RaisePropertyChanged(nameof(MarkedCommentArea));
        this.RaisePropertyChanged(nameof(IsAttachmentsSidebarVisible));
        this.RaisePropertyChanged(nameof(IsCopyHistoryOffered));
        this.RaisePropertyChanged(nameof(IsCopyHistorySidebarVisible));
        this.RaisePropertyChanged(nameof(IsHiddenContentOffered));
        this.RaisePropertyChanged(nameof(IsHiddenContentSidebarVisible));
        this.RaisePropertyChanged(nameof(MarkedHiddenContentArea));
        // The attachments banner says where the list is (#1563).
        this.RaisePropertyChanged(nameof(AttachmentsNoticeMessage));
    }
}
