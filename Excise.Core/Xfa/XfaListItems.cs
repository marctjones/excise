namespace Excise.Core.Xfa;

/// <summary>
/// The items a script gave a choice list (#2924), as one text that is kept, compared and undone like the other things
/// scripts change: <c>shown=saved</c> for each, with <c>&amp;</c> between them and both parts escaped.
/// </summary>
internal static class XfaListItems
{
    /// <summary>Far more than a person can choose from, and little enough that a script can't fill the memory with them.</summary>
    public const int MaxItems = 2000, MaxLength = 200_000;

    /// <summary>The text for these items; null when there are too many.</summary>
    public static string? Write(IReadOnlyCollection<XfaItem> items)
    {
        if (items.Count > MaxItems)
            return null;
        var text = string.Join('&', items.Select(i => Uri.EscapeDataString(i.Display) + "=" + Uri.EscapeDataString(i.Save)));
        return text.Length > MaxLength ? null : text;
    }

    public static List<XfaItem> Read(string text)
    {
        var items = new List<XfaItem>();
        foreach (var item in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var middle = item.IndexOf('=');
            if (middle >= 0)
                items.Add(new XfaItem(Uri.UnescapeDataString(item[..middle]), Uri.UnescapeDataString(item[(middle + 1)..])));
        }
        return items;
    }

    public static bool IsValid(string text) => text.Length <= MaxLength && Read(text) is var items && items.Count <= MaxItems && Write(items) == text;
}
