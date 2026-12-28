using System.Globalization;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using Excise.Core.Writing;

namespace Excise.Core.Interchange;

/// <summary>Reads and writes FDF, the Forms Data Format (ISO 32000-2 §12.7.8).</summary>
internal static class FdfFormat
{
    private const int MaxObjects = 200_000;
    /// <summary>Each one may cost a scan to the end of the file.</summary>
    private const int MaxDamagedObjects = 50;

    /// <summary>Entries that can make a stream's data come from another file or address (§7.3.8.2 Table 5, §8.10.4).</summary>
    private static readonly string[] ExternalData = ["F", "FFilter", "FDecodeParms", "Ref", "OPI"];

    internal static void Read(byte[] data, FormsDataFile file)
    {
        var (parsed, trailer) = ParseObjects(data);
        if (trailer?.ContainsKey("Encrypt") == true)
            throw new FormsDataException("The file is encrypted. Excise cannot read encrypted FDF files.");

        var numbers = parsed.ToDictionary(o => o.Key, _ => file.Objects.AddIndirectObject(PdfNull.Instance));
        var copies = new Dictionary<int, PdfObject>();
        foreach (var (number, value) in parsed)
        {
            copies[number] = Renumber(value, numbers);
            file.Objects.ReplaceIndirectObject(numbers[number].ObjectNum, copies[number]);
        }

        var root = trailer?.GetOptional("Root") is PdfReference reference
            ? copies.GetValueOrDefault(reference.ObjectNum) as PdfDictionary
            : null;
        root = root?.ContainsKey("FDF") == true ? root : copies.Values.OfType<PdfDictionary>().LastOrDefault(d => d.ContainsKey("FDF"));
        if (root == null || Dictionary(file, root, "FDF") is not { } fdf)
            throw new FormsDataException("The file has no form data or comments.");

        ReadContents(file, fdf);
    }

    /// <summary>
    /// The objects in file order; a later one replaces an earlier one of its number, as in an update. An
    /// FDF file needs no cross-reference table (§12.7.8.2.3), so none is looked for.
    /// </summary>
    private static (Dictionary<int, PdfObject> Objects, PdfDictionary? Trailer) ParseObjects(byte[] data)
    {
        var objects = new Dictionary<int, PdfObject>();
        PdfDictionary? trailer = null;
        using var parser = new PdfParser(data)
        {
            MaxNestingDepth = FormsDataFile.MaxDepth,
            // A stream's /Length that comes later is found by its end instead.
            IndirectObjectResolver = number => objects.GetValueOrDefault(number),
        };

        var damaged = 0;
        // Where the last tokens began: an object starts two before its "obj".
        long first = 0, second = 0;
        while (true)
        {
            var start = parser.Position;
            try
            {
                var token = parser.Lexer.NextToken();
                if (token.Type == PdfTokenType.Eof)
                    break;
                if (token.IsKeyword("obj"))
                {
                    var after = parser.Position;
                    try
                    {
                        parser.Seek(first);
                        var read = parser.ParseIndirectObject();
                        objects[read.ObjectNumber] = read.Value;
                    }
                    catch (PdfParseException)
                    {
                        parser.Seek(after);
                        throw;
                    }
                    if (objects.Count > MaxObjects)
                        throw new FormsDataException("The file has too many objects.");
                }
                else if (token.IsKeyword("trailer") && parser.ParseObject() is PdfDictionary found)
                {
                    trailer = found;
                }
            }
            catch (PdfParseException ex)
            {
                if (++damaged > MaxDamagedObjects)
                    throw new FormsDataException("The file is damaged and cannot be read.", ex);
                if (parser.Position <= start)
                    parser.Seek(start + 1);
            }
            (first, second) = (second, start);
        }
        return (objects, trailer);
    }

