using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Interchange;

/// <summary>Reads and writes XFDF, the XML form of FDF (ISO 19444-1).</summary>
internal static class XfdfFormat
{
    private static readonly XNamespace Ns = "http://ns.adobe.com/xfdf/";

    /// <summary>The element of each kind of comment, and its <c>/Subtype</c>.</summary>
    private static readonly Dictionary<string, string> Subtypes = new(StringComparer.Ordinal)
    {
        ["text"] = "Text", ["freetext"] = "FreeText", ["line"] = "Line", ["square"] = "Square", ["circle"] = "Circle",
        ["polygon"] = "Polygon", ["polyline"] = "PolyLine", ["highlight"] = "Highlight", ["underline"] = "Underline",
        ["squiggly"] = "Squiggly", ["strikeout"] = "StrikeOut", ["stamp"] = "Stamp", ["caret"] = "Caret", ["ink"] = "Ink",
        ["fileattachment"] = "FileAttachment", ["sound"] = "Sound", ["link"] = "Link", ["redact"] = "Redact",
    };

    /// <summary>The names of the annotation flags, from bit 1 (Table 167).</summary>
    private static readonly string[] Flags =
        ["invisible", "hidden", "print", "nozoom", "norotate", "noview", "readonly", "locked", "togglenoview", "lockedcontents"];

    private static readonly (string Style, string Name)[] BorderStyles =
        [("S", "solid"), ("D", "dash"), ("B", "bevelled"), ("I", "inset"), ("U", "underline")];

    /// <summary>Attributes that are a text string in the annotation.</summary>
    private static readonly (string Attribute, string Key)[] TextAttributes =
    [
        ("name", "NM"), ("title", "T"), ("subject", "Subj"), ("date", "M"), ("creationdate", "CreationDate"),
        ("state", "State"), ("statemodel", "StateModel"),
    ];

    private static readonly (string Attribute, string Key)[] NumberAttributes =
        [("opacity", "CA"), ("leaderLength", "LL"), ("leaderExtend", "LLE"), ("leaderOffset", "LLO")];

    /// <summary>Attributes that are a list of numbers, with how many there must be; 0 for any even number.</summary>
    private static readonly (string Attribute, string Key, int Count)[] NumberListAttributes =
        [("rect", "Rect", 4), ("fringe", "RD", 4), ("coords", "QuadPoints", 0), ("callout", "CL", 0)];

    internal static void Read(byte[] data, FormsDataFile file)
    {
        XElement root;
        try
        {
            using var reader = OpenXml(data);
            root = Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FormsDataException(Messages.TheFileIsNotAnFDF, ex);
        }
        if (root.Name.LocalName != "xfdf")
            throw new FormsDataException(Messages.TheFileIsNotAnFDFOrXFDF);

        file.PdfName = Attribute(Child(root, "f"), "href");
        if (Attribute(Child(root, "ids"), "original") is { } id)
            file.PdfId = FromHex(id);
        foreach (var fields in Children(root, "fields"))
            ReadFields(file, fields, "", 0);
        foreach (var annotations in Children(root, "annots"))
            foreach (var element in annotations.Elements())
                if (Subtypes.TryGetValue(element.Name.LocalName, out var subtype))
                    ReadAnnotation(file, element, subtype);
    }

    /// <summary>For a whole file: no document type, so no entities, and nothing fetched.</summary>
    private static readonly XmlReaderSettings FileXml = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = FormsDataFile.MaxBytes,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    /// <summary>The same for the formatted text of one comment.</summary>
    private static readonly XmlReaderSettings RichTextXml = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 1024 * 1024,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    /// <summary>A reader for the XML of a file, or of an appearance in one.</summary>
    internal static XmlReader OpenXml(byte[] data) => XmlReader.Create(new MemoryStream(data), FileXml);

