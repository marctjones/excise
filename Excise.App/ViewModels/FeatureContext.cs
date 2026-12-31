using ReactiveUI;
using Excise.App.Services;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// What the features of one window share: the open document with its undo steps, marks and permissions, the
/// tool in hand, and the ways to tell or ask the user something. Each feature builds its own helpers from
/// this and from the features it names, so none of them needs the window's view-model.
/// </summary>
internal sealed class FeatureContext
{
    internal FeatureContext(
        ILogger logger, PdfDocumentService documentService, ToastService toasts, IUserDialogService messages,
        IDialogPresenter dialogs, IFilePicker filePicker, IWindowHost windowHost, ISettingsStore settings,
        ReleasedMemoryReclaimer reclaimer)
    {
        Logger = logger;
        DocumentService = documentService;
        Toasts = toasts;
        Messages = messages;
        Dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        FilePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));
        WindowHost = windowHost ?? throw new ArgumentNullException(nameof(windowHost));
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Reclaimer = reclaimer ?? throw new ArgumentNullException(nameof(reclaimer));
        Document = new OpenDocument(documentService, logger);
        History = new HistoryActions(logger, Document, toasts);
        History.Store.Changed += (_, _) => Document.RaiseEditsChanged();
        // #2381: the document's own state goes first, then each feature's.
        Lifecycle.Closing += (_, _) =>
        {
            Marks.Reset();
            History.Store.Clear();
        };
        Marks.PageIdentityProvider = pageNumber =>
            documentService.GetCurrentDocument() is { } open && pageNumber >= 1 && pageNumber <= open.PageCount
                ? open.Pages[pageNumber - 1].Dictionary
                : null;
        Permissions = new DocumentPermissionGate(logger, documentService, toasts, Document);
        EditingState = new EditingStateIndicators(Marks, FileState, () => Document.IsLoaded, toasts);
        Annotations = new AnnotationInventory(documentService);
        Picker = new DocumentFilePicker(filePicker);
        Session = new SessionActions(documentService);
        AppDialogs = new AppDialogs(dialogs);
    }

    internal ILogger Logger { get; }

    internal PdfDocumentService DocumentService { get; }

    internal OpenDocument Document { get; }

    internal DocumentStateManager FileState => Document.FileState;

    /// <summary>The open document's lifecycle; features clear their state on <see cref="DocumentLifecycle.Closing"/> (#2381).</summary>
    internal DocumentLifecycle Lifecycle { get; } = new();

    internal HistoryActions History { get; }

    /// <summary>The areas marked for redaction, and how they are to be redacted.</summary>
    internal RedactionWorkflowManager Marks { get; } = new();

    internal DocumentPermissionGate Permissions { get; }

    internal EditingStateIndicators EditingState { get; }

    /// <summary>The open document's unapplied <c>/Redact</c> marks (#1021) and its comments (#2372).</summary>
    internal AnnotationInventory Annotations { get; }

    internal PageTool Tool { get; } = new();

    internal PageTextSelection TextSelection { get; } = new();

    internal ContextMenuTarget ContextMenu { get; } = new();

    internal SessionActions Session { get; }

    internal ToastService Toasts { get; }

    /// <summary>Messages and questions to the user.</summary>
    internal IUserDialogService Messages { get; }

    internal IDialogPresenter Dialogs { get; }

    internal AppDialogs AppDialogs { get; }

    internal OperationStatusLine Status { get; } = new();

    internal IFilePicker FilePicker { get; }

    /// <summary>The pickers behind the document commands, with the overrides tests set.</summary>
    internal DocumentFilePicker Picker { get; }

    internal IWindowHost WindowHost { get; }

    internal ISettingsStore Settings { get; }

    internal IUiThread UiThread { get; } = AvaloniaUiThread.Instance;

    /// <summary>Frees a closed document's memory once the work still running on it has ended (#2384).</summary>
    internal ReleasedMemoryReclaimer Reclaimer { get; }

    /// <summary>
    /// Opening and saving. They are built last, because they work on every feature, so a feature may use this
    /// in a command, but not while it is being built.
    /// </summary>
    internal IDocumentFiles Files { get; set; } = null!;

    /// <summary>What the document looks like to a check that ran on it: it is out of date once this changes.</summary>
    internal (int, int) ContentRevision => (FileState.UnsavedEditCount, History.Store.Revision);

    /// <summary>True (after telling the user) while Apply All is running on its private copy.</summary>
    internal bool RejectEditWhileApplyingRedactions()
    {
        if (!Marks.IsApplying)
            return false;
        Status.OperationStatus = Strings.RedactionsAreBeingAppliedWaitFor;
        return true;
    }
}

/// <summary>Opening and saving, as the features use them.</summary>
internal interface IDocumentFiles
{
    Task LoadDocumentAsync(string path);

    Task OpenPathAsync(string path);

    /// <summary>Open a copy just written.</summary>
    Task OpenSavedFileAsync(string path);

    Task SaveFileAsync(SaveOverOriginalDecision? original);
}

/// <summary>The status bar's line about work under way.</summary>
internal sealed class OperationStatusLine : ViewModelBase, IOperationStatus
{
    private string _operationStatus = string.Empty;

    public string OperationStatus
    {
        get => _operationStatus;
        set => this.RaiseAndSetIfChanged(ref _operationStatus, value);
    }
}

/// <summary>Shows a dialog of the app over its window.</summary>
internal sealed class AppDialogs(IDialogPresenter presenter)
{
    /// <summary>Test seam: answers instead of showing the dialog.</summary>
    internal Func<object, Task<bool>>? Override { get; set; }

    /// <summary>False when there is no window to show it over.</summary>
    internal async Task<bool> ShowAsync(object dialogViewModel)
    {
        if (Override != null)
            return await Override(dialogViewModel);
        if (!presenter.HasOwner)
            return false;
        await presenter.ShowDialogAsync(dialogViewModel);
        return true;
    }
}