    private static PdfObject Renumber(PdfObject value, Dictionary<int, PdfReference> numbers)
    {
        switch (value)
        {
            case PdfReference reference:
                return numbers.TryGetValue(reference.ObjectNum, out var to) ? to : PdfNull.Instance;
            case PdfArray array:
                return new PdfArray(array.Select(item => Renumber(item, numbers)));
            case PdfDictionary dictionary:
                var copy = new PdfDictionary();
                foreach (var (key, item) in dictionary)
                    if (dictionary is not PdfStream || !ExternalData.Contains(key.Value))
                        copy[key] = Renumber(item, numbers);
                return dictionary is PdfStream stream ? new PdfStream(copy, stream.EncodedData) : copy;
            default:
                return value;
        }
    }

    private static void ReadContents(FormsDataFile file, PdfDictionary fdf)
    {
        var encoding = EncodingNamed(fdf.GetNameOrNull("Encoding"));
        file.PdfName = FileName(file, fdf.GetOptional("F"));
        if (Array(file, fdf, "ID") is { Count: > 0 } id)
            file.PdfId = (file.Objects.Resolve(id[0]) as PdfString)?.Bytes;
        if (Array(file, fdf, "Fields") is { } fields)
            ReadFields(file, fields, "", encoding, 0);
        if (Array(file, fdf, "Annots") is { } annotations)
            ReadAnnotations(file, annotations);

        if (fdf.ContainsKey("JavaScript"))
            file.AddNote("The file contains scripts. Excise did not run them.");
        if (fdf.ContainsKey("Pages"))
            file.AddNote("The file asks for new pages to be made from templates. Excise did not add them.");
        if (fdf.ContainsKey("Differences"))
            file.AddNote("The file contains other changes to the PDF, which Excise did not apply.");
        if (fdf.ContainsKey("EmbeddedFDFs"))
            file.AddNote("The file contains further data files, which Excise did not read.");
    }

    /// <summary>A file specification (§7.11): a string, or a dictionary with the name in <c>/UF</c> or <c>/F</c>.</summary>
    private static string? FileName(FormsDataFile file, PdfObject? value) => value == null ? null : file.Objects.Resolve(value) switch
    {
        PdfString text => text.Value,
        PdfDictionary specification => ((specification.GetOptional("UF") ?? specification.GetOptional("F")) is { } name
            ? file.Objects.Resolve(name) as PdfString
            : null)?.Value,
        _ => null,
    };

    private static void ReadFields(FormsDataFile file, PdfArray fields, string parent, Encoding? encoding, int depth)
    {
        if (depth > FormsDataFile.MaxDepth)
            throw new FormsDataException("The form fields in the file are nested too deeply.");
        foreach (var item in fields)
        {
            if (file.Objects.Resolve(item) is not PdfDictionary field)
                continue;
            var own = Text(file, field.GetOptional("T"), encoding);
            var name = own is null or "" ? parent : parent.Length == 0 ? own : $"{parent}.{own}";
            var value = field.GetOptional("V") is { } v ? file.Objects.Resolve(v) : PdfNull.Instance;
            if (name.Length > 0 && value is not PdfNull)
            {
                var values = value is PdfArray several
                    ? several.Select(one => Text(file, one, encoding)).OfType<string>().ToList()
                    : Text(file, value, encoding) is { } one ? [one] : [];
                file.AddField(new FormsDataField(name, values, value is PdfName));
            }
            if (Array(file, field, "Kids") is { } kids)
                ReadFields(file, kids, name, encoding, depth + 1);
        }
    }

    private static string? Text(FormsDataFile file, PdfObject? value, Encoding? encoding)
    {
        switch (value == null ? null : file.Objects.Resolve(value))
        {
            case PdfName name:
                return name.Text;
            case PdfStream stream:
                return AppearanceImport.TryDecode(stream) ? Decoded(new PdfString(stream.DecodedData), encoding) : null;
            case PdfString text:
                return Decoded(text, encoding);
            default:
                return null;
        }
    }

