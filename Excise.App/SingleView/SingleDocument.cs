using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Services.Recovery;
using Excise.App.ViewModels;
using Excise.App.Workspace;
using Microsoft.Extensions.DependencyInjection;

namespace Excise.App.SingleView;

/// <summary>
/// One of the documents open where there is one screen (#2694). It has services of its own, as a
/// desktop window's document has, and keeps its view while another document is in front, so it
/// comes back as it was left. After a restart it is only a path until it is first shown.
/// </summary>
internal sealed class SingleDocument : IDocumentSessionHost
{
    private readonly SingleViewSession _session;
    private IServiceScope? _scope;
    private string? _path;
    private UnsavedWork? _work;

    /// <param name="work">What a crash left behind of it, which comes back when it is loaded (#2664).</param>
    internal SingleDocument(SingleViewSession session, string? path, UnsavedWork? work = null)
    {
        _session = session;
        Take(path, work);
    }

    /// <summary>The work to put back when it is loaded. Null also once that work is gone.</summary>
    internal UnsavedWork? Work => _work is { } work ? _session.StillKept(work) : null;

    /// <summary>Null until <see cref="Start"/>.</summary>
    internal MainWindowViewModel? ViewModel { get; private set; }

    internal SingleViewHost? Host { get; private set; }

    /// <summary>Its view in the current activity, once it has been shown there.</summary>
    internal SingleMainView? View { get; set; }

    /// <summary>Higher for the document shown later.</summary>
    internal int LastShown { get; set; }

    internal bool IsLoading { get; private set; }

    internal bool IsLoaded => ViewModel?.IsDocumentLoaded == true;

    /// <summary>The document's file, also while it is not loaded. Null when there is none.</summary>
    internal string? Path => IsLoaded ? ViewModel!.DocumentPath : _path;

    internal bool HasUnsavedChanges =>
        IsLoaded ? ViewModel!.HasUnsavedDocumentChanges : Work != null || (_path != null && OpenedCopies.IsUnfinished(_path));

    internal MainWindowViewModel Start(IServiceProvider services)
    {
        if (ViewModel != null)
            return ViewModel;
        _scope = services.CreateScope();
        ViewModel = _scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        Host = (SingleViewHost)_scope.ServiceProvider.GetRequiredService<IWindowHost>();
        ViewModel.WriteBack.Copies = _scope.ServiceProvider.GetRequiredService<OpenedCopies>();
        ViewModel.ShareOut.SharedCopies = _scope.ServiceProvider.GetRequiredService<SharedCopies>();
        ViewModel.Session.SessionHost = this;
        return ViewModel;
    }

    /// <summary>What the start screen's document is to load, or null when its file is gone.</summary>
    internal void Take(string? path, UnsavedWork? work = null)
    {
        _path = path;
        _work = work;
    }

    /// <summary>Load it. When that fails, it has no path afterwards.</summary>
    internal async Task LoadAsync(Func<Task> prepare)
    {
        IsLoading = true;
        try
        {
            await prepare();
            if (ViewModel is { } viewModel && _path is { } path)
                await (Work is { } work ? viewModel.RecoveryActions.RecoverHereAsync(work) : viewModel.LoadDocumentAsync(path));
        }
        finally
        {
            IsLoading = false;
            Take(null); // the view model has it now, or there is none
        }
    }

    /// <summary>Close it for good. The caller has asked about its changes.</summary>
    internal void Release()
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.Session.SessionHost = null;
            viewModel.Printing.CancelPrintInProgress();
            viewModel.ReleaseSessionResources();
        }
        View = null;
        Take(null);
        _scope?.Dispose();
        _scope = null;
    }

    // ── IDocumentSessionHost ────────────────────────────────────────────────

    bool IDocumentSessionHost.OpensDocumentsElsewhere => true;

    async Task IDocumentSessionHost.OpenDocumentsAsync(IReadOnlyList<string> paths, bool replaceConfirmed)
    {
        foreach (var path in paths)
            await _session.OpenAsync(path);
    }

    Task IDocumentSessionHost.RecoverAsync(UnsavedWork work) => _session.RecoverAsync(work);

    /// <remarks>For the desktop's notice over an open document, which this screen does not have.</remarks>
    void IDocumentSessionHost.ShowStartScreen() { }

    Task IDocumentSessionHost.OpenInNewTabAsync() => Task.CompletedTask;

    bool IDocumentSessionHost.TryCloseSession() => _session.TryClose(this);

    /// <remarks>The system, not the app, ends an app like this.</remarks>
    Task IDocumentSessionHost.RequestQuitAsync() => Task.CompletedTask;

    IReadOnlyList<OpenDocumentEntry> IDocumentSessionHost.OpenDocuments => _session.Documents
        .Where(document => document.Path != null)
        .Select(document => new OpenDocumentEntry(
            System.IO.Path.GetFileName(document.Path!), document.Path, document == this, document.HasUnsavedChanges, document))
        .ToList();

    void IDocumentSessionHost.ActivateDocument(OpenDocumentEntry entry)
    {
        if (entry.Key is SingleDocument document)
            _ = _session.BringForwardAsync(document);
    }

    void IDocumentSessionHost.ApplyPreferencesToOtherSessions(PreferencesViewModel preferences)
    {
        foreach (var other in Others())
            preferences.SaveToMainViewModel(other);
    }

    void IDocumentSessionHost.ApplyRedactionPreferencesToOtherSessions(RedactionPreferences preferences)
    {
        foreach (var other in Others())
            other.RedactionPreferences = preferences with { };
    }

    private List<MainWindowViewModel> Others() =>
        _session.Documents.Where(document => document != this).Select(document => document.ViewModel).OfType<MainWindowViewModel>().ToList();

    // There are no windows and no tabs.
    bool IDocumentSessionHost.CanMoveToNewWindow => false;
    bool IDocumentSessionHost.CanSwitchTabs => false;
    bool IDocumentSessionHost.CanMergeAllWindows => false;
    void IDocumentSessionHost.SwitchTab(int step) { }
    void IDocumentSessionHost.MoveToNewWindow() { }
    void IDocumentSessionHost.MergeAllWindows() { }
}
