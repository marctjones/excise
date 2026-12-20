using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Excise.App.Services;

/// <summary>
/// Cross-platform "open in default handler" for a link or a local file.
/// Extracted from <c>AboutWindow.OpenUrl</c> so the external-link-click
/// feature (#625) doesn't duplicate the same platform fallback chain.
/// </summary>
/// <remarks>
/// <para>
/// #2097 (SEC-002): a link can come from the PDF, so <see cref="Open"/> is a
/// trust boundary of its own and does not rely on its callers. It accepts only
/// an absolute http, https or mailto URI, and hands the PARSED
/// <see cref="Uri.AbsoluteUri"/> to the OS, never the raw string. Every launch
/// passes the target as a single process argument, never through a shell: the
/// Windows fallback used to be <c>cmd /c start {url}</c>, where an ampersand in
/// the URL ended the command and began another.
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

    /// <summary>Open an http, https or mailto link; anything else is refused silently.</summary>
    public static void Open(string? url)
    {
        var target = ToOpenableTarget(url);
        if (target != null)
            Launch(target);
    }

    /// <summary>
    /// Open a documentation target: an existing absolute file path (the README shipped next to
    /// the app) or an http(s) URL. Not for anything a document supplied.
    /// </summary>
    public static void OpenDocumentation(string? target)
    {
        if (!string.IsNullOrEmpty(target) && Path.IsPathFullyQualified(target) && File.Exists(target))
            Launch(target);
        else
            Open(target);
    }

    private static void Launch(string target)
    {
        try
        {
            // ProcessStartInfo with UseShellExecute=true is the
            // cross-platform "open in default handler" idiom.
            // RS0030 (#2106): shell execute is the point here. The target is a parsed
            // http, https or mailto URI (Open) or the trusted documentation file
            // (OpenDocumentation), never a raw document-supplied string.
#pragma warning disable RS0030
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
#pragma warning restore RS0030
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // Fall back to a platform opener if shell execute refuses (some
            // hardened distros have no default handler). The target is ONE argument and
            // no shell is involved.
            try
            {
                string? opener = RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "xdg-open"
                    : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "open"
                    : RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "explorer.exe"
                    : null;
                if (opener == null)
                    return;
                var psi = new ProcessStartInfo { FileName = opener };
                psi.ArgumentList.Add(target);
                Process.Start(psi);
            }
            catch (Exception inner) when (Excise.Core.ExceptionPolicy.IsRecoverable(inner)) { /* best-effort; nothing to do if the OS won't open links */ }
        }
    }
}
