using System.ComponentModel;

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
    Assistant,
}

/// <summary>
/// The left sidebar (#2452). The job lives on <see cref="SidebarActions"/>; these members forward
/// so bindings, Preferences and tests are unchanged.
/// </summary>
internal partial class MainWindowViewModel
{
    internal SidebarActions Sidebar { get; private set; } = null!;

    /// <summary>The user's choice: the sidebar is open (it still hides with no document).</summary>
    public bool IsSidebarOpen
    {
        get => Sidebar.IsSidebarOpen;
        set => Sidebar.IsSidebarOpen = value;
    }

    /// <summary>The sidebar host is on screen: the user wants it and there is a document to show.</summary>
    public bool IsSidebarVisible => Sidebar.IsSidebarVisible;

    /// <summary>The pane the sidebar shows: the chosen one when the document can fill it, else Thumbnails.</summary>
    public SidebarPane ActiveSidebarPane => Sidebar.ActiveSidebarPane;

    /// <summary>Whether the open document can fill <paramref name="pane"/>.</summary>
    public bool IsSidebarPaneAvailable(SidebarPane pane) => Sidebar.IsSidebarPaneAvailable(pane);

    /// <summary>The switcher shows only when there is more than one pane to switch between.</summary>
    public bool HasSidebarPaneChoice => Sidebar.HasSidebarPaneChoice;

    /// <summary>The switcher offers Copy History: the user has opened it, now or when the window was last used (#2540).</summary>
    public bool IsCopyHistoryOffered => Sidebar.IsCopyHistoryOffered;

    /// <summary>The switcher offers the Assistant: the user has opened it, now or when the window was last used.</summary>
    public bool IsAssistantOffered => Sidebar.IsAssistantOffered;

    /// <summary>The switcher offers Hidden Content: the user has opened it for this document (#2687).</summary>
    public bool IsHiddenContentOffered => Sidebar.IsHiddenContentOffered;

    /// <summary>The title over the pane, for when the switcher is hidden.</summary>
    public string SidebarTitle => Sidebar.SidebarTitle;

    /// <summary>The sidebar is open on Thumbnails. Setting it true opens the sidebar on Thumbnails.</summary>
    public bool IsThumbnailsSidebarVisible
    {
        get => Sidebar.IsThumbnailsSidebarVisible;
        set => Sidebar.IsThumbnailsSidebarVisible = value;
    }

    /// <summary>The sidebar is open on the Outline. Setting it true chooses Outline.</summary>
    public bool IsOutlineSidebarVisible
    {
        get => Sidebar.IsOutlineSidebarVisible;
        set => Sidebar.IsOutlineSidebarVisible = value;
    }

    /// <summary>The sidebar is open on Bookmarks. Setting it true chooses Bookmarks.</summary>
    public bool IsBookmarksSidebarVisible
    {
        get => Sidebar.IsBookmarksSidebarVisible;
        set => Sidebar.IsBookmarksSidebarVisible = value;
    }

    /// <summary>The sidebar is open on Comments. Setting it true chooses Comments.</summary>
    public bool IsCommentsSidebarVisible
    {
        get => Sidebar.IsCommentsSidebarVisible;
        set => Sidebar.IsCommentsSidebarVisible = value;
    }

    /// <summary>The sidebar is open on Attachments. Setting it true chooses Attachments.</summary>
    public bool IsAttachmentsSidebarVisible
    {
        get => Sidebar.IsAttachmentsSidebarVisible;
        set => Sidebar.IsAttachmentsSidebarVisible = value;
    }

    /// <summary>The sidebar is open on Copy History. Setting it true chooses Copy History.</summary>
    public bool IsCopyHistorySidebarVisible
    {
        get => Sidebar.IsCopyHistorySidebarVisible;
        set => Sidebar.IsCopyHistorySidebarVisible = value;
    }

