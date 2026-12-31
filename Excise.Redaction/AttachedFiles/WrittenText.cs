using System.Text;
using System.Text.RegularExpressions;
using Excise.Content.Text;
using Excise.Content.Text.Search;

namespace Excise.Redaction.AttachedFiles;

/// <summary>How an attached text file writes its text, and what a reader of the file sees.</summary>
internal static partial class WrittenText
{
    /// <summary>How a file is written. <see cref="Markup"/> is XML, <see cref="Html"/> also anything with tags that isn't well formed.</summary>
    internal enum Syntax { Plain, Csv, Markup, Html, Json }

    /// <summary>How deep JSON and XML may be nested; a deeper file is read as plain text or loose tags.</summary>
    internal const int MaxDepth = 256;

    [GeneratedRegex(@"\\(?:u([0-9a-fA-F]{4})|([""\\/bfnrt]))")]
    private static partial Regex JsonEscape();

    /// <summary><paramref name="written"/> with its character codes read, and where each character starts; null offsets when there is no code.</summary>
    internal static (string Text, int[]? Offsets) Read(string written, Syntax syntax) => syntax switch
    {
        Syntax.Markup or Syntax.Html when MarkupText.Decode(written) is { } read => read,
        Syntax.Json when DecodeJson(written) is { } read => read,
        _ => (written, null),
    };

    private static (string Text, int[] Offsets)? DecodeJson(string json)
    {
        var escapes = JsonEscape().Matches(json);
        if (escapes.Count == 0) return null;
        var text = new StringBuilder(json.Length);
        var offsets = new List<int>(json.Length + 1);
        var at = 0;
        foreach (Match escape in escapes)
        {
            for (; at < escape.Index; at++) { text.Append(json[at]); offsets.Add(at); }
            text.Append(escape.Groups[1].Success
                ? (char)Convert.ToInt32(escape.Groups[1].Value, 16)
                : escape.Groups[2].Value[0] switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', var c => c });
            offsets.Add(at);
            at += escape.Length;
        }
        for (; at < json.Length; at++) { text.Append(json[at]); offsets.Add(at); }
        offsets.Add(at);
        return (text.ToString(), offsets.ToArray());
    }
}
