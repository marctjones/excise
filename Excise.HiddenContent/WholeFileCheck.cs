using System.Buffers;
using System.Text;
using System.Xml.Linq;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;
using Excise.Xfa;

namespace Excise.HiddenContent;

/// <summary>The kinds of place <see cref="WholeFileCheck"/> names in its report.</summary>
internal enum WholeFilePlace
{
    Other, Comment, FormField, Bookmark, DocumentProperties, Metadata, Tag, Layer, Destination, PageLabel,
    Attachment, XfaForm, Signature, ProgramData, Font, Color, Picture, PageContent, Script,
}

/// <param name="Place">What kind of place holds the text.</param>
/// <param name="Page">The page it belongs to, or null.</param>
/// <param name="ObjectNumber">The object it is in, or 0 for the trailer.</param>
/// <param name="Entry">The dictionary entry that holds it, or null for a stream's own data.</param>
internal sealed record WholeFileFinding(WholeFilePlace Place, int? Page, int ObjectNumber, string? Entry)
{
    /// <summary>The place in words, for a report.</summary>
    internal string Describe()
    {
        var place = Place switch
        {
            WholeFilePlace.Comment => Messages.WholeFilePlaceComment,
            WholeFilePlace.FormField => Messages.WholeFilePlaceFormField,
            WholeFilePlace.Bookmark => Messages.WholeFilePlaceBookmark,
            WholeFilePlace.DocumentProperties => Messages.WholeFilePlaceDocumentProperties,
            WholeFilePlace.Metadata => Messages.WholeFilePlaceMetadata,
            WholeFilePlace.Tag => Messages.WholeFilePlaceTag,
            WholeFilePlace.Layer => Messages.WholeFilePlaceLayer,
            WholeFilePlace.Destination => Messages.WholeFilePlaceDestination,
            WholeFilePlace.PageLabel => Messages.WholeFilePlacePageLabel,
            WholeFilePlace.Attachment => Messages.WholeFilePlaceAttachment,
            WholeFilePlace.XfaForm => Messages.WholeFilePlaceXfaForm,
            WholeFilePlace.Signature => Messages.WholeFilePlaceSignature,
            WholeFilePlace.ProgramData => Messages.WholeFilePlaceProgramData,
            WholeFilePlace.Font => Messages.WholeFilePlaceFont,
            WholeFilePlace.Color => Messages.WholeFilePlaceColor,
            WholeFilePlace.Picture => Messages.WholeFilePlacePicture,
            WholeFilePlace.PageContent => Messages.WholeFilePlacePageContent,
            WholeFilePlace.Script => Messages.WholeFilePlaceScript,
            _ => Messages.WholeFilePlaceOther,
        };
        if (Page is { } page) place = MessageText.Format(Messages.WholeFileOnPage, place, page);
        if (ObjectNumber == 0) return place;
        // A key can itself hold the redacted text, so only PDF's own are named.
        return Entry is { } entry && PdfKeywords.Contains(entry)
            ? MessageText.Format(Messages.WholeFileObjectEntry, place, ObjectNumber, entry)
            : MessageText.Format(Messages.WholeFileObject, place, ObjectNumber);
    }
}

/// <param name="Found">Every place that still holds a redacted word.</param>
/// <param name="Unread">Every place that may hold text and couldn't be read, so nobody knows what it holds.</param>
internal sealed record WholeFileResult(IReadOnlyList<WholeFileFinding> Found, IReadOnlyList<WholeFileFinding> Unread);

/// <summary>
/// One last look through everything a redacted file holds, for the redacted words, wherever they are.
/// </summary>
/// <remarks>
/// <para>The scrubs and <c>RedactionCarrierAudit</c> know a list of places. This knows none: it reads every
/// string, name and text stream, so a place nobody thought of is reported too. It removes nothing.</para>
/// <para>It leaves out what can't be a leak or would only be noise: PDF's own keywords
/// (<see cref="PdfKeywords"/>), font names, fonts, colour profiles, certificates, dates and identifiers. Content
/// streams are left to the checks that can read them as text: the page text, the backstop over every content
/// stream (#2257) and the list of originals still in use (#2656). Text drawn in a picture, in an unusual encoding,
/// or packed inside another format is out of its reach, so no finding is no proof.</para>
/// <para>A stream it would search but can't unpack is listed as unread, with its place. Pictures and fonts are not:
/// nobody searches them for words.</para>
/// </remarks>
internal sealed class WholeFileCheck
{
    // Shorter words turn up in binary data by chance.
    private const int ShortestInBinary = 6;

