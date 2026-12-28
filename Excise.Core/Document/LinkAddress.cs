using System.Diagnostics.CodeAnalysis;

namespace Excise.Core.Document;

/// <summary>
/// Reads the address of a link. <see cref="Uri"/> takes only one address before the "?" of a mailto link, but
/// <c>mailto:a@example.com,b@example.com</c> is valid (RFC 6068, section 2) and common.
/// </summary>
internal static class LinkAddress
{
    private const string Mailto = "mailto:";

    /// <summary>
    /// The parsed address; false when it is malformed. The addresses of a mailto link after the first move to a
    /// <c>to</c> field, which means the same.
    /// </summary>
    internal static bool TryParse(string? address, [NotNullWhen(true)] out Uri? parsed) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out parsed)
        || (WithOneAddressFirst(address?.Trim()) is { } rewritten && Uri.TryCreate(rewritten, UriKind.Absolute, out parsed));

    private static string? WithOneAddressFirst(string? link)
    {
        if (link == null || !link.StartsWith(Mailto, StringComparison.OrdinalIgnoreCase))
            return null;

        var rest = link[Mailto.Length..];
        var queryAt = rest.IndexOf('?');
        // Outlook writes semicolons.
        var addresses = (queryAt < 0 ? rest : rest[..queryAt]).Split([',', ';'])
            .Select(TrimSpaces).Where(a => a.Length > 0).ToList();
        if (addresses.Count == 0 || !addresses.TrueForAll(IsOneAddress))
            return null;

        var fields = new List<string>();
        if (addresses.Count > 1)
        {
            // Inside a field "&" would begin another one, and some mail programs read "+" as a space.
            fields.Add("to=" + string.Join(",", addresses.Skip(1)
                .Select(a => a.Replace("&", "%26", StringComparison.Ordinal).Replace("+", "%2B", StringComparison.Ordinal))));
        }
        if (queryAt >= 0 && queryAt + 1 < rest.Length)
            fields.Add(rest[(queryAt + 1)..]);
        return Mailto + addresses[0] + (fields.Count == 0 ? string.Empty : "?" + string.Join("&", fields));
    }

    private static bool IsOneAddress(string address) =>
        Uri.TryCreate(Mailto + address, UriKind.Absolute, out var uri)
        && uri.UserInfo.Length > 0 && uri.Host.Length > 0 && uri.Fragment.Length == 0;

    private static string TrimSpaces(string text)
    {
        text = text.Trim();
        while (text.StartsWith("%20", StringComparison.Ordinal))
            text = text[3..].TrimStart();
        while (text.EndsWith("%20", StringComparison.Ordinal))
            text = text[..^3].TrimEnd();
        return text;
    }
}
