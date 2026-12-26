using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Excise.Core.Document;

/// <summary>
/// Keeps an XMP packet's description in step with the Info dictionary (#2501): dc:title,
/// dc:creator, dc:description, pdf:Keywords and xmp:ModifyDate, which ISO 32000-2 §14.3.2
/// pairs with /Title, /Author, /Subject, /Keywords and /ModDate. Readers that prefer XMP
/// otherwise show the old values after an edit. A property may be written as an element or as
/// an attribute of <c>rdf:Description</c>; both are updated in place, an empty value removes
/// the property, and a missing one is added to the first <c>rdf:Description</c>.
/// </summary>
internal static class XmpDescription
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Pdf = "http://ns.adobe.com/pdf/1.3/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace XmlNs = XNamespace.Xml;

    private enum Shape { LangAlt, Seq, Simple }

    /// <summary>
    /// <paramref name="packet"/> with the five properties set; null when the packet is not XML
    /// excise can read, or has no <c>rdf:RDF</c>, so the caller leaves it as it was.
    /// </summary>
    public static byte[]? Update(
        byte[] packet, string title, string author, string subject, string keywords, DateTimeOffset modified)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (Load(packet) is not { } document || document.Descendants(Rdf + "RDF").FirstOrDefault() is not { } rdf)
            return null;

        Set(rdf, Dc + "title", Shape.LangAlt, title);
        Set(rdf, Dc + "creator", Shape.Seq, author);
        Set(rdf, Dc + "description", Shape.LangAlt, subject);
        Set(rdf, Pdf + "Keywords", Shape.Simple, keywords);
        var date = modified.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        Set(rdf, Xmp + "ModifyDate", Shape.Simple, date);
        // XMP part 1 §8.4: MetadataDate changes whenever the metadata does; only an existing one.
        if (Find(rdf, Xmp + "MetadataDate"))
            Set(rdf, Xmp + "MetadataDate", Shape.Simple, date);
        return Save(document);
    }

    /// <summary>The packet as XML, reading nothing outside it; null when it is not XML.</summary>
    internal static XDocument? Load(byte[] packet)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(packet), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreWhitespace = false,
            });
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    internal static byte[] Save(XDocument document)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            OmitXmlDeclaration = document.Declaration == null,
            Indent = false,
        };
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, settings))
            document.Save(writer);
        return output.ToArray();
    }

    private static bool Find(XElement rdf, XName name) =>
        rdf.Elements(Rdf + "Description").Any(d => d.Attribute(name) != null || d.Element(name) != null);

    private static void Set(XElement rdf, XName name, Shape shape, string value)
    {
        var descriptions = rdf.Elements(Rdf + "Description").ToList();
        var found = false;
        foreach (var description in descriptions)
        {
            if (description.Attribute(name) is { } attribute)
            {
                found = true;
                if (value.Length == 0 || shape != Shape.Simple)
                    attribute.Remove();
                else
                    attribute.Value = value;
                if (value.Length > 0 && shape != Shape.Simple)
                    description.Add(Build(name, shape, value));
            }
            foreach (var element in description.Elements(name).ToList())
            {
                found = true;
                if (value.Length == 0)
                    element.Remove();
                else
                    element.ReplaceWith(Build(name, shape, value));
            }
        }

        if (found || value.Length == 0)
            return;

        var target = descriptions.FirstOrDefault();
        if (target == null)
        {
            target = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", string.Empty));
            rdf.Add(target);
        }
        DeclarePrefix(target, name.Namespace);
        target.Add(Build(name, shape, value));
    }

    // A property added where its namespace has no prefix in scope would get a generated one
    // (p1:Keywords); declare the conventional prefix instead when it is free.
    private static void DeclarePrefix(XElement element, XNamespace ns)
    {
        if (element.GetPrefixOfNamespace(ns) != null)
            return;
        var prefix = ns == Dc ? "dc" : ns == Pdf ? "pdf" : "xmp";
        if (element.GetNamespaceOfPrefix(prefix) == null)
            element.Add(new XAttribute(XNamespace.Xmlns + prefix, ns.NamespaceName));
    }

    private static XElement Build(XName name, Shape shape, string value) => shape switch
    {
        Shape.LangAlt => new XElement(name,
            new XElement(Rdf + "Alt",
                new XElement(Rdf + "li", new XAttribute(XmlNs + "lang", "x-default"), value))),
        Shape.Seq => new XElement(name,
            new XElement(Rdf + "Seq", new XElement(Rdf + "li", value))),
        _ => new XElement(name, value),
    };
}