    private readonly PdfDocument _document;
    private readonly Func<string, bool> _holds;
    private readonly byte[][] _inBinary;
    private readonly Func<PdfDictionary, bool>? _isKept;
    private readonly List<WholeFileFinding> _findings = [];
    private readonly List<WholeFileFinding> _unread = [];
    private readonly Queue<Node> _queue = new();
    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _seenNumbers = [];
    private readonly Dictionary<PdfDictionary, int> _pages = new(ReferenceEqualityComparer.Instance);

    /// <summary>An object, how it was reached, and the numbered object it is in.</summary>
    private sealed record Node(PdfObject Value, Node? Parent, string? Key, int Number);

    private WholeFileCheck(PdfDocument document, IReadOnlyList<TermQuery> queries, Func<PdfDictionary, bool>? isKept)
    {
        _document = document;
        _isKept = isKept;
        _holds = text => queries.Any(q => q.IsIn(text)) || (PercentDecoded(text) is { } plain && queries.Any(q => q.IsIn(plain)));
        _inBinary = [.. queries.Where(q => q.Text.Length >= ShortestInBinary)
            .SelectMany(q => new[] { Encoding.UTF8, Encoding.BigEndianUnicode, Encoding.Unicode }.Select(e => e.GetBytes(q.Text)))];
    }

    /// <summary>Every place in <paramref name="document"/> that still holds one of the terms, or can't be read.</summary>
    /// <param name="document">The redacted document, or the file it was saved to, opened again.</param>
    /// <param name="queries">The redacted words, each under the rules it was redacted with. With none, only what can't be read is listed.</param>
    /// <param name="isKept">Whether the user chose to leave this comment or field.</param>
    /// <param name="isSavedFile">Read objects that nothing refers to as well. A save leaves those of the open document out.</param>
    internal static WholeFileResult Find(
        PdfDocument document, IReadOnlyList<TermQuery> queries, Func<PdfDictionary, bool>? isKept, bool isSavedFile)
    {
        var check = new WholeFileCheck(document, queries, isKept);
        check.Walk(isSavedFile);
        return new WholeFileResult([.. check._findings.Distinct()], [.. check._unread.Distinct()]);
    }

    private void Walk(bool isSavedFile)
    {
        for (var number = 1; number <= _document.PageCount; number++)
        {
            try
            {
                var page = _document.GetPage(number).Dictionary;
                if (!_pages.TryAdd(page, number)) continue;
                // Pages first, so that what a page and something else both lead to is said to be on that page.
                if (page.ObjectNumber is { } own) _seenNumbers.Add(own);
                _queue.Enqueue(new Node(page, null, "Page", page.ObjectNumber ?? 0));
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                _unread.Add(new WholeFileFinding(WholeFilePlace.Other, number, 0, null));
            }
        }
        Drain();

        foreach (var (key, value) in _document.Trailer)
            if (key.Value is "Root" or "Info")
                _queue.Enqueue(new Node(value, null, key.Value, 0));
        Drain();

        if (!isSavedFile) return;
        foreach (var number in _document.SnapshotInUseObjectNumbers())
            _queue.Enqueue(new Node(new PdfReference(number, 0), null, null, 0));
        Drain();
    }

    private void Drain()
    {
        while (_queue.TryDequeue(out var node))
        {
            if (node.Value is PdfReference reference)
            {
                if (!_seenNumbers.Add(reference.ObjectNum)) continue;
                node = node with
                {
                    Value = RedactionObjectGraph.Resolve(_document, reference),
                    Number = reference.ObjectNum,
                };
            }
            Read(node);
        }
    }

