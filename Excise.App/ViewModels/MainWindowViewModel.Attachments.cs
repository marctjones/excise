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
    internal DocumentAttachmentsViewModel AttachmentsPane { get; }

    /// <inheritdoc cref="DocumentAttachmentsViewModel.Attachments"/>
    public ObservableCollection<AttachmentEntry> Attachments => AttachmentsPane.Attachments;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.HasAttachments"/>
    public bool HasAttachments => AttachmentsPane.HasAttachments;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.AttachmentsSummary"/>
    public string AttachmentsSummary => AttachmentsPane.AttachmentsSummary;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.AttachmentsEmptyText"/>
    public string AttachmentsEmptyText => AttachmentsPane.AttachmentsEmptyText;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.AttachmentsCountText"/>
    public string AttachmentsCountText => AttachmentsPane.AttachmentsCountText;

    /// <inheritdoc cref="DocumentAttachmentsViewModel.IsAttachmentsSidebarVisible"/>
    public bool IsAttachmentsSidebarVisible
    {
        get => AttachmentsPane.IsAttachmentsSidebarVisible;
        set => AttachmentsPane.IsAttachmentsSidebarVisible = value;
    }

    /// <inheritdoc cref="DocumentAttachmentsViewModel.ToggleAttachmentsSidebar"/>
    public void ToggleAttachmentsSidebar() => AttachmentsPane.ToggleAttachmentsSidebar();

    /// <inheritdoc cref="DocumentAttachmentsViewModel.ApplyAttachmentsPanePreference"/>
    internal void ApplyAttachmentsPanePreference(bool visible) =>
        AttachmentsPane.ApplyAttachmentsPanePreference(visible);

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

    private void ClearAttachments() => AttachmentsPane.ClearAttachments();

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

    private void ShowAttachmentsNoticeOnOpen() => AttachmentsPane.ShowAttachmentsNoticeOnOpen();

    private void ClearAttachmentsNotice() => AttachmentsPane.ClearAttachmentsNotice();

    bool IDocumentAttachmentsHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    Task<string?> IDocumentAttachmentsHost.PickFolderAsync(string title) => PickFolderAsync(title);

    void IDocumentAttachmentsHost.RaiseDirtyStateChanged()
    {
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }

    /// <summary>
    /// Re-raises the pane's property changes under the same names. Showing or hiding the pane
    /// also changes <see cref="IsRightSidebarVisible"/>, raised right after it as before.
    /// </summary>
    private void OnAttachmentsPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        this.RaisePropertyChanged(e.PropertyName);
        if (e.PropertyName == nameof(IsAttachmentsSidebarVisible))
            this.RaisePropertyChanged(nameof(IsRightSidebarVisible));
    }
}
