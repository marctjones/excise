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
/// Unsaved work after a crash lives in <see cref="RecoveryActions"/> (#2814), which the views
/// and Preferences use directly. This part is what it reads from the window.
/// </summary>
internal partial class MainWindowViewModel : IRecoveryHost
{
    /// <summary>The recovery copy, the unsaved-work list, and putting work back.</summary>
    public RecoveryActions RecoveryActions { get; private set; } = null!;

    /// <summary>
    /// Reads the text typed in form fields and not stored yet, without storing it. Set by the window,
    /// whose viewer owns the inputs.
    /// </summary>
    internal Func<IReadOnlyList<(PdfField Field, string Text)>>? ReadUncommittedFormFieldText { get; set; }

    private void InitializeRecovery()
    {
        RecoveryActions = new RecoveryActions(_logger, _dialogService, _toastService, _unsavedWork, this);
        RecoveryActions.Initialize();
    }

    PdfDocumentService IRecoveryHost.DocumentService => _documentService;
    DocumentLifecycle IRecoveryHost.Lifecycle => Lifecycle;
    EditHistoryService IRecoveryHost.History => _history;
    AnnotationActions IRecoveryHost.Annotations => Annotations;
    IDocumentSessionHost? IRecoveryHost.SessionHost => Session.SessionHost;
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
