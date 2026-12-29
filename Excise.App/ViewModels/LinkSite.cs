using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.App.ViewModels;

/// <summary>
/// Which site a link really opens, for the "Open Link?" question and the hover text (#2710). A web
/// address can look like another site's: with letters from another alphabet that look the same, or with
/// a familiar name before an @, which is a user name and not the site.
/// </summary>
internal static class LinkSite
{
    /// <summary>The site on its own line, with what to know about it; empty for an email link to an ordinary address.</summary>
    internal static string Explain(Uri link)
    {
        if (link.IdnHost.Length == 0)
            return string.Empty;
        var isWeb = IsWeb(link);
        var otherLetters = HasOtherLetters(link);
        var text = isWeb || otherLetters ? (isWeb ? UiText.Format(Strings.Site, link.IdnHost) : UiText.Format(Strings.EmailGoesTo, link.IdnHost)) + "\n\n" : string.Empty;
        if (otherLetters)
            text += (Strings.ThisNameHasLettersOutsideThe) + "\n\n";
        if (isWeb && link.UserInfo.Length > 0)
            text += Strings.ThePartOfThisLinkBefore + "\n\n";
        return text;
    }

    /// <summary>As <see cref="Explain"/>, for each address an email goes to, because any of them can mislead.</summary>
    internal static string ExplainEach(IEnumerable<string> emailAddresses) =>
        string.Concat(emailAddresses
            .Select(a => Uri.TryCreate("mailto:" + a, UriKind.Absolute, out var link) ? Explain(link) : string.Empty)
            .Distinct());

    /// <summary>The site in parentheses when the address itself can mislead; otherwise empty.</summary>
    internal static string HoverNote(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var link) && link.IdnHost.Length > 0
            && (HasOtherLetters(link) || (IsWeb(link) && link.UserInfo.Length > 0))
            ? (" " + UiText.Format(Strings.Site2, link.IdnHost))
            : string.Empty;

    private static bool IsWeb(Uri link) => link.Scheme == Uri.UriSchemeHttp || link.Scheme == Uri.UriSchemeHttps;

    // A link can also carry the "xn--" form itself.
    private static bool HasOtherLetters(Uri link) =>
        link.IdnHost.StartsWith("xn--", StringComparison.OrdinalIgnoreCase)
        || link.IdnHost.Contains(".xn--", StringComparison.OrdinalIgnoreCase);
}