    private void Read(Node node)
    {
        switch (node.Value)
        {
            case PdfString text:
                if (!IsNoise(node, text) && Readings(text).Any(_holds)) Add(node);
                break;
            case PdfName name:
                if (!IsFontName(node) && !PdfKeywords.Contains(name.Value) && _holds(name.Value)) Add(node);
                break;
            case PdfArray array when _seen.Add(array):
                // The colours of an indexed colour space are numbers written as a string.
                if (array.Count > 0 && array[0] is PdfName { Value: "Indexed" or "I" }) { Push(array[1], node); break; }
                foreach (var item in array) Push(item, node);
                break;
            case PdfDictionary dictionary when _seen.Add(dictionary):
                if (_isKept?.Invoke(dictionary) == true || IsSkipped(dictionary)) break;
                foreach (var (key, value) in dictionary)
                {
                    var entry = new Node(value, node, key.Value, node.Number);
                    if (!IsGlyphOrFontList(node) && !PdfKeywords.Contains(key.Value) && _holds(key.Value)) Add(entry);
                    _queue.Enqueue(entry);
                }
                if (dictionary is PdfStream stream) ReadStream(node, stream);
                break;
        }
    }

    private void Push(PdfObject value, Node parent) =>
        _queue.Enqueue(new Node(value, parent, parent.Key, parent.Number));

