using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading.Tasks;
using ReactiveUI;
using Excise.App.Models;
using Excise.Core.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// The Attachments pane (#1414 / #1563) on the main view-model: it lives in
/// <see cref="DocumentAttachmentsViewModel"/> (#2150). These members forward to it under their
/// original names, so XAML bindings, the macOS menu and tests are unchanged.
/// </summary>
internal partial class MainWindowViewModel : IDocumentAttachmentsHost
{
    /// <summary>The Attachments pane. Raises the same property names as the forwarding members below.</summary>
    internal DocumentAttachmentsViewModel AttachmentsPane { get; private set; }

    /// <inheritdoc cref="DocumentAttachmentsViewModel.Attachments"/>
    public ObservableCollection<AttachmentEntry> Attachments => AttachmentsPane.Attachments;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.HasAttachments"/>
    public bool HasAttachments => AttachmentsPane.HasAttachments;

    /// <summary>
    /// #2493: the open document has a signed signature field, so Check Certificate Signatures has
    /// something to check; the command is disabled otherwise instead of opening an alert to say
    /// there is nothing. Raised with <see cref="IsDocumentLoaded"/>.
    /// </summary>
    public bool HasSignatures => _documentService.HasSignatures;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.AttachmentsSummary"/>
    public string AttachmentsSummary => AttachmentsPane.AttachmentsSummary;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.AttachmentsCountText"/>
    public string AttachmentsCountText => AttachmentsPane.AttachmentsCountText;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.AttachmentsPaneFocusRequested"/>
    public event EventHandler? AttachmentsPaneFocusRequested
    {
        add => AttachmentsPane.AttachmentsPaneFocusRequested += value;
        remove => AttachmentsPane.AttachmentsPaneFocusRequested -= value;
    }

    /// <inheritdoc cref="DocumentAttachmentsViewModel.SelectedAttachment"/>
    public AttachmentEntry? SelectedAttachment
    {
        get => AttachmentsPane.SelectedAttachment;
        set => AttachmentsPane.SelectedAttachment = value;
    }

    /// <inheritdoc cref="DocumentAttachmentsViewModel.PickAttachmentSavePathOverride"/>
    internal Func<string, Task<string?>>? PickAttachmentSavePathOverride
    {
        get => AttachmentsPane.PickAttachmentSavePathOverride;
        set => AttachmentsPane.PickAttachmentSavePathOverride = value;
    }

    /// <inheritdoc cref="DocumentAttachmentsViewModel.ShowAttachmentsPaneOverride"/>
    internal Func<Task>? ShowAttachmentsPaneOverride
    {
        get => AttachmentsPane.ShowAttachmentsPaneOverride;
        set => AttachmentsPane.ShowAttachmentsPaneOverride = value;
    }

    internal void RefreshAttachments() => AttachmentsPane.RefreshAttachments();

    /// <inheritdoc cref="DocumentAttachmentsViewModel.SaveAttachmentAsync"/>
    public Task<bool> SaveAttachmentAsync(AttachmentEntry entry, string outputPath) =>
        AttachmentsPane.SaveAttachmentAsync(entry, outputPath);

    /// <inheritdoc cref="DocumentAttachmentsViewModel.SaveSelectedAttachmentAsync"/>
    public Task SaveSelectedAttachmentAsync() => AttachmentsPane.SaveSelectedAttachmentAsync();

    /// <inheritdoc cref="DocumentAttachmentsViewModel.SaveAllAttachmentsAsync"/>
    public Task<int> SaveAllAttachmentsAsync() => AttachmentsPane.SaveAllAttachmentsAsync();

    private Task ShowAttachmentsPaneAsync() => AttachmentsPane.ShowAttachmentsPaneAsync();

    /// <inheritdoc cref="DocumentAttachmentsViewModel.StripAllAttachments"/>
    public void StripAllAttachments() => AttachmentsPane.StripAllAttachments();

    internal const string AttachmentsNoticeTitleText = DocumentAttachmentsViewModel.AttachmentsNoticeTitleText;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.AttachmentsNoticeTitle"/>
    public string AttachmentsNoticeTitle => AttachmentsPane.AttachmentsNoticeTitle;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.IsAttachmentsNoticeOpen"/>
    public bool IsAttachmentsNoticeOpen
    {
        get => AttachmentsPane.IsAttachmentsNoticeOpen;
        set => AttachmentsPane.IsAttachmentsNoticeOpen = value;
    }

    /// <inheritdoc cref="DocumentAttachmentsViewModel.AttachmentsNoticeMessage"/>
    public string AttachmentsNoticeMessage => AttachmentsPane.AttachmentsNoticeMessage;

    internal void ShowAttachmentsNoticeOnOpen() => AttachmentsPane.ShowAttachmentsNoticeOnOpen();

    internal void ClearAttachmentsNotice() => AttachmentsPane.ClearAttachmentsNotice();

    bool IDocumentAttachmentsHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    Task<string?> IDocumentAttachmentsHost.PickFolderAsync(string title) => FilePicker.PickFolderAsync(title);

    bool IDocumentAttachmentsHost.IsAttachmentsPaneShown => IsAttachmentsSidebarVisible;

    void IDocumentAttachmentsHost.ShowAttachmentsPane() => IsAttachmentsSidebarVisible = true;

    void IDocumentAttachmentsHost.RaiseDirtyStateChanged()
    {
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }

    /// <summary>Re-raises the pane's property changes under the same names.</summary>
    private void OnAttachmentsPanePropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        this.RaisePropertyChanged(e.PropertyName);
}
