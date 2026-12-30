using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Excise.Objects.Primitives;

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

    /// <summary>
    /// Everyone the email goes to, and the copies, each kind on its own line. Empty when there is no address.
    /// A link can repeat a field, and the mail program gets them all, so all are listed.
    /// </summary>
    internal static string RecipientsForDisplay(string mailto)
    {
        var (to, cc, bcc) = Read(mailto);
        var text = new StringBuilder();
        AppendLine(text, "To", to);
        AppendLine(text, "Cc", cc);
        AppendLine(text, "Bcc", bcc);
        return text.Length == 0 ? string.Empty : text.Append('\n').ToString();
    }

    /// <summary>Every address the email goes to, one by one. Empty for other links.</summary>
    internal static IReadOnlyList<string> AddressesOf(string mailto)
    {
        var (to, cc, bcc) = Read(mailto);
        return [.. to.Concat(cc).Concat(bcc)
            .SelectMany(l => l.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))];
    }

    private static (List<string> To, List<string> Cc, List<string> Bcc) Read(string mailto)
    {
        List<string> to = [], cc = [], bcc = [];
        if (!mailto.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return (to, cc, bcc);

        var rest = mailto["mailto:".Length..];
        var queryAt = rest.IndexOf('?');
        Add(to, queryAt < 0 ? rest : rest[..queryAt]);
        if (queryAt >= 0)
        {
            foreach (var field in rest[(queryAt + 1)..].Split('&'))
            {
                var eq = field.IndexOf('=');
                if (eq < 0)
                    continue;
                var kind = Uri.UnescapeDataString(field[..eq]).ToLowerInvariant() switch
                {
                    "to" => to,
                    "cc" => cc,
                    "bcc" => bcc,
                    _ => null,
                };
                if (kind != null)
                    Add(kind, field[(eq + 1)..]);
            }
        }
        return (to, cc, bcc);
    }

    private static void Add(List<string> recipients, string encoded)
    {
        // In a mailto link "+" is a plus sign, as in name+tag@example.com, and not a space (RFC 6068, section 5).
        var decoded = Uri.UnescapeDataString(encoded).Trim();
        if (decoded.Length > 0)
            recipients.Add(OnOneLine(decoded));
    }

    private static void AppendLine(StringBuilder text, string label, List<string> recipients)
    {
        if (recipients.Count > 0)
            text.Append(label).Append(": ").AppendJoin(", ", recipients).Append('\n');
    }

    /// <summary>
    /// The link comes from the document, and a line break in an address would write a line of its own into
    /// the question. <see cref="UnicodeTextSafety"/> keeps line breaks and tabs, so they are shown as codes here.
    /// </summary>
    private static string OnOneLine(string text) => UnicodeTextSafety.EscapeForDisplay(text)
        .Replace("\r", "[U+000D]", StringComparison.Ordinal)
        .Replace("\n", "[U+000A]", StringComparison.Ordinal)
        .Replace("\t", "[U+0009]", StringComparison.Ordinal)
        .Replace("\u2028", "[U+2028]", StringComparison.Ordinal)
        .Replace("\u2029", "[U+2029]", StringComparison.Ordinal);
}
