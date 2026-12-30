using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Services.Recovery;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Excise.App.Models;

namespace Excise.App.SingleView;

/// <summary>
/// The app on a system that gives it one screen and no windows (#2678): the open documents, one of
/// them in front (#2694). It outlives the views, because Android builds a new activity when, for
/// example, the device's language changes, and the documents must stay open across that. It lasts
/// as long as the process, so nothing disposes it.
/// </summary>
internal sealed class SingleViewSession
{
    private readonly IServiceProvider _services;
    private readonly ISettingsStore _settings;
    private readonly ILogger _logger;
    private readonly OpenedCopies _copies;
    private readonly UnsavedWorkList _unsavedWork;
    private readonly List<SingleDocument> _documents = []; // in the order they were opened
    private SingleDocument _current;
    private Decorator? _screen;
    private int _shown;
    private bool _started;
    private string? _openFirst;

    internal SingleViewSession(IServiceProvider services, ILogger logger)
    {
        _services = services;
        _logger = logger;
        _settings = services.GetRequiredService<ISettingsStore>();
        _copies = services.GetRequiredService<OpenedCopies>();
        _unsavedWork = services.GetRequiredService<UnsavedWorkList>();
        // Asked for on the UI thread, before a copy is read again. Work a crash left behind fits only the
        // copy it was done on (#2664).
        _copies.InUse = () => _documents.Where(d => d.IsLoaded).Select(d => d.Path).OfType<string>()
            .Concat(PathsWithUnsavedWork()).ToList();
        _current = new SingleDocument(this, path: null);
        _current.Start(services);
        _documents.Add(_current);
    }

    /// <summary>The document in front, or the start screen's.</summary>
    internal MainWindowViewModel ViewModel => _current.ViewModel!;

    internal SingleDocument Current => _current;

    /// <summary>What was open when the app was last ended is back.</summary>
    internal bool IsRestored { get; private set; }

    internal IReadOnlyList<SingleDocument> Documents => _documents;

    /// <summary>The page <paramref name="document"/> was left at, for one that is not loaded.</summary>
    internal int? RememberedPage(SingleDocument document) =>
        _settings.Load().DocumentStates.FirstOrDefault(state => state.FilePath == document.Path)?.LastPageIndex + 1;

    /// <summary>The view for a new activity.</summary>
    internal Control CreateView()
    {
        // An earlier activity's views stay with it.
        foreach (var document in _documents)
            document.View = null;
        _screen = new Decorator();
        Show(_current);
        return _screen;
    }

    private SingleMainView NewViewOf(SingleDocument document)
    {
        var host = document.Host!;
        var view = new SingleMainView(_settings) { DataContext = document.ViewModel, Session = this };
        view.AttachedToVisualTree += (_, _) =>
        {
            host.View = view;
            MainTopLevel.View = view;
            if (!_started)
            {
                _started = true;
                _ = StartAsync();
            }
        };
        view.DetachedFromVisualTree += (_, _) =>
        {
            // A question nobody can answer any more counts as cancelled.
            view.Panels.CloseAll();
            // The next activity's view may already have taken over.
            if (ReferenceEquals(host.View, view))
                host.View = null;
            if (ReferenceEquals(MainTopLevel.View, view))
                MainTopLevel.View = null;
        };
        return view;
    }

    // ── work a crash left behind (#2664) ────────────────────────────────────

    /// <summary>How long a document must have been open after a start before the next start opens it by itself.</summary>
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(10);

    private IDisposable? _settling;

    /// <summary>Only work that can still come back: other work must not keep a document from being read again.</summary>
    private IEnumerable<string> PathsWithUnsavedWork() =>
        _unsavedWork.Items.Where(item => item.CanRecover).Select(item => item.Work.Header.Path);

    /// <summary>Say so when some work is not back, for the list of it is on the start screen.</summary>
    private void TellOfWorkLeft()
    {
        var left = _unsavedWork.Items.FirstOrDefault(item => _documents.All(d => d.Work?.CopyPath != item.Work.CopyPath));
        if (left != null && _current.IsLoaded)
            ViewModel.ToastService.ShowWarning(
                UiText.Format(Strings.UnsavedWorkOnDidNotCome, left.Name),
                UiText.Format(Strings.ItIsOnTheStartScreen, left.Problem).TrimStart());
    }

    /// <summary>The process ends, in a test: nothing of this session runs any more.</summary>
    internal void EndTimer() => _settling?.Dispose();

    /// <summary><paramref name="work"/> as the list has it now, or null when it is not there any more.</summary>
    internal UnsavedWork? StillKept(UnsavedWork work) =>
        _unsavedWork.Items.FirstOrDefault(item => item.Work.CopyPath == work.CopyPath)?.Work;

