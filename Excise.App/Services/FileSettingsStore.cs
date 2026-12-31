using System.Globalization;
using Excise.App.Models;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>
/// The production <see cref="ISettingsStore"/>.
/// </summary>
internal sealed class FileSettingsStore(ILogger<FileSettingsStore>? logger = null) : ISettingsStore
{
    /// <inheritdoc />
    public WindowSettings Load() => WindowSettingsFile.Load(logger);

    /// <inheritdoc />
    public void Update(Action<WindowSettings> mutate) => WindowSettingsFile.Update(mutate, logger);

    /// <inheritdoc />
    public double? LoadZoom()
    {
        var path = AppPaths.ZoomSettingsPath;
        if (!File.Exists(path))
            return null;

        var text = File.ReadAllText(path).Trim();
        return double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var zoom)
            ? zoom
            : null;
    }

    /// <inheritdoc />
    public void SaveZoom(double zoom)
    {
        // AppPaths.ConfigDir ensures the directory exists.
        File.WriteAllText(AppPaths.ZoomSettingsPath, zoom.ToString(CultureInfo.InvariantCulture));
    }
}
