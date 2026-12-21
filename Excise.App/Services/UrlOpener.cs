using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace Excise.App.Services;

/// <summary>
/// Cross-platform "open in default handler" for a link or a local file, through Avalonia's
/// <see cref="ILauncher"/> (#2474), which does the per-OS work and reports whether the OS took
/// the request.
/// </summary>
/// <remarks>
/// <para>
/// #2097 (SEC-002): a link can come from the PDF, so <see cref="Open"/> is a
/// trust boundary of its own and does not rely on its callers. It accepts only
/// an absolute http, https or mailto URI, and hands the PARSED
/// <see cref="Uri"/> to the launcher, never the raw string. No shell is involved: the
/// old Windows fallback was <c>cmd /c start {url}</c>, where an ampersand in the URL
/// ended the command and began another.
/// </para>
/// <para>
/// Opening a trusted local file (the bundled README) is a different request with
/// a different check, so it has its own entry point, <see cref="OpenLocalFile"/>.
/// </para>
/// </remarks>
internal static class UrlOpener
{
    private static readonly HashSet<string> AllowedSchemes =
        new(StringComparer.OrdinalIgnoreCase) { "http", "https", "mailto" };

    /// <summary>
    /// The URI to hand to the OS for <paramref name="url"/>, or null when it is not an absolute
    /// http, https or mailto URI. Pure, so it is tested without launching anything.
    /// </summary>
    internal static string? ToOpenableTarget(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed) || !AllowedSchemes.Contains(parsed.Scheme))
            return null;
        return parsed.AbsoluteUri;
    }

    /// <summary>
    /// Open an http, https or mailto link; anything else is refused. True when the OS accepted
    /// the request.
    /// </summary>
    public static Task<bool> OpenAsync(string? url) => OpenAsync(url, null);

    /// <inheritdoc cref="OpenAsync(string?)"/>
    /// <param name="url">The link.</param>
    /// <param name="launcher">The launcher of the window the link was clicked in; null for the main window's.</param>
    public static Task<bool> OpenAsync(string? url, ILauncher? launcher)
    {
        var target = ToOpenableTarget(url);
        return target == null
            ? Task.FromResult(false)
            : LaunchAsync(launcher, l => l.LaunchUriAsync(new Uri(target)));
    }

    /// <summary>
    /// Open a documentation target: an existing absolute file path (the README shipped next to
    /// the app) or an http(s) URL. Not for anything a document supplied.
    /// </summary>
    public static Task<bool> OpenDocumentationAsync(string? target) => OpenDocumentationAsync(target, null);

    /// <inheritdoc cref="OpenDocumentationAsync(string?)"/>
    /// <param name="target">The README path or a URL.</param>
    /// <param name="launcher">The launcher to use; null for the main window's.</param>
    public static Task<bool> OpenDocumentationAsync(string? target, ILauncher? launcher)
    {
        if (!string.IsNullOrEmpty(target) && Path.IsPathFullyQualified(target) && File.Exists(target))
            return LaunchAsync(launcher, l => l.LaunchFileInfoAsync(new FileInfo(target)));
        return OpenAsync(target, launcher);
    }

    private static async Task<bool> LaunchAsync(ILauncher? launcher, Func<ILauncher, Task<bool>> launch)
    {
        launcher ??= MainWindowLauncher();
        if (launcher == null)
            return false;
        try
        {
            return await launch(launcher).ConfigureAwait(true);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // Best effort: nothing more to do if the OS has no handler for links.
            return false;
        }
    }

    // The launcher used when a caller passes none: the main window's.
    private static ILauncher? MainWindowLauncher() =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.Launcher;
}
