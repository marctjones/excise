using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reactive;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Recovery;
using Excise.App.Workspace;
using Excise.Core.Document;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Unsaved work after a crash lives in <see cref="RecoveryActions"/> (#2814). These members
/// forward to it under their original names, so bindings, Preferences and tests are unchanged.
/// </summary>
internal partial class MainWindowViewModel : IRecoveryHost
{
    /// <summary>The recovery copy, the unsaved-work list, and putting work back.</summary>
    internal RecoveryActions RecoveryActions { get; private set; } = null!;

    /// <inheritdoc cref="RecoveryActions.Recovery"/>
    internal DocumentRecovery? Recovery => RecoveryActions.Recovery;

    /// <summary>
    /// Reads the text typed in form fields and not stored yet, without storing it. Set by the window,
    /// whose viewer owns the inputs.
    /// </summary>
    internal Func<IReadOnlyList<(PdfField Field, string Text)>>? ReadUncommittedFormFieldText { get; set; }

    /// <inheritdoc cref="RecoveryActions.KeepUnsavedWork"/>
    internal bool KeepUnsavedWork
    {
        get => RecoveryActions.KeepUnsavedWork;
        set => RecoveryActions.KeepUnsavedWork = value;
    }

    /// <inheritdoc cref="RecoveryActions.UnsavedWork"/>
    public ObservableCollection<UnsavedWorkItem> UnsavedWork => RecoveryActions.UnsavedWork;

    /// <inheritdoc cref="RecoveryActions.HasUnsavedWorkToRecover"/>
    public bool HasUnsavedWorkToRecover => RecoveryActions.HasUnsavedWorkToRecover;

    /// <inheritdoc cref="RecoveryActions.RecoverUnsavedWorkCommand"/>
    public ReactiveCommand<UnsavedWorkItem, Unit> RecoverUnsavedWorkCommand => RecoveryActions.RecoverUnsavedWorkCommand;

    /// <inheritdoc cref="RecoveryActions.DeleteUnsavedWorkCommand"/>
    public ReactiveCommand<UnsavedWorkItem, Unit> DeleteUnsavedWorkCommand => RecoveryActions.DeleteUnsavedWorkCommand;

    /// <inheritdoc cref="RecoveryActions.IsUnsavedWorkNoticeOpen"/>
    public bool IsUnsavedWorkNoticeOpen
    {
        get => RecoveryActions.IsUnsavedWorkNoticeOpen;
        set => RecoveryActions.IsUnsavedWorkNoticeOpen = value;
    }

    /// <inheritdoc cref="RecoveryActions.UnsavedWorkNoticeMessage"/>
    public string UnsavedWorkNoticeMessage => RecoveryActions.UnsavedWorkNoticeMessage;

    /// <inheritdoc cref="RecoveryActions.UnsavedWorkNoticeAction"/>
    public string UnsavedWorkNoticeAction => RecoveryActions.UnsavedWorkNoticeAction;

    private void InitializeRecovery()
    {
        RecoveryActions = new RecoveryActions(_logger, _dialogService, _toastService, _unsavedWork, this);
        RecoveryActions.PropertyChanged += OnRecoveryPropertyChanged;
        RecoveryActions.Initialize();
    }

    private void ReleaseRecovery() => RecoveryActions.Release();

    /// <inheritdoc cref="RecoveryActions.FindUnsavedWork"/>
    internal void FindUnsavedWork() => RecoveryActions.FindUnsavedWork();

    /// <inheritdoc cref="RecoveryActions.NoteTyping"/>
    internal void NoteTyping() => RecoveryActions.NoteTyping();

    /// <inheritdoc cref="RecoveryActions.ActOnUnsavedWorkNoticeAsync"/>
    internal Task ActOnUnsavedWorkNoticeAsync() => RecoveryActions.ActOnUnsavedWorkNoticeAsync();

    /// <inheritdoc cref="RecoveryActions.RecoverHereAsync"/>
    internal Task RecoverHereAsync(UnsavedWork work) => RecoveryActions.RecoverHereAsync(work);

    /// <inheritdoc cref="RecoveryActions.RestoreUnsavedWorkAsync"/>
    internal Task RestoreUnsavedWorkAsync(RecoveredWork work) => RecoveryActions.RestoreUnsavedWorkAsync(work);

    private void OnRecoveryPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    PdfDocumentService IRecoveryHost.DocumentService => _documentService;
    DocumentLifecycle IRecoveryHost.Lifecycle => Lifecycle;
    EditHistoryService IRecoveryHost.History => _history;
    AnnotationActions IRecoveryHost.Annotations => Annotations;
    IDocumentSessionHost? IRecoveryHost.SessionHost => SessionHost;
    bool IRecoveryHost.IsApplyingRedactions => _isApplyingRedactions;
    bool IRecoveryHost.IsBusy => Document.IsBusy;
    string IRecoveryHost.DocumentPath => DocumentPath;
    string IRecoveryHost.CurrentFilePath => CurrentFilePath;
    Func<IReadOnlyList<(PdfField Field, string Text)>>? IRecoveryHost.ReadUncommittedFormFieldText => ReadUncommittedFormFieldText;

    Task IRecoveryHost.LoadRecoveredDocumentAsync(string filePath, RecoveredWork recovered) =>
        LoadDocumentAsync(filePath, recovered);

    Task IRecoveryHost.ShowErrorDialogAsync(string title, string message) => ShowErrorDialogAsync(title, message);

    Task IRecoveryHost.GoToPageAsync(int pageIndex) => GoToPageAsync(pageIndex);

    void IRecoveryHost.RefreshAfterRecovery()
    {
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
        RefreshCurrentPageBindings();
    }
}