    /// <summary>Loads the document with its blanks, which are part of a value, and refuses one nested too deeply.</summary>
    internal static XElement Load(XmlReader reader)
    {
        reader.MoveToContent();
        XElement? root = null;
        var open = new Stack<XElement>();
        do
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    // Fields nest inside three other elements at most; rich text a little more.
                    if (open.Count > FormsDataFile.MaxDepth + 8)
                        throw new FormsDataException(Messages.TheFileIsNestedTooDeeply);
                    var element = new XElement(XName.Get(reader.LocalName, reader.NamespaceURI));
                    var isEmpty = reader.IsEmptyElement;
                    while (reader.MoveToNextAttribute())
                        if (reader.NamespaceURI != XNamespace.Xmlns.NamespaceName)
                            element.SetAttributeValue(XName.Get(reader.LocalName, reader.NamespaceURI), reader.Value);
                    if (open.TryPeek(out var parent))
                        parent.Add(element);
                    root ??= element;
                    if (!isEmpty)
                        open.Push(element);
                    break;
                case XmlNodeType.EndElement:
                    open.Pop();
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    if (open.TryPeek(out var holder))
                        holder.Add(new XText(reader.Value));
                    break;
            }
        }
        while (reader.Read());
        return root ?? throw new XmlException(Messages.NoRootElement);
    }

    private static void ReadFields(FormsDataFile file, XElement parent, string parentName, int depth)
    {
        if (depth > FormsDataFile.MaxDepth)
            throw new FormsDataException(Messages.TheFormFieldsInTheFile);
        foreach (var field in Children(parent, "field"))
        {
            var own = Attribute(field, "name");
            var name = own is null or "" ? parentName : parentName.Length == 0 ? own : $"{parentName}.{own}";
            var values = Children(field, "value").Select(v => v.Value).ToList();
            if (values.Count == 0 && Child(field, "value-richtext") is { } rich)
                values.Add(string.Join('\n', rich.Descendants().Where(e => e.Name.LocalName == "p").Select(p => p.Value)
                    is var paragraphs && paragraphs.Any() ? paragraphs : [rich.Value]));
            if (name.Length > 0 && values.Count > 0)
                file.AddField(new FormsDataField(name, values));
            ReadFields(file, field, name, depth + 1);
        }
    }

    private static void ReadAnnotation(FormsDataFile file, XElement element, string subtype)
    {
        var annotation = new PdfDictionary { ["Type"] = new PdfName("Annot"), ["Subtype"] = new PdfName(subtype) };
        foreach (var (attribute, key) in TextAttributes)
            if (Attribute(element, attribute) is { } text)
                annotation[key] = new PdfString(text);
        foreach (var (attribute, key) in NumberAttributes)
            if (Number(Attribute(element, attribute)) is { } number)
                annotation.SetNumber(key, number);
        foreach (var (attribute, key, count) in NumberListAttributes)
            if (Numbers(Attribute(element, attribute)) is { } numbers && (count == 0 ? numbers.Length % 2 == 0 : numbers.Length == count))
                annotation[key] = Array(numbers);
        foreach (var (attribute, key) in new[] { ("color", "C"), ("interior-color", "IC") })
            if (Colour(Attribute(element, attribute)) is { } colour)
                annotation[key] = Array(colour);

        if (Attribute(element, "flags") is { } flags)
            annotation.SetInt("F", flags.Split(',', StringSplitOptions.TrimEntries)
                .Select(flag => System.Array.IndexOf(Flags, flag.ToLowerInvariant())).Where(bit => bit >= 0)
                .Aggregate(0, (all, bit) => all | 1 << bit));
        if (Attribute(element, "inreplyto") is { Length: > 0 } answered)
        {
            annotation["IRT"] = new PdfString(answered);
            annotation.SetName("RT", Attribute(element, "replyType") == "group" ? "Group" : "R");
        }
        if ((Attribute(element, "intent") ?? Attribute(element, "IT")) is { Length: > 0 } intent)
            annotation["IT"] = PdfName.FromText(intent);
        if (Attribute(element, "icon") is { Length: > 0 } icon)
            annotation["Name"] = PdfName.FromText(icon);
        ReadBorder(element, annotation);
        ReadLine(element, annotation);

        annotation.SetInt("Q", Attribute(element, "justification") switch { "centered" => 1, "right" => 2, _ => 0 });
        if (Attribute(element, "symbol") == "paragraph")
            annotation.SetName("Sy", "P");
        // An attribute in some programs' files.
        if (Numbers(Child(element, "vertices")?.Value ?? Attribute(element, "vertices")) is { } vertices && vertices.Length % 2 == 0)
            annotation["Vertices"] = Array(vertices);
        if (Child(element, "inklist") is { } ink)
            annotation["InkList"] = new PdfArray(Children(ink, "gesture").Select(g => Numbers(g.Value))
                .OfType<double[]>().Where(g => g.Length >= 2 && g.Length % 2 == 0).Select(g => (PdfObject)Array(g)));

        foreach (var (child, key) in new[] { ("contents", "Contents"), ("defaultappearance", "DA"), ("defaultstyle", "DS") })
            if (Child(element, child) is { } text)
                annotation[key] = new PdfString(text.Value);
        if (Child(element, "contents-richtext")?.Elements().FirstOrDefault() is { } body)
        {
            annotation["RC"] = new PdfString("<?xml version=\"1.0\"?>" + body.ToString(SaveOptions.DisableFormatting));
            if (!annotation.ContainsKey("Contents"))
                annotation["Contents"] = new PdfString(string.Join('\r', body.Descendants()
                    .Where(e => e.Name.LocalName == "p").Select(p => p.Value) is var paragraphs && paragraphs.Any() ? paragraphs : [body.Value]));
        }
        if (subtype == "Stamp" && Child(element, "appearance") is { } appearance
            && XfdfAppearance.Read(appearance.Value, file.Objects) is { } look)
            annotation["AP"] = look;

        var card = Numbers(Attribute(Child(element, "popup"), "rect")) is { Length: 4 } sides
            ? new PdfRectangle(sides[0], sides[1], sides[2], sides[3]).Normalize()
            : (PdfRectangle?)null;
        file.AddAnnotation(new FormsDataAnnotation(
            int.TryParse(Attribute(element, "page"), NumberStyles.None, CultureInfo.InvariantCulture, out var page) ? page : -1,
            annotation) { Card = card });
    }

    private static void ReadBorder(XElement element, PdfDictionary annotation)
    {
        var style = Attribute(element, "style");
        var border = new PdfDictionary();
        if (Number(Attribute(element, "width")) is { } width)
            border.SetNumber("W", width);
        if (BorderStyles.FirstOrDefault(s => s.Name == style).Style is { } name)
            border.SetName("S", name);
        if (Numbers(Attribute(element, "dashes")) is { } dashes)
            border["D"] = Array(dashes);
        if (border.Count > 0)
            annotation["BS"] = border;
        if (style != "cloudy")
            return;
        var effect = new PdfDictionary { ["S"] = new PdfName("C") };
        effect.SetNumber("I", Number(Attribute(element, "intensity")) ?? 1);
        annotation["BE"] = effect;
    }

    private static void ReadLine(XElement element, PdfDictionary annotation)
    {
        if (Numbers(Attribute(element, "start")) is { Length: 2 } start && Numbers(Attribute(element, "end")) is { Length: 2 } end)
            annotation["L"] = Array([.. start, .. end]);
        var (head, tail) = (Attribute(element, "head"), Attribute(element, "tail"));
        if (annotation.GetDirectNameOrNull("Subtype") == "FreeText")
        {
            if (head != null)
                annotation["LE"] = PdfName.FromText(head);
        }
        else if (head != null || tail != null)
        {
            annotation["LE"] = new PdfArray(PdfName.FromText(head ?? "None"), PdfName.FromText(tail ?? "None"));
        }
        if (Attribute(element, "caption") is not { } caption)
            return;
        annotation.SetBool("Cap", caption == "yes");
        if (Attribute(element, "caption-style") is { } place)
            annotation["CP"] = PdfName.FromText(place);
        if (Number(Attribute(element, "caption-offset-h")) is { } h && Number(Attribute(element, "caption-offset-v")) is { } v)
            annotation["CO"] = Array([h, v]);
    }

    internal static byte[] Write(FormsDataFile file)
    {
        var root = new XElement(Ns + "xfdf", new XAttribute(XNamespace.Xml + "space", "preserve"));
        if (file.PdfName is { } name)
            root.Add(new XElement(Ns + "f", new XAttribute("href", Clean(name))));
        if (file.PdfId is { Length: > 0 } id)
            root.Add(new XElement(Ns + "ids", new XAttribute("original", Convert.ToHexString(id)), new XAttribute("modified", Convert.ToHexString(id))));
        if (file.Fields.Count > 0)
            root.Add(FieldTree(file.Fields));
        if (file.Annotations.Count > 0)
            root.Add(new XElement(Ns + "annots", file.Annotations.Select(a => AnnotationElement(file.Objects, a))));

        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            // PDF text ends a line with a carriage return, which an XML reader would turn into a line feed.
            NewLineHandling = NewLineHandling.Entitize,
        }))
            root.Save(writer);
        return output.ToArray();
    }

    private static XElement FieldTree(IReadOnlyList<FormsDataField> fields)
    {
        var top = new XElement(Ns + "fields");
        var nodes = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var field in fields)
            Node(field.FullName).AddFirst(
                (field.Values.Count == 0 ? [""] : field.Values).Select(value => new XElement(Ns + "value", Clean(value))));
        return top;

        XElement Node(string fullName)
        {
            if (nodes.TryGetValue(fullName, out var known))
                return known;
            var dot = fullName.LastIndexOf('.');
            var node = new XElement(Ns + "field", new XAttribute("name", Clean(fullName[(dot + 1)..])));
            (dot > 0 ? Node(fullName[..dot]) : top).Add(node);
            return nodes[fullName] = node;
        }
    }

    private static XElement AnnotationElement(PdfDocument objects, FormsDataAnnotation annotation)
    {
        var from = annotation.Dictionary;
        PdfObject? Entry(PdfDictionary dictionary, string key) => dictionary.GetOptional(key) is { } value ? objects.Resolve(value) : null;
        string? Text(string key) => (Entry(from, key) as PdfString)?.Value;
        string? Name(string key) => (Entry(from, key) as PdfName)?.Text;
        double[]? List(PdfDictionary dictionary, string key) => Entry(dictionary, key) is PdfArray { Count: > 0 } array ? Values(array) : null;
        double[] Values(PdfArray array) => Enumerable.Range(0, array.Count).Select(i => array.NumberAt(i, objects)).ToArray();

        var subtype = Name("Subtype");
        var element = new XElement(Ns + Subtypes.First(s => s.Value == subtype).Key, new XAttribute("page", annotation.PageIndex));
        void Set(string attribute, string? value)
        {
            if (value != null)
                element.SetAttributeValue(attribute, Clean(value));
        }
        void Add(string child, string? value)
        {
            if (value != null)
                element.Add(new XElement(Ns + child, Clean(value)));
        }

        foreach (var (attribute, key) in TextAttributes)
            Set(attribute, Text(key));
        foreach (var (attribute, key) in NumberAttributes)
            if (from.ContainsKey(key))
                Set(attribute, Format(from.ResolveNumber(objects, key, 0)));
        foreach (var (attribute, key, _) in NumberListAttributes)
            if (List(from, key) is { } numbers)
                Set(attribute, Format(numbers));
        foreach (var (attribute, key) in new[] { ("color", "C"), ("interior-color", "IC") })
            if (List(from, key) is { } colour)
                Set(attribute, Hex(colour));
        var flags = from.ResolveInt(objects, "F", 0);
        if (flags != 0)
            Set("flags", string.Join(',', Flags.Where((_, bit) => (flags & 1 << bit) != 0)));
        if (Text("IRT") is { } answered)
        {
            Set("inreplyto", answered);
            if (Name("RT") == "Group")
                Set("replyType", "group");
        }
        Set("intent", Name("IT"));
        Set("icon", Name("Name"));

        var border = Entry(from, "BS") as PdfDictionary;
        var width = border?.ResolveNumber(objects, "W", 1) ?? (List(from, "Border") is { Length: >= 3 } old ? old[2] : null);
        if (width is { } points)
            Set("width", Format(points));
        if (Entry(from, "BE") is PdfDictionary effect && effect.ResolveName(objects, "S") == "C")
        {
            Set("style", "cloudy");
            Set("intensity", Format(effect.ResolveNumber(objects, "I", 0)));
        }
        else if (border != null)
        {
            Set("style", BorderStyles.FirstOrDefault(s => s.Style == border.ResolveName(objects, "S")).Name ?? "solid");
            if (border.ResolveName(objects, "S") == "D")
                Set("dashes", Format(List(border, "D") ?? [3]));
        }

        if (List(from, "L") is { Length: 4 } line)
        {
            Set("start", Format(line[..2]));
            Set("end", Format(line[2..]));
        }
        if (Entry(from, "LE") is PdfArray { Count: 2 } ends)
        {
            Set("head", (objects.Resolve(ends[0]) as PdfName)?.Text);
            Set("tail", (objects.Resolve(ends[1]) as PdfName)?.Text);
        }
        else
        {
            Set("head", Name("LE"));
        }
        if (from.ResolveBool(objects, "Cap"))
        {
            Set("caption", "yes");
            Set("caption-style", Name("CP"));
            if (List(from, "CO") is { Length: 2 } offset)
            {
                Set("caption-offset-h", Format(offset[0]));
                Set("caption-offset-v", Format(offset[1]));
            }
        }
        if (subtype == "FreeText")
            Set("justification", from.ResolveInt(objects, "Q", 0) switch { 1 => "centered", 2 => "right", _ => "left" });
        if (Name("Sy") == "P")
            Set("symbol", "paragraph");

        if (Rich(Text("RC")) is { } rich)
            element.Add(new XElement(Ns + "contents-richtext", rich));
        Add("contents", Text("Contents"));
        Add("defaultappearance", Text("DA"));
        Add("defaultstyle", Text("DS"));
        if (List(from, "Vertices") is { } vertices)
            Add("vertices", Pairs(vertices));
        if (Entry(from, "InkList") is PdfArray strokes)
            element.Add(new XElement(Ns + "inklist", strokes.Select(objects.Resolve).OfType<PdfArray>()
                .Select(stroke => new XElement(Ns + "gesture", Pairs(Values(stroke))))));
        if (subtype == "Stamp" && Entry(from, "AP") is PdfDictionary look)
            Add("appearance", XfdfAppearance.Write(look, objects));
        if (annotation.Card is { } card)
            element.Add(new XElement(Ns + "popup", new XAttribute("page", annotation.PageIndex),
                new XAttribute("rect", Format([card.Left, card.Bottom, card.Right, card.Top])), new XAttribute("open", "no")));
        return element;
    }

    /// <summary>The comment's rich text (<c>/RC</c>), when it is XML.</summary>
    private static XElement? Rich(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), RichTextXml);
            return Load(reader);
        }
        catch (Exception ex) when (ex is XmlException or FormsDataException)
        {
            return null;
        }
    }

    private static IEnumerable<XElement> Children(XElement parent, string name) => parent.Elements().Where(e => e.Name.LocalName == name);

    private static XElement? Child(XElement parent, string name) => Children(parent, name).FirstOrDefault();

    private static string? Attribute(XElement? element, string name) => element?.Attribute(name)?.Value;

    private static PdfArray Array(double[] values) => new(values.Select(v => (PdfObject)new PdfReal(v)));

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && Math.Abs(value) < 1e7 ? value : null;

    /// <summary>Numbers separated by commas, semicolons or blanks; null when one of them is not a number.</summary>
    private static double[]? Numbers(string? text)
    {
        var parts = text?.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(Number).ToList();
        return parts is { Count: > 0 } && parts.TrueForAll(p => p != null) ? parts.Select(p => p!.Value).ToArray() : null;
    }

    private static double[]? Colour(string? text) =>
        text is ['#', _, _, _, _, _, _]
        && int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? [(rgb >> 16 & 255) / 255.0, (rgb >> 8 & 255) / 255.0, (rgb & 255) / 255.0]
            : null;

    /// <summary>XFDF has RGB only; grey and CMYK are converted as in §10.4.2.</summary>
    private static string? Hex(double[] c)
    {
        double[]? rgb = c.Length switch
        {
            1 => [c[0], c[0], c[0]],
            3 => c,
            4 => [1 - Math.Min(1, c[0] + c[3]), 1 - Math.Min(1, c[1] + c[3]), 1 - Math.Min(1, c[2] + c[3])],
            _ => null,
        };
        return rgb == null ? null : "#" + string.Concat(rgb.Select(v =>
            ((int)Math.Round(Math.Clamp(v, 0, 1) * 255)).ToString("X2", CultureInfo.InvariantCulture)));
    }

    private static byte[]? FromHex(string text)
    {
        try { return Convert.FromHexString(text.Trim()); }
        catch (FormatException) { return null; }
    }

    private static string Format(double value) => Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);

    private static string Format(double[] values) => string.Join(',', values.Select(Format));

    private static string Pairs(double[] values) => string.Join(';', values.Chunk(2).Select(Format));

    /// <summary>Without the control characters XML cannot hold.</summary>
    private static string Clean(string text)
    {
        if (text.All(XmlConvert.IsXmlChar))
            return text;
        var clean = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (XmlConvert.IsXmlChar(text[i]))
                clean.Append(text[i]);
            else if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]))
                clean.Append(text[i]).Append(text[++i]);
        }
        return clean.ToString();
    }
}
