using System.Collections.Frozen;
using Excise.Objects.Primitives;

namespace Excise.Content;

/// <summary>
/// The short names inline images may use for keys, filters and color spaces (ISO 32000-2 Tables 91 and 92). The
/// content reader keeps the short keys, and drawing wants the full names of an image XObject.
/// </summary>
internal static class InlineImageNames
{
    private static readonly (string Short, string Full)[] Keys =
    [
        ("BPC", "BitsPerComponent"),
        ("CS", "ColorSpace"),
        ("D", "Decode"),
        ("DP", "DecodeParms"),
        ("F", "Filter"),
        ("H", "Height"),
        ("IM", "ImageMask"),
        ("I", "Interpolate"),
        ("L", "Length"),
        ("W", "Width"),
    ];

    private static readonly FrozenDictionary<string, string> Filters = Table(
    [
        ("AHx", "ASCIIHexDecode"),
        // Not in the standard.
        ("A", "ASCIIHexDecode"),
        ("A85", "ASCII85Decode"),
        ("LZW", "LZWDecode"),
        ("Fl", "FlateDecode"),
        ("RL", "RunLengthDecode"),
        ("CCF", "CCITTFaxDecode"),
        ("DCT", "DCTDecode"),
    ]);

    private static readonly FrozenDictionary<string, string> ColorSpaces = Table(
    [
        ("G", "DeviceGray"),
        ("RGB", "DeviceRGB"),
        ("CMYK", "DeviceCMYK"),
        ("I", "Indexed"),
    ]);

    private static readonly FrozenDictionary<string, string> FullKeys = Table(Keys);
    private static readonly FrozenDictionary<string, string> ShortKeys = Table(Keys.Select(k => (k.Full, k.Short)));

    /// <summary>Whether the standard has this key for an inline image, short or full.</summary>
    public static bool IsKey(string name) => name == "Intent" || FullKeys.ContainsKey(name) || ShortKeys.ContainsKey(name);

    public static bool IsShortKey(string name) => FullKeys.ContainsKey(name);

    /// <summary>The short form of a full key; null when it has none.</summary>
    public static string? ShortKey(string full) => ShortKeys.GetValueOrDefault(full);

    /// <summary>The full key; any other name as it is.</summary>
    public static string FullKey(string name) => FullKeys.GetValueOrDefault(name, name);

    /// <inheritdoc cref="FullKey"/>
    public static string FullFilter(string name) => Filters.GetValueOrDefault(name, name);

    /// <inheritdoc cref="FullKey"/>
    public static string FullColorSpace(string name) => ColorSpaces.GetValueOrDefault(name, name);

    /// <summary>The parameters of an inline image, named as in the dictionary of an image XObject.</summary>
    public static PdfDictionary WithFullNames(PdfDictionary parameters)
    {
        var full = new PdfDictionary();
        foreach (var (name, value) in parameters)
        {
            var key = FullKey(name.Value);
            full[key] = WithFullNames(key, value);
        }
        return full;
    }

    private static PdfObject WithFullNames(string key, PdfObject value)
    {
        switch (value)
        {
            case PdfName name when key == "Filter":
                return new PdfName(FullFilter(name.Value));
            case PdfName name when key == "ColorSpace":
                return new PdfName(FullColorSpace(name.Value));
            case PdfArray array:
                var items = new PdfArray();
                foreach (var item in array) items.Add(WithFullNames(key, item));
                return items;
            case PdfDictionary dictionary:
                var entries = new PdfDictionary();
                foreach (var (child, entry) in dictionary) entries[child] = WithFullNames(child.Value, entry);
                return entries;
            default:
                return value;
        }
    }

    private static FrozenDictionary<string, string> Table(IEnumerable<(string From, string To)> names) =>
        names.ToFrozenDictionary(n => n.From, n => n.To, StringComparer.Ordinal);
}
