using System.Text.RegularExpressions;

namespace Excise.Core.Document;

/// <summary>Reads one short property, such as <c>pdfaid:part</c>, from the text of an XMP packet.</summary>
/// <remarks>
/// XMP permits two serialisations: an element (<c>&lt;pdfaid:part&gt;2&lt;/pdfaid:part&gt;</c>), whose start
/// tag may have attributes, and an attribute (<c>pdfaid:part="2"</c>). The attribute part requires
/// whitespace first, so <c>&lt;pdfaid:parts&gt;</c> does not match <c>part</c>. The captures are
/// length-bounded and contain no nested quantifier, so they stay linear on hostile input.
/// </remarks>
internal static class XmpProperty
{
    /// <param name="name">The property with its prefix.</param>
    internal static Regex Pattern(string name) => new(
        $"<{name}(?:\\s[^>]{{0,256}})?>\\s*(?<v>[^<]{{1,16}}?)\\s*</{name}>"
        + $"|\\b{name}\\s*=\\s*\"(?<v>[^\"]{{1,16}})\""
        + $"|\\b{name}\\s*=\\s*'(?<v>[^']{{1,16}})'",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(2));

    /// <summary>The trimmed value <paramref name="pattern"/> finds, or null when there is none or it is blank.</summary>
    internal static string? Read(string xmp, Regex pattern)
    {
        Match match;
        try { match = pattern.Match(xmp); }
        catch (RegexMatchTimeoutException) { return null; }
        if (!match.Success) return null;
        var value = match.Groups["v"].Value.Trim();
        return value.Length == 0 ? null : value;
    }
}
