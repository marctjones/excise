using Excise.App.Services.Host;

namespace Excise.App.Services;

/// <summary>The production <see cref="IRecentFilesStore"/>: one path per line.</summary>
internal sealed class FileRecentFilesStore : IRecentFilesStore
{
    /// <inheritdoc />
    public IReadOnlyList<string> Load()
    {
        var path = AppPaths.RecentFilesPath;
        return File.Exists(path) ? File.ReadAllLines(path) : System.Array.Empty<string>();
    }

    /// <inheritdoc />
    public void Save(IEnumerable<string> paths)
    {
        // AppPaths.DataDir ensures the directory exists.
        File.WriteAllLines(AppPaths.RecentFilesPath, paths);
    }
}
