using System.Text;
using System.Xml.Linq;
using Excise.Attachments;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Assembly;

/// <summary>
/// Takes out of a combined, extracted or split file's metadata what the first source said about itself and the
/// new file does not live up to (#2756): the PDF/A level, PDF/UA, and "I am an invoice, the data is in
/// factur-x.xml". It only ever removes or lowers a claim.
/// </summary>
internal static class AssembledFileClaims
{
    private static readonly XNamespace PdfUaId = "http://www.aiim.org/pdfua/ns/id/";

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
        var changed = XmpProperties.Remove(packet, PdfUaId);
        changed |= SettlePdfA(packet, target, sources);

        var files = PdfAttachmentGraph.OfDocument(target).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var invoice in XmpProperties.Descriptions(packet).SelectMany(XmpProperties.Properties).Select(p => p.Name.Namespace)
            .Where(n => n.NamespaceName.Contains(InvoiceNamespace, StringComparison.Ordinal)).Distinct().ToList())
        {
            if (XmpProperties.Value(packet, invoice + "DocumentFileName") is not { } name || !files.Contains(name))
                changed |= XmpProperties.Remove(packet, invoice);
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
        if (target.Catalog.ResolveStream(target, "Metadata") is not { } stream
            || (stream.IsFiltered && !stream.TryEnsureDecoded()) || XmpDescription.Load(stream.DecodedData) is not { } packet)
            return;
        var changed = XmpProperties.Remove(packet, PdfUaId);
        if (!(changed | SettlePdfA(packet, target, [target, source])))
            return;
        var saved = XmpDescription.Save(packet);
        stream.ReplaceEncoding(saved, saved, filter: null);
        target.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }

    private static bool MayClaim(string packet) =>
        new[] { "pdfaid", "pdfuaid", InvoiceNamespace }.Any(claim => packet.Contains(claim, StringComparison.Ordinal));

    private static bool SettlePdfA(XDocument packet, PdfDocument target, IReadOnlyList<PdfDocument> sources)
    {
        if (XmpProperties.Value(packet, XmpProperties.PdfAId + "part") is not { } part)
            return false;
        var before = XmpProperties.Value(packet, XmpProperties.PdfAId + "conformance");
        var identities = sources.Select(PdfAIdentityXmp.TryRead).ToList();
        if (identities.Exists(i => i?.Part != part) || !sources.All(s => ColorsStayDefined(target, s)))
            return XmpProperties.Remove(packet, XmpProperties.PdfAId);

        var levels = identities.Select(i => i!.Value.Conformance).Distinct().ToList();
        string? level;
        if (part == "4")
        {
            // F says the file has attachments, so it can go when none are left; E is about 3D content.
            level = levels is ["E"] ? "E" : levels.Contains("F") && PdfAttachmentGraph.OfDocument(target).Count > 0 ? "F" : null;
            if (levels.Count > 1 && levels.Contains("E"))
                return XmpProperties.Remove(packet, XmpProperties.PdfAId);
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
        PdfAOutputIntent.ColorCount(source) is not { } needed || PdfAOutputIntent.ColorCount(target) == needed;

    private static void SetConformance(XDocument packet, string? level)
    {
        foreach (var (_, _, node) in XmpProperties.Descriptions(packet).SelectMany(XmpProperties.Properties).Where(p => p.Name == XmpProperties.PdfAId + "conformance").ToList())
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
}
