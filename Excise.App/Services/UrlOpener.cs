using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Excise.Core.Document;

namespace Excise.App.Services;

/// <summary>
/// Cross-platform "open in default handler" for a link, through Avalonia's
/// <see cref="ILauncher"/> (#2474), which does the per-OS work and reports whether the OS took
/// the request.
/// </summary>
/// <remarks>
/// <para>
/// #2097 (SEC-002): a link can come from the PDF, so <see cref="Open"/> is a
/// trust boundary of its own and does not rely on its callers. It accepts only
/// an absolute http, https or mailto URI, and hands the parsed, sanitized
/// target to the launcher, never the raw string. A mailto keeps only
/// <c>to</c>, <c>cc</c>, <c>bcc</c>, <c>subject</c> and <c>body</c> (#2684).
/// No shell is involved: the old Windows fallback was <c>cmd /c start {url}</c>,
/// where an ampersand in the URL ended the command and began another.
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
        if (!LinkAddress.TryParse(url, out var parsed) || !AllowedSchemes.Contains(parsed.Scheme))
            return null;
        // #2684: a mailto keeps only to, cc, bcc, subject and body.
        return parsed.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase)
            ? MailtoLink.Sanitize(parsed.AbsoluteUri)
            : parsed.AbsoluteUri;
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

    private static async Task<bool> LaunchAsync(ILauncher? launcher, Func<ILauncher, Task<bool>> launch)
    {
        launcher ??= Host.MainTopLevel.Current?.Launcher;
        if (launcher == null)
            return false;
        try
        {
            return await launch(launcher).ConfigureAwait(true);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            // Best effort: nothing more to do if the OS has no handler for links.
            return false;
        }
    }
}
