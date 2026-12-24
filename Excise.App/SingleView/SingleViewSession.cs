using System;
using System.IO;
using System.Threading.Tasks;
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
    private bool _restored;

    internal SingleViewSession(IServiceProvider services, ILogger logger)
    {
        _logger = logger;
        _scope = services.CreateScope();
        ViewModel = _scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        _host = (SingleViewHost)_scope.ServiceProvider.GetRequiredService<IWindowHost>();
        _settings = _scope.ServiceProvider.GetRequiredService<ISettingsStore>();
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
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Could not remember the open document");
        }
    }

    private async Task StartAsync()
    {
        if (_settings.Load().OpenDocument is { Length: > 0 } path && File.Exists(path) && !ViewModel.IsDocumentLoaded)
            await App.OpenPathAsync(ViewModel, path, _logger);
        _restored = true;
        ViewModel.AllowStartScreen();
    }
}
