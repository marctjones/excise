using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Interchange;

/// <summary>
/// The appearance of a stamp in XFDF: its <c>/AP</c> dictionary written as XML, in base64 (ISO 19444-1,
/// <c>appearance</c>). A stamp is the one comment whose look the rest of the file does not describe.
/// </summary>
internal static class XfdfAppearance
{
    private const int MaxObjects = 20_000;
    private const int MaxBytes = 16 * 1024 * 1024;

    /// <returns>Null when it cannot be read.</returns>
    internal static PdfDictionary? Read(string base64, PdfDocument objects)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(Convert.FromBase64String(base64)), XfdfFormat.SafeXml(FormsDataFile.MaxBytes));
            return Value(XfdfFormat.Load(reader), objects) as PdfDictionary;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or XmlException or FormsDataException)
        {
            return null;
        }
    }

    private static PdfObject? Value(XElement element, PdfDocument objects)
    {
        var text = element.Attribute("VAL")?.Value ?? "";
        switch (element.Name.LocalName.ToUpperInvariant())
        {
            case "INT":
                return new PdfInteger(long.Parse(text, CultureInfo.InvariantCulture));
            case "FIXED":
                return new PdfReal(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture));
            case "NAME":
                return PdfName.FromText(text);
            case "BOOL":
                return PdfBoolean.Get(text == "true");
            case "STRING":
                return new PdfString(element.Attribute("ENCODING")?.Value == "HEX" ? Convert.FromHexString(text) : Encoding.Latin1.GetBytes(text));
            case "NULL":
                return PdfNull.Instance;
            case "ARRAY":
                return new PdfArray(element.Elements().Select(e => Value(e, objects)).OfType<PdfObject>());
            case "DICT":
                return Entries(element, objects);
            case "STREAM":
                var entries = Entries(element, objects);
                foreach (var key in new[] { "F", "FFilter", "FDecodeParms", "Ref", "OPI" })
                    entries.Remove(key);
                return objects.AddIndirectObject(Stream(entries, element.Elements().FirstOrDefault(e => e.Name.LocalName == "DATA")));
            default:
                return null;
        }
    }

    private static PdfDictionary Entries(XElement element, PdfDocument objects)
    {
        var dictionary = new PdfDictionary();
        foreach (var child in element.Elements())
            if (child.Attribute("KEY")?.Value is { Length: > 0 } key && Value(child, objects) is { } value)
                dictionary[PdfName.FromText(key)] = value;
        return dictionary;
    }

    /// <summary>"RAW" data is as in the PDF, with its filters; "FILTERED" data has been through them.</summary>
    private static PdfStream Stream(PdfDictionary entries, XElement? data)
    {
        var bytes = data?.Attribute("ENCODING")?.Value == "HEX"
            ? Convert.FromHexString(string.Concat(data.Value.Where(c => !char.IsWhiteSpace(c))))
            : Encoding.Latin1.GetBytes(data?.Value ?? "");
        if (data?.Attribute("MODE")?.Value != "RAW")
        {
            entries.Remove("Filter");
            entries.Remove("DecodeParms");
        }
        entries.SetInt("Length", bytes.Length);
        return new PdfStream(entries, bytes);
    }

    /// <returns>Null when the appearance is too large, or refers to itself.</returns>
    internal static string? Write(PdfDictionary appearances, PdfDocument objects)
    {
        var budget = new Budget();
        var element = Element(appearances, "AP", objects, budget, 0);
        return budget.IsSpent || element == null
            ? null
            : Convert.ToBase64String(Encoding.UTF8.GetBytes(element.ToString(SaveOptions.DisableFormatting)));
    }

    private sealed class Budget
    {
        private int _objects, _bytes;
        internal bool IsSpent => _objects > MaxObjects || _bytes > MaxBytes;
        internal void Spend(int bytes) => (_objects, _bytes) = (_objects + 1, (int)Math.Min(int.MaxValue, (long)_bytes + bytes));
        internal void SpendAll() => _objects = MaxObjects + 1;
    }

    private static XElement? Element(PdfObject? value, string? key, PdfDocument objects, Budget budget, int depth)
    {
        value = value == null ? null : objects.Resolve(value);
        budget.Spend(value is PdfStream s ? s.EncodedData.Length : 0);
        if (depth > FormsDataFile.MaxDepth)
            budget.SpendAll();
        if (budget.IsSpent)
            return null;

        XElement Make(string name, string? text = null) => new(name,
            key == null ? null : new XAttribute("KEY", key),
            text == null ? null : new XAttribute("VAL", text));
        switch (value)
        {
            case PdfInteger number:
                return Make("INT", number.Value.ToString(CultureInfo.InvariantCulture));
            case PdfReal number:
                return Make("FIXED", number.Value.ToString("0.######", CultureInfo.InvariantCulture));
            case PdfBoolean boolean:
                return Make("BOOL", boolean.Value ? "true" : "false");
            case PdfName name:
                return Make("NAME", name.Text);
            case PdfString text:
                var hex = Make("STRING", Convert.ToHexString(text.Bytes));
                hex.SetAttributeValue("ENCODING", "HEX");
                return hex;
            case PdfArray array:
                var list = Make("ARRAY");
                foreach (var item in array)
                    list.Add(Element(item, null, objects, budget, depth + 1));
                return list;
            case PdfDictionary dictionary:
                var made = Make(dictionary is PdfStream ? "STREAM" : "DICT");
                foreach (var (name, item) in dictionary)
                    if (dictionary is not PdfStream || name.Value != "Length")
                        made.Add(Element(item, name.Text, objects, budget, depth + 1));
                if (dictionary is PdfStream stream)
                {
                    made.AddFirst(new XElement("INT", new XAttribute("KEY", "Length"), new XAttribute("VAL", stream.EncodedData.Length)));
                    made.Add(new XElement("DATA", new XAttribute("MODE", "RAW"), new XAttribute("ENCODING", "HEX"),
                        Convert.ToHexString(stream.EncodedData)));
                }
                return made;
            default:
                return null;
        }
    }
}
