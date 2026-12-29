using System.Globalization;
using System.Xml.Linq;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>A colour in gray, RGB or CMYK, by its number of parts, each from 0 to 1, and its opacity.</summary>
internal sealed record OfdColor(double[] Parts, double Alpha)
{
    public static OfdColor Black { get; } = new([0], 1);

    /// <summary>Reads a plain colour. One without a value is black.</summary>
    public static OfdColor Read(XElement element, OfdResources resources)
    {
        var alpha = Math.Clamp(element.Number("Alpha", 255) / 255, 0, 1);
        var space = resources.Find("ColorSpace", element.Text("ColorSpace"))?.Element;
        var value = element.Text("Value");
        if (value == null && element.Text("Index") is { } index && int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            value = space.Child("Palette").Children("CV").ElementAtOrDefault(number)?.Value;

        var most = Math.Pow(2, Math.Clamp(space.Number("BitsPerComponent", 8), 1, 16)) - 1;
        var words = OfdXml.Words(value);
        if (words is [['#', _, _, _, _, _, _]])
            words = ["#" + words[0][1..3], "#" + words[0][3..5], "#" + words[0][5..7]];
        // The number of values tells the space better than the reference to one, which can be missing or wrong.
        return words.Length is 1 or 3 or 4
            ? new OfdColor([.. words.Select(w => Math.Clamp(Part(w) / most, 0, 1))], alpha)
            : Black with { Alpha = alpha };
    }

    private static double Part(string word) =>
        word[0] == '#'
            ? uint.TryParse(word.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : 0
            : MarkupNumbers.Read(word) ?? 0;

    /// <summary>The operator that makes it the colour of fills; in capitals, of lines.</summary>
    public string Operator => Parts.Length switch { 1 => "g", 3 => "rg", _ => "k" };

    public OfdColor ToRgb() => Parts switch
    {
        [var gray] => this with { Parts = [gray, gray, gray] },
        [var c, var m, var y, var k] => this with { Parts = [(1 - c) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k)] },
        _ => this,
    };
}
