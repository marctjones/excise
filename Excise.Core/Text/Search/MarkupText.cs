using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Excise.Core.Content;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Reads XMP packets and rich text the way a reader does (#2657, #2658): a letter can be written as a
/// character code (<c>&amp;#83;</c>), and in rich text a word can be split across elements.
/// </summary>
internal static partial class MarkupText
{
    [GeneratedRegex("&(?:#([0-9]{1,7})|#[xX]([0-9a-fA-F]{1,6})|([a-zA-Z][a-zA-Z0-9]{1,31}));")]
    private static partial Regex Reference();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    /// <summary>
    /// <paramref name="markup"/> with every character code read, and for each character of the result the
    /// offset it starts at in <paramref name="markup"/>, plus one past the end. Null when it has no code.
    /// </summary>
    internal static (string Text, int[] Offsets)? Decode(string markup)
    {
        var references = Reference().Matches(markup);
        if (references.Count == 0) return null;
        var text = new StringBuilder(markup.Length);
        var offsets = new List<int>(markup.Length + 1);
        var at = 0;
        foreach (Match reference in references)
        {
            if (CharacterOf(reference) is not { } character) continue;
            for (; at < reference.Index; at++) { text.Append(markup[at]); offsets.Add(at); }
            foreach (var unit in character) { text.Append(unit); offsets.Add(at); }
            at += reference.Length;
        }
        for (; at < markup.Length; at++) { text.Append(markup[at]); offsets.Add(at); }
        offsets.Add(at);
        return (text.ToString(), offsets.ToArray());
    }

    private static string? CharacterOf(Match reference)
    {
        if (reference.Groups[3].Success)
            return reference.Groups[3].Value switch { "amp" => "&", "lt" => "<", "gt" => ">", "quot" => "\"", "apos" => "'", _ => Named(reference.Value) };
        var code = reference.Groups[1].Success
            ? int.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture)
            : int.Parse(reference.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return code is > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32(code) : null;
    }

    /// <summary>An HTML name such as <c>&amp;nbsp;</c>; null when it is not one .NET knows.</summary>
    private static string? Named(string reference) =>
        WebUtility.HtmlDecode(reference) is var text && text != reference ? text : null;

    /// <summary>Is there a character code in <paramref name="markup"/> that <see cref="Decode"/> leaves as written?</summary>
    internal static bool HasUnknownReference(string markup) => Reference().Matches(markup).Any(r => CharacterOf(r) == null);

    /// <summary>The readings of rich text to search: as written, and as shown, without its markup.</summary>
    internal static IEnumerable<string> Readings(string richText)
    {
        yield return richText;
        // Markup goes first: a decoded &lt; does not start any.
        var plain = Tag().Replace(richText, "");
        yield return Decode(plain) is { } decoded ? decoded.Text : plain;
    }

    /// <summary>
    /// The text of a value that may be a string or a stream (§7.9.3). Null when it is neither;
    /// <paramref name="unreadable"/> when it is a stream that cannot be decoded.
    /// </summary>
    internal static string? StringOrStream(IPdfObjectSource document, PdfObject? value, out bool unreadable)
    {
        unreadable = false;
        switch (document.Resolve(value ?? PdfNull.Instance))
        {
            case PdfString text: return text.Value;
            case PdfStream stream:
                if (stream.IsFiltered && !stream.TryEnsureDecoded()) { unreadable = true; return null; }
                var bytes = stream.DecodedData;
                // Rich text is XML, so UTF-8 unless it is marked otherwise; a text stream follows the string rules.
                try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
                catch (DecoderFallbackException) { return new PdfString(bytes).Value; }
            default: return null;
        }
    }
}
