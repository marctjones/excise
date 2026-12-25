using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Xfa;

namespace Excise.Core.Redaction;

public static partial class CarrierTextRecovery
{
    /// <summary>
    /// Every script (#2687): JavaScript of the document, its pages, annotations, fields and bookmarks, and the
    /// scripts of an XFA form. The other findings of the same scanners are left out.
    /// </summary>
    internal static IReadOnlyList<CarrierText> ScanScripts(PdfDocument doc, CancellationToken cancellationToken)
    {
        var index = new InteractiveIndex();
        // A field above its boxes can hold a script no page leads to.
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var field in doc.GetAcroForm()?.Fields ?? [])
            for (var node = field.RawDictionary; node != null && seen.Add(node);
                 node = doc.Resolve(node.GetOptional("Parent") ?? PdfNull.Instance) as PdfDictionary)
                index.Fields.Add((node, node.ObjectNumber ?? 0, field.PageNumber ?? 0, field.FullName));

        var actions = new List<CarrierText>();
        var inActions = new Collector(actions, cancellationToken, prefix: "", depth: 0);
        Guarded(inActions, "scripts", () => ScanActions(doc, inActions, index));
        var form = new List<CarrierText>();
        var inForm = new Collector(form, cancellationToken, prefix: "", depth: 0);
        Guarded(inForm, "XFA scripts", () => ScanXfa(doc, inForm));
        return [.. actions.Where(f => f.Carrier.StartsWith("JavaScript", StringComparison.Ordinal)),
            .. form.Where(f => f.Carrier == XfaScriptCarrier)];
    }

    /// <summary>
    /// The document details a person wrote (<c>/Info</c> and the document's own XMP), without what software fills
    /// in. The XMP of single pictures is not a detail of the document.
    /// </summary>
    internal static IReadOnlyList<CarrierText> ScanDocumentDetails(PdfDocument doc, CancellationToken cancellationToken)
    {
        var found = new List<CarrierText>();
        var collector = new Collector(found, cancellationToken, prefix: "", depth: 0);
        Guarded(collector, "document details", () => ScanInfo(doc, collector));
        Guarded(collector, "XMP", () =>
        {
            if (doc.Resolve(doc.Catalog.GetOptional("Metadata") ?? PdfNull.Instance) is PdfStream packet
                && SafeDecoded(packet) is { Length: > 0 } bytes
                && XfaXmlCarrier.TryLoadXml(bytes, out var xmp, out _) && xmp.Root is { } root)
                ReportXmpProperties(root, collector, packet.ObjectNumber ?? 0, "XMP");
        });
        return [.. found.Where(f => f.Kind == CarrierFindingKind.Text && !IsProductionDetail(f))];
    }

    // Swatches, printing plates, fonts, page sizes and review state, which design and TeX software writes. The
    // leftover checks after a redaction still read them; nobody looking for private details wants to.
    private static readonly string[] ProductionDetails =
    [
        "/Info /PTEX.", "/Info /GTS_", "/Info /Trapped", "XMP xmpG:", "XMP xmpGImg:", "XMP xmpTPg:", "XMP stDim:",
        "XMP stFnt:", "XMP adhocwf:", "XMP illustrator:", "XMP pdfd:", "XMP dc:language", "XMP dc:type", "XMP dc:format",
    ];

    private static bool IsProductionDetail(CarrierText detail) =>
        Array.Exists(ProductionDetails, start => detail.Carrier.StartsWith(start, StringComparison.Ordinal))
        || detail.Text.Equals("untitled", StringComparison.OrdinalIgnoreCase);
}
