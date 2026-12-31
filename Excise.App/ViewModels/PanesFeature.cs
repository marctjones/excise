using Excise.App.Models;
using Excise.Core.Document;
using Excise.App.Services;
using Excise.App.Services.Assistant;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>The sidebar and what its panes list. The comments pane belongs to <see cref="CommentsFeature"/>.</summary>
internal sealed class PanesFeature : IDocumentAttachmentsHost, IHiddenContentHost, IRedactionAuditHost, IAssistantHost
{
    private readonly FeatureContext _context;
    private readonly PageNavigationViewModel _navigation;
    private readonly ILanguageModels _languageModels;
    private readonly ISecretStore _secretStore;

    internal PanesFeature(
        FeatureContext context, PageViewFeature view, UnwrittenWork unwritten, PagesFeature pages, CommentsFeature comments,
        BookmarkStore bookmarkStore, ILanguageModels? languageModels, ISecretStore? secretStore)
    {
        _context = context;
        _navigation = view.Navigation;
        var (logger, document, service) = (context.Logger, context.Document, context.DocumentService);
        Attachments = new DocumentAttachmentsViewModel(
            logger, service, context.FilePicker, context.Toasts, context.FileState, context.History.Store, this, context.Lifecycle);
        AttachedInvoice = new AttachedInvoiceActions(logger, service, context.Dialogs, context.Reclaimer, context.Lifecycle);
        HiddenContent = new HiddenContentPaneViewModel(
            logger, service, unwritten.Copies, context.FilePicker, context.Messages, context.Toasts, this, context.Lifecycle,
            context.UiThread);
        RedactionAudit = new RedactionAuditPaneViewModel(
            logger, service, unwritten.Copies, context.Toasts, this, context.Lifecycle, context.UiThread);
        Bookmarks = new BookmarksPaneViewModel(bookmarkStore, context.Toasts, document, view.Navigation, context.Lifecycle);
        _languageModels = languageModels ?? new NoLanguageModels();
        _secretStore = secretStore ?? new SessionSecretStore();
        Assistant = new AssistantPaneViewModel(logger, service, _languageModels, context.Settings, this, context.Lifecycle);
        Sidebar = new SidebarActions(document, view.FullScreen, view.Outline, Bookmarks, comments.Pane, Attachments, Assistant);
        HiddenReview = new HiddenContentActions(document, Sidebar, HiddenContent, RedactionAudit);

        view.Outline.PropertyChanged += (_, _) => Sidebar.RaiseSidebarChanged();
        view.FullScreen.PropertyChanged += (_, _) => Sidebar.RaiseSidebarChanged();
        RaiseSidebarWith(Attachments, nameof(DocumentAttachmentsViewModel.HasAttachments));
        RaiseSidebarWith(Bookmarks, nameof(BookmarksPaneViewModel.HasBookmarks));
        RaiseSidebarWith(comments.Pane, nameof(CommentsPaneViewModel.HasComments));
        Sidebar.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SidebarActions.IsHiddenContentSidebarVisible))
                Attachments.RaiseNoticeMessage();
        };
        // #1414: attachments are invisible in the page view, so a document can
        // carry a full XML copy of itself (ZUGFeRD/Factur-X) with nothing on
        // screen to say so. DocumentLoadActions lists them on open, and the pane warns.
        Attachments.ListedOnOpen += (_, _) =>
        {
            Sidebar.ShowAttachmentsIfRequested();
            _ = AttachedInvoice.SearchAsync(); // not awaited: the menu item turns on when it is found
        };
        // An edit makes the lists out of date.
        context.FileState.PropertyChanged += (_, _) => TellTheChecks();
        context.History.Store.Changed += (_, _) => TellTheChecks();
        context.Lifecycle.Closing += (_, _) => Sidebar.WithdrawChecks();
        context.Lifecycle.OpenFailed += (_, _) =>
        {
            // #1563: a failed open used to leave the previous list on screen. The
            // document service is closed by now, so this empties it.
            Attachments.RefreshAttachments();
            Attachments.ClearAttachmentsNotice();
        };
        pages.Reorganized += (_, _) =>
        {
            if (service.GetCurrentDocument() is { } open)
                Bookmarks.SyncPages(open); // #2379
        };
    }

    internal SidebarActions Sidebar { get; }

    internal DocumentAttachmentsViewModel Attachments { get; }

    /// <summary>Tools ▸ Invoice Data (#2762).</summary>
    internal AttachedInvoiceActions AttachedInvoice { get; }

    internal BookmarksPaneViewModel Bookmarks { get; }

    internal HiddenContentPaneViewModel HiddenContent { get; }

    internal RedactionAuditPaneViewModel RedactionAudit { get; }

    /// <summary>Tools ▸ Review Hidden Content and Review Redactions.</summary>
    internal HiddenContentActions HiddenReview { get; }

    internal AssistantPaneViewModel Assistant { get; }

    /// <summary>The assistant's pane asks for its page of Preferences.</summary>
    internal event EventHandler? AssistantPreferencesRequested;

    /// <summary>The assistant's page of Preferences; null where no language model can be used.</summary>
    internal AssistantPreferencesViewModel? CreateAssistantPreferences() =>
        _languageModels.IsSupported ? new(_context.Settings, _languageModels, _secretStore) : null;

    private void RaiseSidebarWith(ViewModelBase pane, string property) => pane.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == property)
            Sidebar.RaiseSidebarChanged();
    };

    private void TellTheChecks()
    {
        HiddenContent.DocumentMayHaveChanged();
        RedactionAudit.DocumentMayHaveChanged();
    }

    int IDocumentAttachmentsHost.CurrentPageIndex
    {
        get => _navigation.CurrentPageIndex;
        set => _navigation.CurrentPageIndex = value;
    }

    bool IDocumentAttachmentsHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        _context.Permissions.EnsureDocumentPermission(action, actionDescription);

    Task<string?> IDocumentAttachmentsHost.PickFolderAsync(string title) => _context.Picker.PickFolderAsync(title);

    bool IDocumentAttachmentsHost.IsAttachmentsPaneShown => Sidebar.IsAttachmentsSidebarVisible;

    void IDocumentAttachmentsHost.ShowAttachmentsPane() => Sidebar.IsAttachmentsSidebarVisible = true;

    void IDocumentAttachmentsHost.ReportAttachmentsChanged() => _context.Document.ReportChange(DocumentChangeKinds.Comments);

    void IDocumentAttachmentsHost.RaiseDirtyStateChanged() => _context.Document.RaiseEditsChanged();

    void IHiddenContentHost.JumpToPage(int pageIndex) => _navigation.JumpTo(pageIndex);

    bool IHiddenContentHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        _context.Permissions.EnsureDocumentPermission(action, actionDescription);

    int? IHiddenContentHost.MarkForRedaction(IReadOnlyList<(PdfPageRect Area, string Text)> places) =>
        _context.RejectEditWhileApplyingRedactions() ? null : _context.Marks.MarkAreas(places);

    (int, int) IHiddenContentHost.ContentRevision => _context.ContentRevision;

    Task IHiddenContentHost.OpenSavedFileAsync(string path) => _context.Files.OpenSavedFileAsync(path);

    void IRedactionAuditHost.JumpToPage(int pageIndex) => _navigation.JumpTo(pageIndex);

    (int, int) IRedactionAuditHost.ContentRevision => _context.ContentRevision;

    bool IRedactionAuditHost.HasUnsavedEdits =>
        _context.FileState.UnsavedEditCount > 0 || _context.FileState.AppliedRedactionsCount > 0;

    bool IAssistantHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        _context.Permissions.EnsureDocumentPermission(action, actionDescription);

    (int, int) IAssistantHost.ContentRevision => _context.ContentRevision;

    bool IAssistantHost.HasPendingRedactions => _context.Marks.HasPendingRedactions;

    void IAssistantHost.ShowAssistantPreferences() => AssistantPreferencesRequested?.Invoke(this, EventArgs.Empty);
}
