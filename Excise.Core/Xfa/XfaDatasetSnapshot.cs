using System.Text;
using System.Xml;
using System.Xml.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Xfa;

internal enum XfaDatasetCarrier
{
    /// <summary>The datasets packet is its own well-formed stream in the /XFA array.</summary>
    PacketStream,
    /// <summary>/XFA is one stream holding the whole XDP.</summary>
    SingleStream,
    /// <summary>The /XFA array has no datasets packet; one is inserted on first write.</summary>
    MissingPacket,
    /// <summary>The datasets packet is not well-formed alone; the array is rewritten as one stream.</summary>
    Collapsed,
}

/// <summary>The parsed datasets and merged form of one /XFA value.</summary>
internal sealed class XfaDatasetSnapshot
{
    internal static readonly TimeSpan MergeTimeLimit = TimeSpan.FromSeconds(10);
    internal const string FormNamespacePrefix = "http://www.xfa.org/schema/xfa-form/";

    private PdfObject _xfa;
    private XfaDatasetCarrier _carrier;
    private PdfStream? _stream;
    private byte[]? _streamBytes;
    private readonly XDocument _document;
    private readonly Encoding _encoding;
    private readonly XNamespace _dataNamespace;
    private bool _formPacketChecked;

    private XfaDatasetSnapshot(PdfObject xfa, XfaDatasetCarrier carrier, PdfStream? stream, XDocument document,
        Encoding encoding, XfaFormNode form, XElement? dataRoot, XNamespace dataNamespace)
    {
        _xfa = xfa;
        _carrier = carrier;
        _stream = stream;
        _streamBytes = stream?.DecodedData;
        _document = document;
        _encoding = encoding;
        Form = form;
        DataRoot = dataRoot;
        _dataNamespace = dataNamespace;
    }

    public XfaFormNode Form { get; }

    public XElement? DataRoot { get; private set; }

    /// <summary>
    /// Still the bytes this snapshot parsed: the same /XFA object, and the
    /// datasets stream holds the very array this snapshot wrote or read.
    /// Anything else (a scrub, a redaction, a rewrite) forces a re-parse.
    /// </summary>
    public bool IsCurrent(PdfDocument document)
    {
        if (!XfaXmlCarrier.TryGetXfa(document, out _, out var entry)
            || !ReferenceEquals(document.Resolve(entry), _xfa))
        {
            return false;
        }
        return _carrier switch
        {
            XfaDatasetCarrier.MissingPacket => _xfa is PdfArray array && FindPacket(document, array, "datasets") == null,
            _ => _stream != null && ReferenceEquals(_stream.DecodedData, _streamBytes),
        };
    }

    public static XfaDatasetSnapshot? TryBuild(PdfDocument document, PdfObject xfa, out string reason)
    {
        reason = string.Empty;
        if (!XfaPackets.TryRead(document, out var packets, out reason) || packets == null)
            return null;

        XfaDatasetCarrier carrier;
        PdfStream? stream;
        XDocument? xml;
        Encoding encoding;

        if (xfa is PdfStream single)
        {
            carrier = XfaDatasetCarrier.SingleStream;
            stream = single;
            if (!XfaXmlCarrier.TryLoadXml(single.DecodedData, out xml, out encoding))
            {
                reason = "the XFA stream is not well-formed XML.";
                return null;
            }
        }
        else if (xfa is PdfArray array)
        {
            stream = FindPacket(document, array, "datasets");
            if (stream == null)
            {
                carrier = XfaDatasetCarrier.MissingPacket;
                encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                xml = new XDocument();
            }
            else if (XfaXmlCarrier.TryLoadXml(stream.DecodedData, out xml, out encoding))
            {
                carrier = XfaDatasetCarrier.PacketStream;
            }
            else
            {
                carrier = XfaDatasetCarrier.Collapsed;
                var streams = XfaXmlCarrier.ResolvePacketStreams(document, array);
                if (!XfaXmlCarrier.TryLoadXml(XfaXmlCarrier.Concatenate(streams), out xml, out encoding))
                {
                    reason = "the XFA datasets packet is not well-formed XML.";
                    return null;
                }
            }
        }
        else
        {
            reason = "the /XFA entry is neither a stream nor a packet array.";
            return null;
        }

        var datasets = FindDatasets(xml);
        var data = datasets?.Elements().FirstOrDefault(e =>
            e.Name.LocalName == "data" && e.Name.Namespace == datasets.Name.Namespace);
        var dataRoot = data?.Elements().FirstOrDefault();
        XNamespace dataNamespace = datasets?.Name.Namespace ?? (XNamespace)XfaDatasetRules.DefaultDataNamespace;

        try
        {
            var budget = new XfaBudget(XfaDatasetSnapshot.MergeTimeLimit, CancellationToken.None);
            var report = new XfaReport();
            var template = packets.ResolveTemplate(budget, report);
            var form = new XfaMerge(budget, report, dataRoot).Merge(template.Root);
            return new XfaDatasetSnapshot(xfa, carrier, stream, xml, encoding, form, dataRoot, dataNamespace);
        }
        catch (XfaLayoutException ex)
        {
            reason = ex.Message;
            return null;
        }
    }

