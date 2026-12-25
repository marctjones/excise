using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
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

    internal SingleDocument(SingleViewSession session, string? path)
    {
        _session = session;
        _path = path;
    }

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
        IsLoaded ? ViewModel!.HasUnsavedDocumentChanges : _path != null && OpenedCopies.IsUnfinished(_path);

    internal MainWindowViewModel Start(IServiceProvider services)
    {
        if (ViewModel != null)
            return ViewModel;
        _scope = services.CreateScope();
        ViewModel = _scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        Host = (SingleViewHost)_scope.ServiceProvider.GetRequiredService<IWindowHost>();
        ViewModel.Copies = _scope.ServiceProvider.GetRequiredService<OpenedCopies>();
        ViewModel.SharedCopies = _scope.ServiceProvider.GetRequiredService<SharedCopies>();
        ViewModel.SessionHost = this;
        return ViewModel;
    }

    /// <summary>What the start screen's document is to load, or null when its file is gone.</summary>
    internal void Take(string? path) => _path = path;

    /// <summary>Load it. When that fails, it has no path afterwards.</summary>
    internal async Task LoadAsync(Func<Task> prepare)
    {
        IsLoading = true;
        try
        {
            await prepare();
            if (ViewModel is { } viewModel && _path is { } path)
                await viewModel.LoadDocumentAsync(path);
        }
        finally
        {
            IsLoading = false;
            _path = null; // the view model has it now, or there is none
        }
    }

    /// <summary>Close it for good. The caller has asked about its changes.</summary>
    internal void Release()
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.SessionHost = null;
            viewModel.ReleaseSessionResources();
        }
        View = null;
        _path = null;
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