    /// <summary>The sidebar is open on the Assistant. Setting it true chooses the Assistant.</summary>
    public bool IsAssistantSidebarVisible
    {
        get => Sidebar.IsAssistantSidebarVisible;
        set => Sidebar.IsAssistantSidebarVisible = value;
    }

    /// <summary>The sidebar is open on Hidden Content.</summary>
    public bool IsHiddenContentSidebarVisible => Sidebar.IsHiddenContentSidebarVisible;

    /// <summary>View ▸ Sidebar and the toolbar's sidebar button.</summary>
    public void ToggleSidebar() => Sidebar.ToggleSidebar();

    /// <summary>View ▸ Thumbnails: shows the pane, or hides the sidebar when it already shows it.</summary>
    public void ToggleThumbnailsSidebar() => Sidebar.ToggleThumbnailsSidebar();

    /// <summary>
    /// View ▸ Outline (Ctrl+Shift+O): shows the pane, or hides the sidebar when it already shows
    /// it. Does nothing when the document has no outline: the menu item is disabled then, and the
    /// shortcut must not open a sidebar on some other pane.
    /// </summary>
    public void ToggleOutlineSidebar() => Sidebar.ToggleOutlineSidebar();

    /// <summary>View ▸ Bookmarks: as <see cref="ToggleOutlineSidebar"/>, for the reader's bookmarks.</summary>
    public void ToggleBookmarksSidebar() => Sidebar.ToggleBookmarksSidebar();

    /// <summary>View ▸ Comments: as <see cref="ToggleOutlineSidebar"/>, for comments.</summary>
    public void ToggleCommentsSidebar() => Sidebar.ToggleCommentsSidebar();

    /// <summary>View ▸ Attachments: as <see cref="ToggleOutlineSidebar"/>, for attachments.</summary>
    public void ToggleAttachmentsSidebar() => Sidebar.ToggleAttachmentsSidebar();

    /// <summary>View ▸ Copy History: shows the pane, or hides the sidebar when it already shows it.</summary>
    public void ToggleCopyHistorySidebar() => Sidebar.ToggleCopyHistorySidebar();

    /// <summary>View ▸ Assistant: shows the pane, or hides the sidebar when it already shows it.</summary>
    public void ToggleAssistantSidebar() => Sidebar.ToggleAssistantSidebar();

    /// <summary>The switcher at the top of the sidebar.</summary>
    public void SelectSidebarPane(SidebarPane pane) => Sidebar.SelectSidebarPane(pane);

    /// <summary>Restore window.json's sidebar state (called at startup).</summary>
    internal void ApplySidebarPreference(bool open, string? pane) => Sidebar.ApplySidebarPreference(open, pane);

    /// <summary>
    /// The chosen pane, as window.json stores it. Never Hidden Content, which only its menu item opens (#2687).
    /// </summary>
    internal string ChosenSidebarPaneName => Sidebar.ChosenSidebarPaneName;

    /// <summary>The document closes: the pane goes, and the one the user had before it comes back.</summary>
    private void WithdrawHiddenContentPane() => Sidebar.WithdrawHiddenContentPane();

    /// <summary>
    /// ISO 32000-2 §7.7.2 /PageMode: a document can ask to open on its outline, its attachments or
    /// its thumbnails. That request wins over the remembered pane when the document can fill it.
    /// UseNone (the default) and the full-screen and layer modes leave the user's choice alone:
    /// many producers write UseNone without meaning "close the reader's sidebar".
    /// </summary>
    internal void ApplyDocumentPageMode() => Sidebar.ApplyDocumentPageMode();

    private void RaiseSidebarWithDocumentState(object? sender, PropertyChangedEventArgs e) =>
        Sidebar.RaiseSidebarWithDocumentState(sender, e);

    private void RaiseSidebarChanged() => Sidebar.RaiseSidebarChanged();

    internal void SetSidebarPaneShown(SidebarPane pane, bool shown) => Sidebar.SetSidebarPaneShown(pane, shown);
}