    /// <summary>The start screen's Recover button.</summary>
    internal async Task RecoverAsync(UnsavedWork work)
    {
        var path = work.Header.Path;
        // Someone who opened the file again after the crash has it here already. A whole document is not a
        // version of that file, so it is one more document.
        if (!work.Header.IsWholeDocument && _documents.FirstOrDefault(d => d.IsLoaded && d.Path == path) is { } open)
        {
            Show(open);
            await open.ViewModel!.RecoveryActions.RecoverHereAsync(work);
            return;
        }

        var document = _documents.FirstOrDefault(d => d.Work?.CopyPath == work.CopyPath)
            ?? _documents.FirstOrDefault(d => !d.IsLoaded && !d.IsLoading && d.Path == path)
            ?? (_current.Path == null ? _current : null); // the start screen
        if (document == null)
            _documents.Add(document = new SingleDocument(this, path, work));
        else
            document.Take(path, work);
        await LoadAsync(document, readAgain: true);
    }

    // ── the open documents ──────────────────────────────────────────────────

    /// <summary>Open <paramref name="path"/> in front, or bring it there when it is open already.</summary>
    internal async Task OpenAsync(string path)
    {
        path = Path.GetFullPath(path);
        if (_documents.FirstOrDefault(document => document.Path == path) is { } open)
        {
            await BringForwardAsync(open);
            return;
        }

        var document = _current;
        if (document.Path != null)
            _documents.Add(document = new SingleDocument(this, path));
        else
            document.Take(path);
        await LoadAsync(document, readAgain: false);
    }

    internal Task BringForwardAsync(SingleDocument document)
    {
        if (!_documents.Contains(document))
            return Task.CompletedTask;
        if (!document.IsLoaded && !document.IsLoading && document.Path != null)
            return LoadAsync(document, readAgain: true);
        Show(document);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether <paramref name="document"/> closes where it is, with nothing to ask and nothing to
    /// change on the screen.
    /// </summary>
    internal bool ClosesUnseen(SingleDocument document) => document != _current && !document.HasUnsavedChanges;

    internal async Task CloseAsync(SingleDocument document)
    {
        if (!_documents.Contains(document))
            return;
        if (ClosesUnseen(document))
        {
            Remove(document);
            return;
        }
        // In front, because the question about its changes is asked there.
        await BringForwardAsync(document);
        if (document.IsLoaded)
            await document.ViewModel!.CloseDocumentCommand.Execute();
    }

    /// <summary>False for the last one, which leaves the start screen.</summary>
    internal bool TryClose(SingleDocument document)
    {
        // As when a window closes: the print screen must not come up over another document (#2682).
        document.ViewModel?.Printing.CancelPrintInProgress();
        if (_documents.Count == 1)
        {
            Dispatcher.UIThread.Post(RememberDocuments); // once the caller has closed it
            return false;
        }
        Remove(document);
        return true;
    }

    /// <summary>Take <paramref name="document"/> away. In front, the one that was there before it comes back.</summary>
    private void Remove(SingleDocument document)
    {
        if (!_documents.Remove(document))
            return;
        if (document == _current)
            _ = ShowPreviousAsync();
        else
            _current.View?.ShowDocumentCount();
        document.Release();
        RememberDocuments();
    }

    private async Task ShowPreviousAsync()
    {
        try
        {
            await BringForwardAsync(_documents.Where(document => document.Path != null).MaxBy(document => document.LastShown)!);
        }
#pragma warning disable CA1031 // Nothing awaits this: the failure is logged (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not show the document opened before");
        }
#pragma warning restore CA1031
    }

    private void Show(SingleDocument document)
    {
        document.Start(_services);
        var before = _current;
        if (before != document && before.IsLoaded)
            _ = before.ViewModel!.FinishTypingOnPage();

        _current = document;
        document.LastShown = ++_shown;
        if (_screen != null)
            _screen.Child = document.View ??= NewViewOf(document);
        if (before != document)
        {
            if (before.Path == null && _documents.Remove(before))
                before.Release(); // the start screen
            else
                before.View?.Viewer.TrimCaches(PdfViewerCacheTrimLevel.Background);
        }
        document.View?.ShowDocumentCount();
    }

    /// <param name="document">One with a path.</param>
    /// <param name="readAgain">Its copy is from before the app was last ended.</param>
    private async Task LoadAsync(SingleDocument document, bool readAgain)
    {
        var path = document.Path!;
        // First, because a password is asked for on its view.
        Show(document);
        var viewModel = document.ViewModel!;
        var work = document.Work;
        var unfinished = work == null && OpenedCopies.IsUnfinished(path);
        var found = false;
        try
        {
            await document.LoadAsync(async () =>
            {
                // The document may have changed where it is kept. If it cannot be read there now, the
                // copy still shows it.
                if (readAgain && OpenedCopies.Owns(path))
                    await _copies.RefreshAsync(path);
                found = work != null || File.Exists(path);
                if (!found)
                    document.Take(null);
            });
        }
        finally
        {
            viewModel.RecentFiles.AllowStartScreen();
            if (!document.IsLoaded && _documents.Count > 1)
                Remove(document);
        }

        if (!found)
            ViewModel.ToastService.ShowError(Strings.TheDocumentCouldNotBeOpened, Strings.ItMayHaveBeenMovedOr);
        else if (unfinished && document.IsLoaded)
            viewModel.ToastService.ShowWarning(Strings.TheLastSaveDidNotFinish, Strings.YourChangesAreHereSaveThe);
        RememberDocuments();
    }

