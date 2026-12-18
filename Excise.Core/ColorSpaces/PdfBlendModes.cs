namespace Excise.Core.ColorSpaces;

using Excise.Core.Document;
using Excise.Core.Primitives;

/// <summary>
/// The one reading of an ExtGState <c>/BM</c> entry, shared by the content-stream walker and
/// the renderer so the two cannot disagree on which blend mode a <c>gs</c> selects (#2230).
/// </summary>
internal static class PdfBlendModes
{
    /// <summary>The blend mode names of ISO 32000-2 §11.3.5, Tables 134 and 135.</summary>
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "Normal", "Compatible",
        "Multiply", "Screen", "Overlay", "Darken", "Lighten", "ColorDodge", "ColorBurn",
        "HardLight", "SoftLight", "Difference", "Exclusion",
        "Hue", "Saturation", "Color", "Luminosity",
    };

    /// <summary>
    /// §11.6.3 / §11.3.5: <c>/BM</c> is a name or an array of names; for an array the reader
    /// uses the first name it recognises. An unrecognised name, an array with none it
    /// recognises, or anything else selects Normal. <c>Compatible</c> is the deprecated
    /// synonym of Normal (Table 134) and is returned as <c>Normal</c>.
    /// </summary>
    public static string FromObject(PdfObject? bm, PdfDocument? document = null)
    {
        var value = Resolve(bm, document);
        if (value is PdfName name)
            return Canonical(name.Value);

        if (value is PdfArray array)
        {
            foreach (var entry in array)
            {
                if (Resolve(entry, document) is PdfName candidate && Known.Contains(candidate.Value))
                    return Canonical(candidate.Value);
            }
        }

        return "Normal";
    }

    private static string Canonical(string name)
        => name == "Compatible" || !Known.Contains(name) ? "Normal" : name;

    private static PdfObject? Resolve(PdfObject? obj, PdfDocument? document)
        => obj is PdfReference && document != null ? document.Resolve(obj) : obj;
}
