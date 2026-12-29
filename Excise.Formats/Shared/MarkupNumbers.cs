using System.Globalization;
using System.Xml.Linq;

namespace Excise.Formats.Shared;

/// <summary>Reads the numbers in XPS and OFD markup.</summary>
internal static class MarkupNumbers
{
    public static double? Read(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    public static double Number(XElement element, string attribute, double otherwise) =>
        Read((string?)element.Attribute(attribute)) ?? otherwise;

    /// <summary>The numbers in "1,2 3,4"; null when there are not exactly <paramref name="count"/>.</summary>
    public static double[]? List(string? text, int count)
    {
        var parts = (text ?? "").Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != count)
            return null;
        var numbers = new double[count];
        for (var i = 0; i < count; i++)
        {
            if (Read(parts[i]) is not { } number)
                return null;
            numbers[i] = number;
        }
        return numbers;
    }

    /// <summary>Dash and gap lengths, in line widths; none for a solid line or one that cannot be read.</summary>
    public static double[] Dashes(string? text)
    {
        var numbers = (text ?? "").Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(Read).ToArray();
        return numbers.All(n => n is >= 0) && numbers.Sum() > 0 ? [.. numbers.Select(n => n!.Value)] : [];
    }

    public static (double X, double Y)? Point(string? text) => List(text, 2) is [var x, var y] ? (x, y) : null;
}