    /// <summary><c>/Encoding</c> applies to a string that does not begin with a Unicode mark (Table 246).</summary>
    private static string Decoded(PdfString text, Encoding? encoding) =>
        encoding == null || text.Bytes is [0xFE, 0xFF, ..] or [0xEF, 0xBB, 0xBF, ..] ? text.Value : encoding.GetString(text.Bytes);

    private static Encoding? EncodingNamed(string? name)
    {
        var page = name?.ToUpperInvariant().Replace('_', '-') switch
        {
            "SHIFT-JIS" => 932,
            "GBK" => 936,
            "UHC" => 949,
            "BIG-5" or "BIGFIVE" => 950,
            "UTF-8" => 65001,
            "UTF-16" => 1201,
            _ => 0,
        };
        return page switch
        {
            0 => null,
            65001 => Encoding.UTF8,
            1201 => Encoding.BigEndianUnicode,
            _ => CodePagesEncodingProvider.Instance.GetEncoding(page),
        };
    }

    private static void ReadAnnotations(FormsDataFile file, PdfArray annotations)
    {
        var read = annotations.Select(file.Objects.Resolve).OfType<PdfDictionary>()
            .Distinct<PdfDictionary>(ReferenceEqualityComparer.Instance).ToList();
        var cards = new Dictionary<PdfDictionary, PdfRectangle>(ReferenceEqualityComparer.Instance);
        foreach (var popup in read.Where(a => a.GetNameOrNull("Subtype") == "Popup"))
            if (Dictionary(file, popup, "Parent") is { } parent && Rectangle(file, popup) is { } rect)
                cards.TryAdd(parent, rect);

        foreach (var annotation in read)
        {
            if (annotation.GetNameOrNull("Subtype") == "Popup")
                continue;
            // Table 172 has a name here in an FDF file. Files with a reference exist too.
            if (Dictionary(file, annotation, "IRT") is { } parent)
            {
                if (parent.GetStringOrNull("NM") is null or "")
                    parent["NM"] = PdfString.FromUnicode(CommentNames.New());
                annotation["IRT"] = parent["NM"];
            }
            var card = cards.TryGetValue(annotation, out var rect) ? rect
                : Dictionary(file, annotation, "Popup") is { } popup ? Rectangle(file, popup) : null;
            file.AddAnnotation(new FormsDataAnnotation(annotation.GetInt("Page", -1), annotation) { Card = card });
        }
    }

    private static PdfRectangle? Rectangle(FormsDataFile file, PdfDictionary dictionary) =>
        Array(file, dictionary, "Rect") is { Count: 4 } sides
            ? new PdfRectangle(
                sides.NumberAt(0, file.Objects), sides.NumberAt(1, file.Objects),
                sides.NumberAt(2, file.Objects), sides.NumberAt(3, file.Objects)).Normalize()
            : null;

    private static PdfDictionary? Dictionary(FormsDataFile file, PdfDictionary from, string key) =>
        from.GetOptional(key) is { } value ? file.Objects.Resolve(value) as PdfDictionary : null;

    private static PdfArray? Array(FormsDataFile file, PdfDictionary from, string key) =>
        from.GetOptional(key) is { } value ? file.Objects.Resolve(value) as PdfArray : null;

