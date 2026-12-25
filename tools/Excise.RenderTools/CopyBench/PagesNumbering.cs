using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace Excise.RenderTools.CopyBench;

/// <summary>
/// Gives every list item of a .docx file a list of its own that starts at the number the item shows (#2767).
/// Pages keeps its numbering in list styles and goes on counting across lists that share one, as Word does.
/// Pandoc follows neither, so it would report faults that Pages does not show.
/// </summary>
internal static class PagesNumbering
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static void WriteOut(string docx)
    {
        using var archive = ZipFile.Open(docx, ZipArchiveMode.Update);
        if (archive.GetEntry("word/numbering.xml") is null) return;
        var document = Load(archive, "word/document.xml");
        Save(archive, "word/numbering.xml", WriteOut(document, Load(archive, "word/numbering.xml")));
        Save(archive, "word/document.xml", document);
    }

    /// <summary>Points the items of <paramref name="document"/> at the lists of the numbering it returns.</summary>
    public static XDocument WriteOut(XDocument document, XDocument numbering)
    {
        var templates = numbering.Root!.Elements(W + "abstractNum").ToDictionary(a => Value(a.Attribute(W + "abstractNumId")));
        var styles = templates.Values.Where(a => a.Element(W + "styleLink") is not null)
            .ToDictionary(a => a.Element(W + "styleLink")!.Attribute(W + "val")!.Value);
        var lists = numbering.Root.Elements(W + "num").ToDictionary(n => Value(n.Attribute(W + "numId")));
        var counters = new Dictionary<int, int?[]>();
        var started = new HashSet<(int List, int Level)>();
        var items = new List<XElement>();

        foreach (var properties in document.Descendants(W + "numPr"))
        {
            var level = Value(properties.Element(W + "ilvl")?.Attribute(W + "val"));
            var listId = Value(properties.Element(W + "numId")?.Attribute(W + "val"));
            if (!lists.TryGetValue(listId, out var list)) continue; // 0 means no list
            var templateId = Value(list.Element(W + "abstractNumId")!.Attribute(W + "val"));
            var template = templates[templateId];
            if (template.Element(W + "numStyleLink")?.Attribute(W + "val")?.Value is { } style && styles.TryGetValue(style, out var linked))
                template = linked;
            var changed = list.Elements(W + "lvlOverride").FirstOrDefault(o => Value(o.Attribute(W + "ilvl")) == level);
            var look = changed?.Element(W + "lvl") ?? template.Elements(W + "lvl").FirstOrDefault(l => Value(l.Attribute(W + "ilvl")) == level);
            if (look is null) continue;

            // Lists with the same template count on together, until one says where to start.
            if (!counters.TryGetValue(templateId, out var counts)) counters[templateId] = counts = new int?[9];
            var restart = started.Add((listId, level)) ? changed?.Element(W + "startOverride")?.Attribute(W + "val") : null;
            var start = look.Element(W + "start")?.Attribute(W + "val");
            var number = restart is not null ? Value(restart) : counts[level] + 1 ?? (start is null ? 1 : Value(start));
            counts[level] = number;
            Array.Clear(counts, level + 1, counts.Length - level - 1);

            look = new XElement(look);
            look.Elements(W + "start").Remove();
            look.AddFirst(new XElement(W + "start", new XAttribute(W + "val", number)));
            items.Add(new XElement(W + "abstractNum", new XAttribute(W + "abstractNumId", items.Count + 1), look));
            properties.Element(W + "numId")!.SetAttributeValue(W + "val", items.Count);
        }

        // Pandoc finds the elements by the prefix w.
        return new XDocument(new XElement(W + "numbering", new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName), items, items.Select((_, i) => new XElement(W + "num",
            new XAttribute(W + "numId", i + 1), new XElement(W + "abstractNumId", new XAttribute(W + "val", i + 1))))));
    }

    private static int Value(XAttribute? number) => number is null ? 0 : int.Parse(number.Value, CultureInfo.InvariantCulture);

    private static XDocument Load(ZipArchive archive, string name)
    {
        using var stream = archive.GetEntry(name)!.Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static void Save(ZipArchive archive, string name, XDocument content)
    {
        archive.GetEntry(name)!.Delete();
        using var stream = archive.CreateEntry(name).Open();
        content.Save(stream, SaveOptions.DisableFormatting);
    }
}
