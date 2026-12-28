using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Primitives;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Link clicks and hovers in the viewer (#625, #1205): an external link opens only after the
/// user has seen and confirmed its real target, a dangerous action is refused with its reason,
/// and the hovered link or annotation is escaped for the status bar. Internal links go to
/// <see cref="PageNavigationViewModel"/>. Moved out of the main view-model (#2381).
/// </summary>
internal sealed class LinkActions : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly IUserDialogService _dialogService;
    private string? _hoveredLinkTarget;
    private string? _hoveredAnnotationInfo;

    public LinkActions(ILogger logger, IUserDialogService dialogService)
    {
        _logger = logger;
        _dialogService = dialogService;
    }

    /// <summary>The link under the pointer, escaped for display, or null (#625).</summary>
    public string? HoveredLinkTarget => _hoveredLinkTarget;

    /// <summary>
    /// The annotation under the pointer, escaped for display, or null (#1074). Before this, no
    /// annotation's /Contents was reachable anywhere in the GUI — and for a /Text annotation,
    /// whose icon is all it draws, that meant the note was unreadable while the redaction
    /// scrubber could see it perfectly well.
    /// </summary>
    public string? HoveredAnnotationInfo => _hoveredAnnotationInfo;

    /// <summary>
    /// http/https/mailto schemes excise will navigate to after confirmation
    /// (#625). Kept in sync with <c>PdfLinkParser.AllowedUriSchemes</c> —
    /// that gate decides what reaches this method at all, this one is
    /// defense-in-depth: a link-click handler that trusts a single
    /// upstream filter for something security-relevant is exactly the
    /// pattern this codebase avoids everywhere else (see CLAUDE.md's
    /// no-self-oracle / defense-in-depth threads on the redaction path).
    /// </summary>
    private static readonly HashSet<string> AllowedExternalLinkSchemes =
        new(StringComparer.OrdinalIgnoreCase) { "http", "https", "mailto" };


    /// <summary>
    /// External (http/https/mailto) link click (#625). PDFs are a phishing
    /// vector — a reader that opens arbitrary URLs on click without showing
    /// them first is a liability, so this always confirms with the actual
    /// target URL visible before navigating, and never opens anything if the
    /// scheme isn't allowlisted (should be unreachable given the parser
    /// already filtered it, but a click handler for a security-sensitive
    /// action doesn't get to assume its only caller is trustworthy).
    /// </summary>
    internal async Task OpenExternalLinkAsync(string uri)
    {
        // #1205: the URI comes from the document, and this dialog is where the
        // user makes a TRUST DECISION about it. A bidi override inside the host
        // makes the displayed URL read as a different destination than the one
        // actually opened -- precisely the phishing the confirmation exists to
        // prevent. Escape for display; open the sanitized target, never the raw string.
        // #2097/#2684: confirm and open that target.
        var target = Services.UrlOpener.ToOpenableTarget(uri);
        var shownUri = UnicodeTextSafety.EscapeForDisplay(target ?? uri);
        _logger.LogInformation("External link clicked: {Uri}", shownUri);

        if (target == null ||
            !Uri.TryCreate(target, UriKind.Absolute, out var parsed) ||
            !AllowedExternalLinkSchemes.Contains(parsed.Scheme))
        {
            _logger.LogWarning("Refusing external link with disallowed/malformed scheme: {Uri}", shownUri);
            await _dialogService.ShowMessageAsync(
                "Link Blocked",
                $"excise won't open this link — its scheme isn't one of the ones considered safe to navigate to automatically (http, https, mailto):\n\n{shownUri}");
            return;
        }

        var confirmed = await _dialogService.ShowConfirmAsync(
            "Open Link?",
            $"This will open the following link in your default browser:\n\n{shownUri}\n\n" +
            MailtoLink.RecipientsForDisplay(target) +
            (MailtoLink.AddressesOf(target) is { Count: > 0 } addresses ? LinkSite.ExplainEach(addresses) : LinkSite.Explain(parsed)) +
            (UnicodeTextSafety.ContainsBidiControl(uri)
                ? "\u26a0 This link contains text-direction control characters, which can make " +
                  "a URL display differently from where it actually leads. Treat it as untrusted.\n\n"
                : "") +
            "Only continue if you trust this destination — PDFs are a common phishing vector.");
        if (!confirmed)
        {
            _logger.LogInformation("User declined to open external link: {Uri}", shownUri);
            return;
        }

        if (!await Services.UrlOpener.OpenAsync(target))
            _logger.LogWarning("The system did not open the link: {Uri}", shownUri);
    }

    /// <summary>
    /// Click on a link excise refuses to run (#625) — /Launch (launches an
    /// external app/file), /GoToE (embedded-file destination), /GoToR
    /// (remote-file destination), or a URI action with a disallowed scheme.
    /// All are malware/exfiltration vectors PDF readers have historically
    /// been abused through; refusing with a clear message (instead of
    /// silently doing nothing, the pre-#625 behavior) is the point.
    /// </summary>
    internal async Task ShowDangerousLinkRefusalAsync(string actionType)
    {
        _logger.LogWarning("Refused dangerous link action: {ActionType}",
            UnicodeTextSafety.EscapeForDisplay(actionType));
        var reason = actionType switch
        {
            "Launch" => "it launches an external application or file",
            "GoToE" => "it navigates into an embedded file",
            "GoToR" => "it navigates into a remote file",
            // #1205: this substring is cut from the raw document URI, so it can
            // carry controls exactly as the whole URL can.
            _ when actionType.StartsWith("URI:", StringComparison.Ordinal) =>
                $"its link scheme ('{UnicodeTextSafety.EscapeForDisplay(actionType["URI:".Length..])}') " +
                "isn't one excise considers safe to open automatically",
            _ => "it's a link action type excise doesn't run automatically",
        };
        await _dialogService.ShowMessageAsync(
            "Link Blocked",
            $"excise blocked this link because {reason}. This kind of action is a common malware vector in PDFs.");
    }

    /// <summary>Status-bar hover feedback for the link under the pointer, or null when not hovering one (#625).</summary>
    /// <remarks>
    /// #1205: the hover target is how a user checks where a link goes BEFORE
    /// clicking it -- a security display in the plainest sense -- so invisible
    /// and direction-changing controls are made explicit here.
    /// </remarks>
    public void SetHoveredLinkTarget(string? target)
    {
        target = target == null ? null : UnicodeTextSafety.EscapeForDisplay(target) + LinkSite.HoverNote(target);
        this.RaiseAndSetIfChanged(ref _hoveredLinkTarget, target, nameof(HoveredLinkTarget));
    }

    /// <summary>
    /// Status-bar hover feedback for the annotation under the pointer, or null
    /// when not hovering one (#1074).
    /// </summary>
    public void SetHoveredAnnotationInfo(string? info)
    {
        // #1205: this string carries the annotation AUTHOR (/T) -- an identity
        // claim made by the document -- alongside its prose body.
        info = info == null ? null : UnicodeTextSafety.EscapeForDisplay(info);
        this.RaiseAndSetIfChanged(ref _hoveredAnnotationInfo, info, nameof(HoveredAnnotationInfo));
    }
}
