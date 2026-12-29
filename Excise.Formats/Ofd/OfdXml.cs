using System.Globalization;
using System.Xml.Linq;
using Excise.Core.Graphics;
using Excise.Formats.Shared;
using Excise.Formats.Xps;

namespace Excise.Formats.Ofd;

/// <summary>
/// Reads OFD markup. Elements are found by their local name, because files in use have more than one
/// namespace for the same vocabulary.
/// </summary>
internal static class OfdXml
{
    private static readonly char[] Blanks = [' ', '\t', '\r', '\n', ','];

    /// <summary>The most numbers a run length may stand for; no line of text has more glyphs.</summary>
    private const int MaxRepeat = 1_000_000;

    public static XElement? Child(this XElement? element, string name) =>
        element?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    public static IEnumerable<XElement> Children(this XElement? element, string name) =>
        element?.Elements().Where(e => e.Name.LocalName == name) ?? [];

    /// <summary>The text of a child; null when it is missing or blank.</summary>
    public static string? ChildText(this XElement? element, string name) =>
        element.Child(name)?.Value.Trim() is { Length: > 0 } text ? text : null;

    /// <summary>An attribute's text; null when it is missing or blank.</summary>
    public static string? Text(this XElement? element, string name) =>
        ((string?)element?.Attribute(name))?.Trim() is { Length: > 0 } text ? text : null;

    public static double Number(this XElement? element, string name, double otherwise) => MarkupNumbers.Read(element.Text(name)) ?? otherwise;

    public static bool? Flag(string? text) => text?.Trim() switch { "true" or "True" or "1" => true, "false" or "False" or "0" => false, _ => null };

    public static bool Flag(this XElement? element, string name, bool otherwise) => Flag(element.Text(name)) ?? otherwise;

    /// <summary>A box written as "x y width height"; null when it is missing, unreadable or turned inside out.</summary>
    public static PageBounds? Box(string? text) =>
        MarkupNumbers.List(text, 4) is [var x, var y, >= 0 and var width, >= 0 and var height] ? new PageBounds(x, y, x + width, y + height) : null;

    public static ContentTransform? Matrix(this XElement? element, string name) =>
        MarkupNumbers.List(element.Text(name), 6) is [var a, var b, var c, var d, var e, var f] ? new ContentTransform(a, b, c, d, e, f) : null;

    public static string[] Words(string? text) => (text ?? "").Split(Blanks, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The numbers in a list where "g 3 5.5" stands for 5.5 three times. The standard's text leaves this
    /// form out of its tables; every program writes it. A list that cannot be read ends there.
    /// </summary>
    public static double[] Numbers(string? text)
    {
        var words = Words(text);
        var numbers = new List<double>(words.Length);
        for (var i = 0; i < words.Length; i++)
        {
            if (words[i] is "g" or "G")
            {
                if (i + 2 >= words.Length || !int.TryParse(words[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                    || count > MaxRepeat || MarkupNumbers.Read(words[i + 2]) is not { } value)
                    break;
                if (numbers.Count + count > MaxRepeat)
                    throw new PackageLimitException("a list of numbers in it is too long");
                numbers.AddRange(Enumerable.Repeat(value, count));
                i += 2;
            }
            else if (MarkupNumbers.Read(words[i]) is { } number)
            {
                numbers.Add(number);
            }
            else
            {
                break;
            }
        }
        return [.. numbers];
    }

    /// <summary>
    /// Path data as a geometry. OFD has the commands of XPS under other letters: S starts a figure, B is a
    /// cubic curve and C closes.
    /// </summary>
    public static MarkupPath? Path(string? data, bool isNonZero)
    {
        if (string.IsNullOrWhiteSpace(data))
            return null;
        var text = string.Create(data.Length + 3, (data, isNonZero), static (span, from) =>
        {
            (from.isNonZero ? "F1 " : "F0 ").CopyTo(span);
            for (var i = 0; i < from.data.Length; i++)
                span[i + 3] = from.data[i] switch { 'S' => 'M', 'B' => 'C', 'C' => 'Z', var other => other };
        });
        return MarkupPath.Read(new XpsValue(text, null, new XpsScope(null, "/")));
    }

    public static bool IsNonZero(this XElement element) => element.Text("Rule") is not ("Even-Odd" or "EvenOdd" or "evenodd");
}
