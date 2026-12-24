using System;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Excise.App.Services.Host;

namespace Excise.App.SingleView;

/// <summary>The <see cref="IWindowHost"/> of an app with one screen and no windows (#2678).</summary>
internal sealed class SingleViewHost : IWindowHost
{
    /// <summary>The view on screen, or null between one activity and the next.</summary>
    internal SingleMainView? View { get; set; }

    /// <inheritdoc />
    public IStorageProvider? StorageProviderOverride { get; set; }

    /// <inheritdoc />
    public Func<Window?> MainWindowResolver { get; set; } = static () => null;

    /// <inheritdoc />
    public Window? MainWindow => MainWindowResolver();

    /// <inheritdoc />
    public IStorageProvider? StorageProvider => StorageProviderOverride ?? TopLevel.GetTopLevel(View)?.StorageProvider;

    /// <inheritdoc />
    public IDialogSurface? DialogSurface => View?.Panels;

    /// <inheritdoc />
    /// <remarks>Nothing to do: the system, not the app, ends an app like this.</remarks>
    public void RequestShutdown()
    {
    }
}