    /// <summary>The record data group, created (with datasets and data) when absent.</summary>
    public XElement? EnsureDataRoot(string? rootName)
    {
        if (DataRoot != null)
            return DataRoot;
        if (string.IsNullOrEmpty(rootName))
            return null;

        var datasets = FindDatasets(_document);
        if (datasets == null)
        {
            datasets = new XElement(_dataNamespace + "datasets",
                new XAttribute(XNamespace.Xmlns + "xfa", _dataNamespace.NamespaceName));
            if (_document.Root == null)
                _document.Add(datasets);
            else
                InsertAfterTemplate(_document.Root, datasets);
        }

        var data = datasets.Elements(datasets.Name.Namespace + "data").FirstOrDefault();
        if (data == null)
        {
            data = new XElement(datasets.Name.Namespace + "data");
            datasets.Add(data);
        }

        DataRoot = XfaDatasetWriter.NewData(XNamespace.None, rootName);
        data.Add(DataRoot);
        return DataRoot;
    }

    /// <summary>Serialize and replace the carrier stream; reset a non-empty form packet.</summary>
    public void Store(PdfDocument document, Action<string> note)
    {
        if (!XfaXmlCarrier.TryGetXfa(document, out var acroForm, out _))
            return;

        if (!_formPacketChecked)
        {
            _formPacketChecked = true;
            // A packet array keeps the form packet in its own stream; a
            // single or collapsed XDP carries it inside _document.
            if (_carrier is XfaDatasetCarrier.PacketStream or XfaDatasetCarrier.MissingPacket)
                ResetFormPacketStream(document, (PdfArray)_xfa, note);
            else
                ResetFormPacketElement(_document, note);
        }

        var bytes = Serialize(_document, _encoding);
        switch (_carrier)
        {
            case XfaDatasetCarrier.PacketStream:
            case XfaDatasetCarrier.SingleStream:
                _stream!.DecodedData = bytes;
                break;

            case XfaDatasetCarrier.MissingPacket:
                {
                    var array = (PdfArray)_xfa;
                    _stream = PdfStream.CreateCompressed(bytes);
                    var reference = document.AddIndirectObject(_stream);
                    InsertPacket(document, array, "datasets", reference);
                    _carrier = XfaDatasetCarrier.PacketStream;
                    break;
                }

            case XfaDatasetCarrier.Collapsed:
                _stream = PdfStream.CreateCompressed(bytes);
                acroForm["XFA"] = document.AddIndirectObject(_stream);
                _xfa = _stream;
                _carrier = XfaDatasetCarrier.SingleStream;
                break;
        }
        _streamBytes = _stream!.DecodedData;
    }

    private static XElement? FindDatasets(XDocument xml)
    {
        if (xml.Root is not { } root)
            return null;
        IEnumerable<XElement> candidates = root.Name.LocalName == "xdp" ? root.Elements() : new[] { root };
        return candidates.FirstOrDefault(e => e.Name.LocalName == "datasets"
            && e.Name.NamespaceName.StartsWith(XfaDatasetRules.DataNamespacePrefix, StringComparison.Ordinal));
    }

