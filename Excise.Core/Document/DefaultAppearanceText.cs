using System.Globalization;
using System.Text;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>Reads a <c>/DA</c> string, which says how a form field or a text box draws its text (ISO 32000-2 §12.7.4.3).</summary>
internal static class DefaultAppearanceText
{
    private static readonly char[] DaWhitespace = { ' ', '\t', '\r', '\n', '\f', '\0' };

    /// <summary>
    /// The font name and size of the last <c>Tf</c> in <paramref name="da"/>, and
    /// its colour operators (<c>g</c>, <c>rg</c>, <c>k</c>; black when none).
    /// Anything else in a <c>/DA</c> is ignored.
    /// </summary>
    internal static bool TryParse(string da, out string fontName, out double size, out string colorOps)
    {
        fontName = string.Empty;
        size = 0;
        colorOps = "0 g";
        var tokens = da.Split(DaWhitespace, StringSplitOptions.RemoveEmptyEntries);
        var found = false;
        string? color = null;
        for (var i = 0; i < tokens.Length; i++)
        {
            switch (tokens[i])
            {
                case "Tf" when i >= 2 && tokens[i - 2].StartsWith('/')
                    && double.TryParse(tokens[i - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s):
                    fontName = DecodeName(tokens[i - 2][1..]);
                    size = Math.Abs(s);
                    found = fontName.Length > 0;
                    break;
                case "g" when Operands(tokens, i, 1) is { } g: color = g + " g"; break;
                case "rg" when Operands(tokens, i, 3) is { } rg: color = rg + " rg"; break;
                case "k" when Operands(tokens, i, 4) is { } k: color = k + " k"; break;
            }
        }
        if (color != null) colorOps = color;
        return found;
    }

    private static string? Operands(string[] tokens, int op, int count)
    {
        if (op < count) return null;
        var values = new string[count];
        for (var j = 0; j < count; j++)
        {
            if (!double.TryParse(tokens[op - count + j], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                return null;
            values[j] = PdfNumberFormatter.Format(Math.Clamp(v, 0, 1));
        }
        return string.Join(' ', values);
    }

    private static string DecodeName(string raw)
    {
        if (raw.IndexOf('#') < 0) return raw;
        var bytes = new List<byte>();
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '#' && i + 2 < raw.Length
                && byte.TryParse(raw.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.Add((byte)raw[i]);
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>The colour a <c>g</c>, <c>rg</c> or <c>k</c> with its operands sets, as red, green and blue in 0..1.</summary>
    internal static (double R, double G, double B) TextColor(string colorOps)
    {
        var tokens = colorOps.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var v = tokens[..^1].Select(t => Math.Clamp(double.Parse(t, System.Globalization.CultureInfo.InvariantCulture), 0, 1)).ToArray();
        return tokens[^1] switch
        {
            "rg" => (v[0], v[1], v[2]),
            // The device conversion of ISO 32000-2 §10.4.2; a text colour, not a rendering.
            "k" => (1 - Math.Min(1, v[0] + v[3]), 1 - Math.Min(1, v[1] + v[3]), 1 - Math.Min(1, v[2] + v[3])),
            _ => (v[0], v[0], v[0]),
        };
    }
}