    private static IEnumerable<string> Readings(PdfString text)
    {
        var value = text.Value;
        yield return value;
        if (value.Contains('<')) foreach (var reading in MarkupText.Readings(value).Skip(1)) yield return reading;
        var bytes = text.Bytes;
        if (bytes is [0xFE, 0xFF, ..] or [0xEF, 0xBB, 0xBF, ..]) yield break;
        if (bytes.Contains((byte)0)) yield return Encoding.BigEndianUnicode.GetString(bytes);
        else if (bytes.Any(b => b > 0x7F)) yield return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>The text with the characters that a web address writes as %41 or +, or null when it has no such code.</summary>
    private static string? PercentDecoded(string text)
    {
        if (!text.Contains('%')) return null;
        var plain = Uri.UnescapeDataString(text.Replace('+', ' '));
        return plain.Length == text.Length ? null : plain;
    }

    private static bool IsNoise(Node node, PdfString text) =>
        node.Key is "CharSet" or "FontFamily" or "Panose" or "Cert" or "CheckSum" or "DA" or "Lang"
        || (node.Key == "NS" && IsStandardNamespace(text.Value))
        || (node.Key == "Contents" && node.Parent?.Value is PdfDictionary owner && owner.ContainsKey("ByteRange"))
        || IsDate(text.Value);

    /// <summary>The tag namespaces that PDF 2.0 itself names (§14.8.6). Any other address is the author's.</summary>
    private static bool IsStandardNamespace(string address) =>
        address is "http://iso.org/pdf/ssn" or "http://iso.org/pdf2/ssn" or "http://www.w3.org/1998/Math/MathML";

    private static readonly SearchValues<char> DateCharacters = SearchValues.Create("0123456789Z+-'");

    private static bool IsDate(string text) =>
        text.Length is >= 6 and <= 23 && text.StartsWith("D:", StringComparison.Ordinal) && char.IsAsciiDigit(text[2])
        && text.AsSpan(2).IndexOfAnyExcept(DateCharacters) < 0;

    private static bool IsFontName(Node node) => node.Key is "BaseFont" or "FontName" or "ResName" or "Differences";

    private static bool IsGlyphOrFontList(Node node) => node.Key is "CharProcs" or "Font";

    /// <summary>Whole objects that only hold what the format or a font, colour or certificate maker wrote.</summary>
    private bool IsSkipped(PdfDictionary dictionary) =>
        dictionary.ResolveName(_document, "Type") is "OutputIntent" or "XRef" or "ObjStm" or "CMap"
        || (dictionary.ContainsKey("Registry") && dictionary.ContainsKey("Ordering") && dictionary.ContainsKey("Supplement"));

    private void ReadStream(Node node, PdfStream stream)
    {
        switch (KindOf(node, stream))
        {
            case StreamKind.Skipped:
                return;
            case StreamKind.Content:
                if (CarrierTextRecovery.CannotBeRead(stream)) AddUnread(node);
                return;
            case StreamKind.Picture:
                if (_inBinary.Length > 0 && HoldsInBinary(stream.EncodedData)) Add(node, isData: true);
                return;
        }
        try
        {
            if (CarrierTextRecovery.CannotBeRead(stream))
            {
                AddUnread(node);
                return;
            }
            var bytes = stream.DecodedData;
            if (bytes.Length == 0) return;
            if (LooksBinary(bytes) ? HoldsInBinary(bytes) : HoldsAsText(bytes)) Add(node, isData: true);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { AddUnread(node); }
    }

    private enum StreamKind { Text, Picture, Content, Skipped }

    private StreamKind KindOf(Node node, PdfStream stream)
    {
        if (stream.ResolveName(_document, "Subtype") == "Image" || node.Key == "Thumb")
            return stream.Filters is [.., "DCTDecode" or "DCT" or "JPXDecode"] ? StreamKind.Picture : StreamKind.Skipped;
        // The words of content are left to other checks: see the remarks. A page whose own content can't be read isn't redacted.
        if (node.Key == "Contents" && IsPage(node.Parent)) return StreamKind.Skipped;
        if (stream.ResolveName(_document, "Subtype") == "Form" || stream.ContainsKey("PatternType") || stream.ContainsKey("BBox")
            || node.Parent is { Key: "CharProcs" or "AP" } or { Parent.Key: "AP" })
            return StreamKind.Content;
        if (stream.ContainsKey("FunctionType") || stream.ContainsKey("ShadingType") || stream.ContainsKey("HalftoneType")
            || stream.ContainsKey("N") // a colour profile
            || node.Key is "FontFile" or "FontFile2" or "FontFile3" or "ToUnicode" or "CIDToGIDMap" or "CIDSet"
                or "Encoding" or "UseCMap" or "JBIG2Globals" or "Certs" or "CRLs" or "OCSPs" or "Cert" or "CRL" or "OCSP")
            return StreamKind.Skipped;
        // A picture stored outside a page, as some programs do in their private data.
        return stream.Filters is [.., "DCTDecode" or "DCT" or "JPXDecode" or "CCITTFaxDecode" or "CCF" or "JBIG2Decode"]
            ? StreamKind.Picture : StreamKind.Text;
    }

    // An array of content streams passes its key on, so its parent can be the array.
    private bool IsPage(Node? node) =>
        node?.Value is PdfDictionary dictionary ? dictionary.ResolveName(_document, "Type") == "Page" || node.Key == "Page"
        : node?.Value is PdfArray && IsPage(node.Parent);

    private static bool LooksBinary(byte[] bytes)
    {
        if (bytes is [0xFE, 0xFF, ..] or [0xFF, 0xFE, ..]) return false;
        var start = bytes.AsSpan(0, Math.Min(bytes.Length, 4096));
        var controls = 0;
        foreach (var b in start)
            if (b < 0x20 && b is not ((byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0C)) controls++;
        return controls * 50 > start.Length;
    }

    private bool HoldsInBinary(byte[] bytes) => _inBinary.Any(term => bytes.AsSpan().IndexOf(term) >= 0);

    private bool HoldsAsText(byte[] bytes)
    {
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 256)).IndexOf((byte)'<') >= 0
            && XfaXmlCarrier.TryLoadXml(bytes, out var xml, out _) && xml.Root is { } root)
            return HoldsInXml(root) || xml.DescendantNodes().OfType<XComment>().Any(c => _holds(c.Value));
        if (bytes is [0xFE, 0xFF, ..]) return _holds(Encoding.BigEndianUnicode.GetString(bytes));
        if (bytes is [0xFF, 0xFE, ..]) return _holds(Encoding.Unicode.GetString(bytes));
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { text = new PdfString(bytes).Value; }
        return MarkupText.Readings(text).Any(_holds);
    }

