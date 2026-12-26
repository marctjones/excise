using System;
using System.Collections.Generic;
using System.Text;

namespace Excise.App.Services;

/// <summary>
/// A <c>mailto:</c> address with only the fields RFC 6068 expects people to use (#2684).
/// Extra parameters, <c>attach</c> and <c>attachment</c> above all, never reach the mail program.
/// </summary>
internal static class MailtoLink
{
    private static readonly HashSet<string> AllowedFields =
        new(StringComparer.OrdinalIgnoreCase) { "to", "cc", "bcc", "subject", "body" };

    /// <summary>The address with disallowed query fields removed. Other schemes are returned as they are.</summary>
    internal static string Sanitize(string url)
    {
        if (!url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return url;

        var rest = url["mailto:".Length..];
        var queryAt = rest.IndexOf('?');
        var to = queryAt < 0 ? rest : rest[..queryAt];
        if (queryAt < 0)
            return "mailto:" + to;

        var kept = new List<string>();
        foreach (var field in rest[(queryAt + 1)..].Split('&'))
        {
            if (field.Length == 0)
                continue;
            var eq = field.IndexOf('=');
            var name = Uri.UnescapeDataString(eq < 0 ? field : field[..eq]);
            if (AllowedFields.Contains(name))
                kept.Add(field);
        }

        return kept.Count == 0 ? "mailto:" + to : "mailto:" + to + "?" + string.Join("&", kept);
    }

    /// <summary>Who the email goes to, and the copies, each on its own line. Empty when there is no address.</summary>
    internal static string RecipientsForDisplay(string mailto)
    {
        if (!mailto.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        var rest = mailto["mailto:".Length..];
        var queryAt = rest.IndexOf('?');
        var to = DecodeList(queryAt < 0 ? rest : rest[..queryAt]);
        string? cc = null, bcc = null;
        if (queryAt >= 0)
        {
            foreach (var field in rest[(queryAt + 1)..].Split('&'))
            {
                var eq = field.IndexOf('=');
                if (eq < 0)
                    continue;
                var name = Uri.UnescapeDataString(field[..eq]);
                var value = DecodeList(field[(eq + 1)..]);
                if (name.Equals("to", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
                    to = to.Length == 0 ? value : to + ", " + value;
                else if (name.Equals("cc", StringComparison.OrdinalIgnoreCase))
                    cc = value;
                else if (name.Equals("bcc", StringComparison.OrdinalIgnoreCase))
                    bcc = value;
            }
        }

        var text = new StringBuilder();
        if (to.Length > 0)
            text.Append("To: ").Append(to).Append('\n');
        if (!string.IsNullOrEmpty(cc))
            text.Append("Cc: ").Append(cc).Append('\n');
        if (!string.IsNullOrEmpty(bcc))
            text.Append("Bcc: ").Append(bcc).Append('\n');
        return text.Length == 0 ? string.Empty : text.Append('\n').ToString();
    }

    private static string DecodeList(string value) =>
        Uri.UnescapeDataString(value.Replace("+", "%20")).Trim();
}