    internal static byte[] Write(FormsDataFile file)
    {
        var fdf = new PdfDictionary();
        if (file.PdfName is { } name)
            fdf["F"] = PdfString.FromUnicode(name);
        if (file.PdfId is { Length: > 0 } id)
            fdf["ID"] = new PdfArray(new PdfString(id, isHex: true), new PdfString(id, isHex: true));
        if (file.Fields.Count > 0)
            fdf["Fields"] = FieldTree(file.Fields);
        if (file.Annotations.Count > 0)
            fdf["Annots"] = AnnotationList(file);

        var catalog = file.Objects.AddIndirectObject(new PdfDictionary { ["FDF"] = fdf });
        using var output = new MemoryStream();
        // The second line marks the file as binary (§12.7.8.2.2).
        output.Write("%FDF-1.2\n%"u8);
        output.Write([0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);

        var written = new HashSet<int> { catalog.ObjectNum };
        var waiting = new Queue<int>([catalog.ObjectNum]);
        while (waiting.TryDequeue(out var number))
        {
            var value = file.Objects.Resolve(new PdfReference(number, 0));
            var text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n");
            if (value is PdfStream stream)
            {
                stream.SetInt("Length", stream.EncodedData.Length);
                PdfObjectWriter.SerializeStreamDictionary(stream, text);
                text.Append("\nstream\n");
                output.Write(Encoding.Latin1.GetBytes(text.ToString()));
                output.Write(stream.EncodedData);
                text.Clear().Append("\nendstream");
            }
            else
            {
                PdfObjectWriter.SerializeObject(value, text);
            }
            text.Append("\nendobj\n");
            output.Write(Encoding.Latin1.GetBytes(text.ToString()));
            foreach (var next in References(value))
                if (written.Add(next))
                    waiting.Enqueue(next);
        }

        output.Write(Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"trailer\n<< /Root {catalog.ObjectNum} 0 R >>\n%%EOF\n")));
        return output.ToArray();
    }

    /// <summary>The numbers of the objects <paramref name="value"/> refers to itself.</summary>
    internal static IEnumerable<int> References(PdfObject value)
    {
        var left = new Stack<PdfObject>([value]);
        while (left.TryPop(out var next))
        {
            if (next is PdfReference reference)
                yield return reference.ObjectNum;
            else if (next is PdfArray array)
                foreach (var item in array)
                    left.Push(item);
            else if (next is PdfDictionary dictionary)
                foreach (var item in dictionary.Values)
                    left.Push(item);
        }
    }

    private static PdfArray FieldTree(IReadOnlyList<FormsDataField> fields)
    {
        var top = new PdfArray();
        var nodes = new Dictionary<string, PdfDictionary>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var node = Node(field.FullName);
            PdfObject One(string value) => field.IsName ? PdfName.FromText(value) : PdfString.FromUnicode(value);
            node["V"] = field.Values.Count switch
            {
                0 => PdfString.FromUnicode(""),
                1 => One(field.Values[0]),
                _ => new PdfArray(field.Values.Select(One)),
            };
        }
        return top;

        PdfDictionary Node(string fullName)
        {
            if (nodes.TryGetValue(fullName, out var known))
                return known;
            var dot = fullName.LastIndexOf('.');
            var node = new PdfDictionary { ["T"] = PdfString.FromUnicode(fullName[(dot + 1)..]) };
            var siblings = top;
            if (dot > 0)
            {
                var parent = Node(fullName[..dot]);
                siblings = parent.GetOptional("Kids") as PdfArray ?? new PdfArray();
                parent["Kids"] = siblings;
            }
            siblings.Add(node);
            return nodes[fullName] = node;
        }
    }

    private static PdfArray AnnotationList(FormsDataFile file)
    {
        var list = new PdfArray();
        foreach (var annotation in file.Annotations)
        {
            var dictionary = annotation.Dictionary;
            dictionary.SetInt("Page", annotation.PageIndex);
            var reference = file.Objects.AddIndirectObject(dictionary);
            list.Add(reference);
            if (annotation.Card is not { } card)
                continue;
            var popup = new PdfDictionary
            {
                ["Type"] = new PdfName("Annot"),
                ["Subtype"] = new PdfName("Popup"),
                ["Rect"] = PdfArray.FromRectangle(card.Left, card.Bottom, card.Right, card.Top),
                ["Parent"] = reference,
            };
            popup.SetInt("Page", annotation.PageIndex);
            var popupReference = file.Objects.AddIndirectObject(popup);
            dictionary["Popup"] = popupReference;
            list.Add(popupReference);
        }
        return list;
    }
}