    private static void InsertAfterTemplate(XElement xdpRoot, XElement datasets)
    {
        var template = xdpRoot.Elements().FirstOrDefault(e => e.Name.LocalName == "template");
        if (template != null)
            template.AddAfterSelf(datasets);
        else
            xdpRoot.Add(datasets);
    }

    private static void InsertPacket(PdfDocument document, PdfArray array, string name, PdfReference stream)
    {
        // After the template packet, as Designer orders them; else before the postamble.
        int at = -1;
        for (int i = 0; i + 1 < array.Count; i += 2)
        {
            var packetName = (document.Resolve(array[i]) as PdfString)?.Value;
            if (packetName == "template")
                at = i + 2;
            else if (packetName == "postamble" && at < 0)
                at = i;
        }
        if (at < 0)
            at = array.Count;
        array.Insert(at, stream);
        array.Insert(at, new PdfString(name));
    }

    internal static PdfStream? FindPacket(PdfDocument document, PdfArray array, string name)
    {
        for (int i = 0; i + 1 < array.Count; i += 2)
        {
            if ((document.Resolve(array[i]) as PdfString)?.Value == name
                && document.Resolve(array[i + 1]) is PdfStream stream)
            {
                return stream;
            }
        }
        return null;
    }

    /// <summary>
    /// Owner decision 8 on #1547: the <c>form</c> packet is an application's
    /// saved Form DOM, which Adobe products overlay on the form AFTER merging
    /// the data (XFA 3.3 p81-82, p1263; the spec defines neither its syntax nor
    /// a checksum). Once the datasets change, a non-empty one could override
    /// the new values on reopen and keeps old state in the file, so it is
    /// reset to an empty element of the same namespace — the shape the IRS
    /// forms ship with. An already-empty packet is left byte-identical.
    /// </summary>
    private const string FormPacketResetNote =
        "XFA form packet (saved form state) reset to empty so the new datasets values apply on reopen.";

    private static void ResetFormPacketStream(PdfDocument document, PdfArray array, Action<string> note)
    {
        var stream = FindPacket(document, array, "form");
        if (stream == null)
            return;
        if (!XfaXmlCarrier.TryLoadXml(stream.DecodedData, out var packet, out var encoding)
            || packet.Root is not { } root)
        {
            note("XFA form packet is not well-formed XML and was left as it is.");
            return;
        }
        if (IsEmptyFormPacket(root))
            return;
        stream.DecodedData = Serialize(new XDocument(new XElement(root.Name)), encoding);
        note(FormPacketResetNote);
    }

    private static void ResetFormPacketElement(XDocument whole, Action<string> note)
    {
        if (whole.Root is not { } xdp || xdp.Name.LocalName != "xdp")
            return;
        var form = xdp.Elements().FirstOrDefault(e => e.Name.LocalName == "form"
            && e.Name.NamespaceName.StartsWith(FormNamespacePrefix, StringComparison.Ordinal));
        if (form == null || IsEmptyFormPacket(form))
            return;
        form.ReplaceWith(new XElement(form.Name));
        note(FormPacketResetNote);
    }

    private static bool IsEmptyFormPacket(XElement form)
        => !form.Attributes().Any(a => !a.IsNamespaceDeclaration)
           && !form.Nodes().Any(n => n is not XText text || !string.IsNullOrWhiteSpace(text.Value));

    /// <summary>
    /// Serialize as <c>XfaXmlCarrier</c> does (declaration kept or omitted as
    /// read, no indentation, detected encoding), with CR in text entitized so
    /// nothing is lost to XML line-end normalization on the next read.
    /// </summary>
    private static byte[] Serialize(XDocument document, Encoding encoding)
    {
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings
        {
            Encoding = encoding,
            OmitXmlDeclaration = document.Declaration == null,
            Indent = false,
            NewLineHandling = NewLineHandling.Entitize,
            CloseOutput = false,
        }))
        {
            document.Save(writer);
        }
        return output.ToArray();
    }
}