    // ── leaving and coming back ─────────────────────────────────────────────

    /// <summary>
    /// Remember the open documents and the place in each, and keep what is not saved. Called when the app
    /// leaves the screen: the system may end it at any time after that, without another word.
    /// </summary>
    internal void SavePlaces()
    {
        foreach (var document in _documents.Where(document => document.IsLoaded))
            document.ViewModel!.RecoveryActions.Recovery?.KeepNow();
        if (!IsRestored)
            return;
        RememberDocuments();
        try
        {
            _copies.Tidy(OpenPaths().Concat(PathsWithUnsavedWork()).ToList(), ViewModel.RecentFiles.Files);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Could not delete the copies nothing needs");
        }
    }

    /// <summary>The open documents that a next start can open: a temporary file will be gone by then.</summary>
    private List<string> OpenPaths() => _documents.Select(document => document.Path).OfType<string>()
        .Where(path => !PrivateTempFile.Owns(path)).Distinct().ToList();

    /// <summary>Also when a document is opened or closed, for a crash gives no warning (#2735).</summary>
    private void RememberDocuments()
    {
        // Until the last documents are back, what is stored is still what to return to.
        if (!IsRestored)
            return;
        try
        {
            var open = OpenPaths();
            _settings.Update(settings =>
            {
                settings.OpenDocument = _current.Path is { } front && open.Contains(front) ? front : null;
                settings.OpenDocuments = open;
                foreach (var document in _documents.Where(document => document.IsLoaded))
                {
                    var viewModel = document.ViewModel!;
                    // Zoom 0 leaves the page fitted to the screen, which may have been turned by then.
                    var zoom = viewModel.Navigation.FitMode == ZoomFitMode.Manual ? viewModel.ZoomLevel : 0;
                    settings.UpdateDocumentState(document.Path!, zoom, viewModel.CurrentPageIndex);
                }
            });
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Could not remember the open documents");
        }
    }

    /// <summary>Another app asks for the document at <paramref name="address"/> to be opened (#2679).</summary>
    internal void Open(string address)
    {
        if (IsRestored)
            _ = OpenAddressAsync(address);
        else
            _openFirst = address;
    }

    private async Task StartAsync()
    {
        // A document another app asks for goes before the one that was in front last. Android names
        // it only after the screen is up.
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        await RestoreAsync();
        IsRestored = true;
        if (_openFirst is { } address)
        {
            _openFirst = null;
            await OpenAddressAsync(address);
        }
        ViewModel.RecentFiles.AllowStartScreen();
        TellOfWorkLeft();
        _settling = DispatcherTimer.RunOnce(RememberDocuments, Settled);
        await _services.GetRequiredService<SharedCopies>().TidyAsync();
    }

    /// <summary>List the documents that were open, and load the one that was in front.</summary>
    private async Task RestoreAsync()
    {
        try
        {
            await _unsavedWork.ReadOnceAsync();
            var settings = _settings.Load();
            var unfinished = OpenedCopies.FindUnfinished();
            var front = unfinished is [var first, ..] ? first : settings.OpenDocument;
            var paths = settings.OpenDocuments.Concat(unfinished).ToList();
            if (front != null)
                paths.Add(front);
            // One opened since the list was last kept, too.
            var work = _unsavedWork.Items.Where(item => item.CanRecover).Select(item => item.Work).ToList();
            paths.AddRange(work.Select(w => w.Header.Path));
            UnsavedWork? WorkOn(string path) => work.FirstOrDefault(w => w.Header.Path == path);

            // If it ends the app again, the next start shows the start screen, and not the same end.
            _settings.Update(changed => changed.OpenDocument = null);

            var start = _current;
            foreach (var path in paths.Distinct())
            {
                if (path == front && _openFirst == null)
                {
                    _documents.Remove(start);
                    start.Take(path, WorkOn(path));
                    _documents.Add(start);
                }
                else
                {
                    _documents.Add(new SingleDocument(this, path, WorkOn(path)));
                }
            }
            if (start.Path == null)
            {
                _documents.Remove(start);
                _documents.Add(start); // the document another app asks for comes last
                start.View?.ShowDocumentCount();
            }
            else
            {
                await LoadAsync(start, readAgain: true);
            }
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Could not open the last documents again");
        }
    }

    private async Task OpenAddressAsync(string address)
    {
        string path;
        try
        {
            path = await _copies.CopyInAsync(address);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Could not read the document another app handed over");
            if (_current.Path == null && _documents.Count > 1)
                await ShowPreviousAsync();
            ViewModel.ToastService.ShowError(Strings.TheFileCouldNotBeRead);
            return;
        }
        await App.OpenPathAsync(ViewModel, path, _logger);
    }
}
