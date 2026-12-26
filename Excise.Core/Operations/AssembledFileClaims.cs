using System.Text;
using System.Xml.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Operations;

/// <summary>
/// Takes out of a combined, extracted or split file's metadata what the first source said about itself and the
/// new file does not live up to (#2756): the PDF/A level, PDF/UA, and "I am an invoice, the data is in
/// factur-x.xml". It only ever removes or lowers a claim.
/// </summary>
internal static class AssembledFileClaims
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace PdfAId = "http://www.aiim.org/pdfa/ns/id/";
    private static readonly XNamespace PdfUaId = "http://www.aiim.org/pdfua/ns/id/";
    private static readonly XNamespace PdfAExtension = "http://www.aiim.org/pdfa/ns/extension/";
    private static readonly XNamespace PdfASchema = "http://www.aiim.org/pdfa/ns/schema#";

    /// <summary>In the namespace of every Factur-X and ZUGFeRD version: urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#.</summary>
    private const string InvoiceNamespace = "CrossIndustryDocument";

    /// <summary>Call this last, when the pages, attachments, metadata and output intents are in <paramref name="target"/>.</summary>
    public static void Settle(PdfDocument target, IReadOnlyList<PdfDocument> sources)
    {
        if (target.Catalog.GetOptional("Metadata") is not { } metadata)
            return;
        var stream = target.Resolve(metadata) as PdfStream;
        var bytes = stream == null || (stream.IsFiltered && !stream.TryEnsureDecoded()) ? null : stream.DecodedData;
        if (bytes == null || XmpDescription.Load(bytes) is not { } packet)
        {
            // No claim can be taken out of it, so it goes, unless it plainly makes none.
            if (bytes == null || MayClaim(Encoding.UTF8.GetString(bytes)))
            {
                target.Catalog.Remove("Metadata");
                target.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
            }
            return;
        }

        // The tags are not copied, and PDF/UA is about them.
        var changed = Remove(packet, PdfUaId);
        changed |= SettlePdfA(packet, target, sources);

        var files = PdfAttachmentGraph.OfDocument(target).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var invoice in Descriptions(packet).SelectMany(Properties).Select(p => p.Name.Namespace)
            .Where(n => n.NamespaceName.Contains(InvoiceNamespace, StringComparison.Ordinal)).Distinct().ToList())
        {
            if (Value(packet, invoice + "DocumentFileName") is not { } name || !files.Contains(name))
                changed |= Remove(packet, invoice);
        }

        if (!changed)
            return;
        var saved = XmpDescription.Save(packet);
        stream!.ReplaceEncoding(saved, saved, filter: null);
        target.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }

    /// <summary>Pages of another file were put into this one, without their tags (#2757).</summary>
    public static void PagesInserted(PdfDocument target, PdfDocument source)
    {
        if (target.Resolve(target.Catalog.GetOptional("Metadata") ?? PdfNull.Instance) is not PdfStream stream
            || (stream.IsFiltered && !stream.TryEnsureDecoded()) || XmpDescription.Load(stream.DecodedData) is not { } packet)
            return;
        var changed = Remove(packet, PdfUaId);
        if (!(changed | SettlePdfA(packet, target, [target, source])))
            return;
        var saved = XmpDescription.Save(packet);
        stream.ReplaceEncoding(saved, saved, filter: null);
        target.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }

    /// <summary>Takes the PDF/A claim out of the document's metadata.</summary>
    internal static void DropPdfA(PdfDocument document)
    {
        if (document.Resolve(document.Catalog.GetOptional("Metadata") ?? PdfNull.Instance) is not PdfStream stream
            || (stream.IsFiltered && !stream.TryEnsureDecoded()) || XmpDescription.Load(stream.DecodedData) is not { } packet)
        {
            document.Catalog.Remove("Metadata");
        }
        else if (Remove(packet, PdfAId))
        {
            var saved = XmpDescription.Save(packet);
            stream.ReplaceEncoding(saved, saved, filter: null);
        }
        document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }

    private static bool MayClaim(string packet) =>
        new[] { "pdfaid", "pdfuaid", InvoiceNamespace }.Any(claim => packet.Contains(claim, StringComparison.Ordinal));

    private static bool SettlePdfA(XDocument packet, PdfDocument target, IReadOnlyList<PdfDocument> sources)
    {
        if (Value(packet, PdfAId + "part") is not { } part)
            return false;
        var before = Value(packet, PdfAId + "conformance");
        var identities = sources.Select(PdfAIdentityXmp.TryRead).ToList();
        if (identities.Exists(i => i?.Part != part) || !sources.All(s => ColorsStayDefined(target, s)))
            return Remove(packet, PdfAId);

        var levels = identities.Select(i => i!.Value.Conformance).Distinct().ToList();
        string? level;
        if (part == "4")
        {
            // F says the file has attachments, so it can go when none are left; E is about 3D content.
            level = levels is ["E"] ? "E" : levels.Contains("F") && PdfAttachmentGraph.OfDocument(target).Count > 0 ? "F" : null;
            if (levels.Count > 1 && levels.Contains("E"))
                return Remove(packet, PdfAId);
        }
        else
        {
            // Level A needs the tags; the next one down asks for all else that A does.
            level = levels.Contains("B") || part == "1" ? "B" : "U";
        }
        if (level == before)
            return false;
        SetConformance(packet, level);
        return true;
    }

    /// <summary>
    /// Whether colours without a colour space of their own, which mean what the file's output intent says, still
    /// have one of the same kind. Only one source's output intents are in the new file.
    /// </summary>
    private static bool ColorsStayDefined(PdfDocument target, PdfDocument source) =>
        OutputColorCount(source) is not { } needed || OutputColorCount(target) == needed;

    internal static int? OutputColorCount(PdfDocument document)
    {
        if (document.Resolve(document.Catalog.GetOptional("OutputIntents") ?? PdfNull.Instance) is not PdfArray intents)
            return null;
        return intents.Select(document.Resolve).OfType<PdfDictionary>()
            .Select(i => document.Resolve(i.GetOptional("DestOutputProfile") ?? PdfNull.Instance)).OfType<PdfStream>()
            .Select(p => (int?)(document.Resolve(p.GetOptional("N") ?? PdfNull.Instance) as PdfInteger)?.Value)
            .FirstOrDefault(n => n != null);
    }

    private static IEnumerable<XElement> Descriptions(XDocument packet) =>
        packet.Descendants(Rdf + "RDF").Elements(Rdf + "Description");

    /// <summary>XMP writes a property as an element or as an attribute.</summary>
    private static IEnumerable<(XName Name, string Value, XObject Node)> Properties(XElement description) =>
        description.Elements().Select(e => (e.Name, e.Value, (XObject)e))
            .Concat(description.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value, (XObject)a)));

    private static string? Value(XDocument packet, XName name) =>
        Descriptions(packet).SelectMany(Properties).Where(p => p.Name == name).Select(p => p.Value.Trim()).FirstOrDefault();

    private static void SetConformance(XDocument packet, string? level)
    {
        foreach (var (_, _, node) in Descriptions(packet).SelectMany(Properties).Where(p => p.Name == PdfAId + "conformance").ToList())
        {
            if (node is XElement element)
            {
                if (level == null) element.Remove(); else element.Value = level;
            }
            else if (node is XAttribute attribute)
            {
                if (level == null) attribute.Remove(); else attribute.Value = level;
            }
        }
    }

    /// <summary>Takes out the namespace's properties, and the description of them that PDF/A asks for.</summary>
    private static bool Remove(XDocument packet, XNamespace properties)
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
