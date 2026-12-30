using System.Xml.Linq;

namespace Excise.Core.Document;

/// <summary>Reads and removes the properties of an XMP packet by their namespace.</summary>
internal static class XmpProperties
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace PdfAExtension = "http://www.aiim.org/pdfa/ns/extension/";
    private static readonly XNamespace PdfASchema = "http://www.aiim.org/pdfa/ns/schema#";

    /// <summary>What a file says about its PDF/A level is in this namespace.</summary>
    internal static readonly XNamespace PdfAId = "http://www.aiim.org/pdfa/ns/id/";

    internal static IEnumerable<XElement> Descriptions(XDocument packet) =>
        packet.Descendants(Rdf + "RDF").Elements(Rdf + "Description");

    /// <summary>XMP writes a property as an element or as an attribute.</summary>
    internal static IEnumerable<(XName Name, string Value, XObject Node)> Properties(XElement description) =>
        description.Elements().Select(e => (e.Name, e.Value, (XObject)e))
            .Concat(description.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value, (XObject)a)));

    internal static string? Value(XDocument packet, XName name) =>
        Descriptions(packet).SelectMany(Properties).Where(p => p.Name == name).Select(p => p.Value.Trim()).FirstOrDefault();

    /// <summary>Takes out the namespace's properties, and the description of them that PDF/A asks for.</summary>
    internal static bool Remove(XDocument packet, XNamespace properties)
    {
        var found = false;
        foreach (var description in Descriptions(packet).ToList())
        {
            var own = Properties(description).Where(p => p.Name.Namespace == properties).Select(p => p.Node).ToList();
            if (own.Count == 0)
                continue;
            found = true;
            foreach (var node in own)
            {
                if (node is XElement element) element.Remove(); else ((XAttribute)node).Remove();
            }
            if (Properties(description).All(p => p.Name == Rdf + "about"))
                description.Remove();
        }

        foreach (var schemas in packet.Descendants(PdfAExtension + "schemas").ToList())
        {
            var entries = schemas.Descendants(Rdf + "li").Where(li => li.DescendantsAndSelf().Any(e =>
                (string?)e.Attribute(PdfASchema + "namespaceURI") == properties.NamespaceName
                || (e.Name == PdfASchema + "namespaceURI" && e.Value.Trim() == properties.NamespaceName))).ToList();
            if (entries.Count == 0)
                continue;
            found = true;
            entries.Remove();
            if (schemas.Descendants(Rdf + "li").Any())
                continue;
            var description = schemas.Parent!;
            schemas.Remove();
            if (Properties(description).All(p => p.Name == Rdf + "about") && description.Parent != null)
                description.Remove();
        }
        return found;
    }
}
