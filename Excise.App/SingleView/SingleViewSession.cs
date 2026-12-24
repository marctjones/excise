using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Excise.App.SingleView;

/// <summary>
/// The app on a system that gives it one screen and no windows (#2678): one document at a time.
/// It outlives the views, because Android builds a new activity when, for example, the device's
/// language changes, and the document must stay open across that. It lasts as long as the process,
/// so nothing disposes it.
/// </summary>
internal sealed class SingleViewSession
{
    private readonly IServiceScope _scope;
    private readonly SingleViewHost _host;
    private readonly ISettingsStore _settings;
    private readonly ILogger _logger;
    private bool _started;
    private readonly OpenedCopies _copies;
    private readonly ToastService _toasts;
    private bool _restored;
    private string? _openFirst;

    internal SingleViewSession(IServiceProvider services, ILogger logger)
    {
        _logger = logger;
        _scope = services.CreateScope();
        ViewModel = _scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        _host = (SingleViewHost)_scope.ServiceProvider.GetRequiredService<IWindowHost>();
        _settings = _scope.ServiceProvider.GetRequiredService<ISettingsStore>();
        _toasts = _scope.ServiceProvider.GetRequiredService<ToastService>();
        _copies = ViewModel.Copies = _scope.ServiceProvider.GetRequiredService<OpenedCopies>();
    }

    internal MainWindowViewModel ViewModel { get; }

    /// <summary>The view for a new activity.</summary>
    internal SingleMainView CreateView()
    {
        var view = new SingleMainView(_settings) { DataContext = ViewModel };
        view.AttachedToVisualTree += (_, _) =>
        {
            _host.View = view;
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
            if (ReferenceEquals(_host.View, view))
                _host.View = null;
            if (ReferenceEquals(MainTopLevel.View, view))
                MainTopLevel.View = null;
        };
        return view;
    }

    /// <summary>
    /// Remember the open document and the place in it. Called when the app leaves the screen: the
    /// system may end it at any time after that, without another word.
    /// </summary>
    internal void SavePlace()
    {
        // Until the last document is back, what is stored is still the place to return to.
        if (!_restored)
            return;
        var path = ViewModel.IsDocumentLoaded ? ViewModel.DocumentPath : null;
        try
        {
            // Zoom 0 leaves the page fitted to the screen, which may have been turned by then.
            var zoom = ViewModel.Navigation.FitMode == ZoomFitMode.Manual ? ViewModel.ZoomLevel : 0;
            var page = ViewModel.CurrentPageIndex;
            _settings.Update(settings =>
            {
                settings.OpenDocument = path;
                if (path != null)
                    settings.UpdateDocumentState(path, zoom, page);
            });
            _copies.Tidy(path, ViewModel.RecentFiles);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Could not remember the open document");
        }
    }

    /// <summary>Another app asks for the document at <paramref name="address"/> to be opened (#2679).</summary>
    internal void Open(string address)
    {
        if (_restored)
            _ = OpenAddressAsync(address);
        else
            _openFirst = address;
    }

    private async Task StartAsync()
    {
        // A document another app asks for goes before the one that was open last. Android names it
        // only after the screen is up.
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        if (_openFirst == null)
            await RestoreAsync();
        _restored = true;
        if (_openFirst is { } address)
        {
            _openFirst = null;
            await OpenAddressAsync(address);
        }
        ViewModel.AllowStartScreen();
    }

    private async Task RestoreAsync()
    {
        try
        {
            var unfinished = OpenedCopies.FindUnfinished();
            if ((unfinished ?? _settings.Load().OpenDocument) is not { Length: > 0 } path)
                return;
            // The document may have changed where it is kept. If it cannot be read there now, the
            // copy still shows it.
            if (OpenedCopies.Owns(path))
                await _copies.RefreshAsync(path);
            if (!File.Exists(path) || ViewModel.IsDocumentLoaded)
                return;
            await App.OpenPathAsync(ViewModel, path, _logger);
            if (unfinished != null && ViewModel.IsDocumentLoaded)
                _toasts.ShowWarning("The last save did not finish", "Your changes are here. Save the document again.");
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Could not open the last document again");
        }
    }

    private async Task OpenAddressAsync(string address)
    {
        string path;
        try
        {
            path = await _copies.CopyInAsync(address);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Could not read the document another app handed over");
            _toasts.ShowError("The file could not be read");
            return;
        }
        await App.OpenPathAsync(ViewModel, path, _logger);
    }
}