    /// <summary>The words of an XML packet, without the names its format gives to elements.</summary>
    private bool HoldsInXml(XElement element)
    {
        var pending = new Stack<XElement>([element]);
        while (pending.TryPop(out var next))
        {
            var space = next.Name.NamespaceName;
            // The month and currency names of a form, and the descriptions of PDF/A's own schemas.
            if (next.Name.LocalName == "localeSet" || space.StartsWith("http://www.aiim.org/pdfa/ns/", StringComparison.Ordinal)) continue;
            // Acrobat turns the name of a custom document property into an element.
            if (space.StartsWith("http://ns.adobe.com/pdfx/", StringComparison.Ordinal) && _holds(next.Name.LocalName)) return true;
            if (next.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name.LocalName is not ("about" or "parseType") && _holds(a.Value)))
                return true;
            // Words split over elements, as in rich text, read as one; a packet of plain values reads value by value.
            if ((!next.HasElements || next.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))) && _holds(next.Value))
                return true;
            foreach (var child in next.Elements()) pending.Push(child);
        }
        return false;
    }

    private void Add(Node node, bool isData = false) => _findings.Add(Located(node, isData));

    private void AddUnread(Node node) => _unread.Add(Located(node, isData: true));

    private WholeFileFinding Located(Node node, bool isData)
    {
        // The nearest known owner decides what the place is called; the furthest page or trailer entry fills in.
        var place = WholeFilePlace.Other;
        int? page = null;
        for (var at = node; at != null; at = at.Parent)
        {
            if (place == WholeFilePlace.Other) place = PlaceOf(at, isData && ReferenceEquals(at, node));
            if (page == null && at.Value is PdfDictionary dictionary && _pages.TryGetValue(dictionary, out var number)) page = number;
        }
        return new WholeFileFinding(place, page, node.Number, isData ? null : node.Key);
    }

    private WholeFilePlace PlaceOf(Node node, bool isData)
    {
        var fromKey = node.Key switch
        {
            "Info" => WholeFilePlace.DocumentProperties,
            "Metadata" => WholeFilePlace.Metadata,
            "Outlines" => WholeFilePlace.Bookmark,
            "StructTreeRoot" or "RoleMap" or "ClassMap" => WholeFilePlace.Tag,
            "OCProperties" => WholeFilePlace.Layer,
            "PageLabels" => WholeFilePlace.PageLabel,
            "Dests" or "Dest" => WholeFilePlace.Destination,
            "EmbeddedFiles" or "EF" or "AF" => WholeFilePlace.Attachment,
            "XFA" => WholeFilePlace.XfaForm,
            "JS" or "JavaScript" => WholeFilePlace.Script,
            "PieceInfo" or "LastModified" => WholeFilePlace.ProgramData,
            "ColorSpace" or "Colorants" => WholeFilePlace.Color,
            "Properties" => WholeFilePlace.PageContent,
            "DSS" or "Perms" => WholeFilePlace.Signature,
            _ => WholeFilePlace.Other,
        };
        if (fromKey != WholeFilePlace.Other || node.Value is not PdfDictionary dictionary) return fromKey;
        if (dictionary.ContainsKey("ByteRange")) return WholeFilePlace.Signature;
        if (dictionary.ContainsKey("FT") || dictionary.ResolveName(_document, "Subtype") == "Widget") return WholeFilePlace.FormField;
        if (isData && dictionary.ResolveName(_document, "Subtype") == "Image") return WholeFilePlace.Picture;
        return dictionary.ResolveName(_document, "Type") switch
        {
            "Annot" => WholeFilePlace.Comment,
            "Filespec" or "F" or "EmbeddedFile" => WholeFilePlace.Attachment,
            "OCG" or "OCMD" => WholeFilePlace.Layer,
            "StructElem" => WholeFilePlace.Tag,
            "Font" or "FontDescriptor" => WholeFilePlace.Font,
            "Sig" or "DocTimeStamp" => WholeFilePlace.Signature,
            // /Type is optional in a comment.
            null when dictionary is not PdfStream && dictionary.ContainsKey("Rect") && dictionary.ContainsKey("Subtype")
                => WholeFilePlace.Comment,
            _ => WholeFilePlace.Other,
        };
    }
}
