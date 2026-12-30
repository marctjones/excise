using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Parses the /Annots array of a page dictionary into <see cref="PdfAnnotation"/> objects.
/// ISO 32000-2:2020 §12.5.
/// </summary>
internal static class PdfAnnotationParser
{
    /// <summary>
    /// Parse all annotations from <paramref name="pageDict"/>.
    /// </summary>
    public static IReadOnlyList<PdfAnnotation> Parse(
        PdfDocument doc,
        PdfDictionary pageDict,
        System.Collections.Generic.Dictionary<string, PdfObject>? namedDests) =>
        ParseWithLazyDestinations(doc, pageDict, namedDests == null ? null : () => namedDests);

    /// <summary>
    /// As <see cref="Parse"/>, but the named-destination map is built by <paramref name="namedDests"/> only when
    /// a link annotation actually names its destination (#2077).
    /// </summary>
    internal static IReadOnlyList<PdfAnnotation> ParseWithLazyDestinations(
        PdfDocument doc,
        PdfDictionary pageDict,
        System.Func<System.Collections.Generic.Dictionary<string, PdfObject>?>? namedDests)
    {
        if (pageDict.ResolveArray(doc, "Annots") is not { } annots)
            return Array.Empty<PdfAnnotation>();

        var result = new List<PdfAnnotation>();
        foreach (var entry in annots)
        {
            if (doc.Resolve(entry) is not PdfDictionary annot) continue;

            var parsed = ParseOne(doc, annot, namedDests);
            if (parsed != null)
                result.Add(parsed);
        }
        return result;
    }

    /// <summary>
    /// The page's annotations a comment list reads (<see cref="IsReviewSubtype"/>),
    /// each with its position in <see cref="Parse"/>'s list. The rest are counted, not parsed: a book's
    /// links would each resolve a destination, for every page, on every edit (#2372).
    /// </summary>
    internal static IReadOnlyList<(int Index, PdfAnnotation Annotation)> ParseReviewAnnotations(
        PdfDocument doc, PdfDictionary pageDict)
    {
        if (pageDict.ResolveArray(doc, "Annots") is not { } annots)
            return Array.Empty<(int, PdfAnnotation)>();

        var result = new List<(int, PdfAnnotation)>();
        var index = 0;
        foreach (var entry in annots)
        {
            if (doc.Resolve(entry) is not PdfDictionary annot || RectOf(doc, annot) == null) continue;
            if (IsReviewSubtype(ParseSubtype(annot.ResolveName(doc, "Subtype")))
                && ParseOne(doc, annot, null) is { } parsed)
            {
                result.Add((index, parsed));
            }
            index++;
        }
        return result;
    }

    /// <summary>The annotation's /Rect array; null when it has none, and is then no annotation (Table 166).</summary>
    private static PdfArray? RectOf(PdfDocument doc, PdfDictionary annot) =>
        annot.ResolveArray(doc, "Rect") is { Count: >= 4 } rect ? rect : null;

    internal static PdfAnnotation? ParseOne(
        PdfDocument doc,
        PdfDictionary annot,
        System.Func<System.Collections.Generic.Dictionary<string, PdfObject>?>? namedDests)
    {
        // Rect is mandatory for all annotations
        var rectArr = RectOf(doc, annot);
        if (rectArr == null) return null;

        var rect = new PdfRectangle(
            rectArr.NumberAt(0, doc), rectArr.NumberAt(1, doc),
            rectArr.NumberAt(2, doc), rectArr.NumberAt(3, doc));

        var subtype = ParseSubtype(annot.ResolveName(doc, "Subtype"));

        var contents = annot.ResolveString(doc, "Contents");
        var author = annot.ResolveString(doc, "T");
        var name = annot.ResolveString(doc, "NM");
        var iconName = annot.ResolveName(doc, "Name");
        var flags = (PdfAnnotationFlags)annot.ResolveInt(doc, "F", 0);
        var isOpen = annot.ResolveBool(doc, "Open", false);
        var modDate = PdfDate.Parse(annot.ResolveString(doc, "M"));
        var creationDate = PdfDate.Parse(annot.ResolveString(doc, "CreationDate"));
        var color = ParseColor(doc, annot);
        var interior = ParseColorKey(doc, annot, "IC");
        var quadPoints = ParseQuadPoints(doc, annot);

        // Link-specific: destination page + URI
        int? destPage = null;
        string? uri = null;
        if (subtype == PdfAnnotationSubtype.Link)
            (destPage, uri) = ResolveLink(doc, annot, namedDests);

        // Subtype-specific geometry
        var lineEndpoints = subtype == PdfAnnotationSubtype.Line ? ParseLineEndpoints(doc, annot) : null;
        var lineEndings = subtype is PdfAnnotationSubtype.Line or PdfAnnotationSubtype.PolyLine ? ParseLineEndings(doc, annot) : null;
        var vertices = (subtype is PdfAnnotationSubtype.Polygon or PdfAnnotationSubtype.PolyLine)
                            ? ParseVertices(doc, annot) : null;
        var inkStrokes = subtype == PdfAnnotationSubtype.Ink ? ParseInkList(doc, annot) : null;

        // FileAttachment specifics
        string? attachmentFileName = null;
        byte[]? attachmentBytes = null;
        string? attachmentMimeType = null;
        if (subtype == PdfAnnotationSubtype.FileAttachment)
            (attachmentFileName, attachmentBytes, attachmentMimeType) = ParseFileAttachment(doc, annot);

        // Border / BorderStyle
        var (borderWidth, borderDash) = ParseBorderArray(doc, annot);
        string? borderStyle = null;
        if (annot.ResolveDictionary(doc, "BS") is { } bs)
        {
            borderStyle = bs.ResolveName(doc, "S");
            if (bs.GetOptional("W") is { } bsW && doc.Resolve(bsW).TryGetNumber(out var bsWidth))
                borderWidth = bsWidth;
            if (bs.ResolveArray(doc, "D") is { } bsD)
                borderDash = ToNumberList(doc, bsD);
        }

        bool hasAppearance = annot.GetOptional("AP") != null;

        // #1797: the linked /Popup's OWN /Rect (§12.5.6.14) — independent of
        // this annotation's own Rect. Only meaningful when /Popup resolves to
        // a dictionary carrying a real /Rect; anything else (missing link,
        // dangling reference, malformed popup) leaves PopupRect null rather
        // than throwing — a note with an unreadable popup link should still
        // parse, just fall back to its own Rect for display.
        PdfRectangle? popupRect = null;
        if (annot.GetOptional("Popup") is { } popupRef &&
            doc.Resolve(popupRef) is PdfDictionary popupDict &&
            doc.Resolve(popupDict.GetOptional("Rect") ?? (PdfObject)PdfNull.Instance) is PdfArray popupRectArr &&
            popupRectArr.Count >= 4)
        {
            popupRect = new PdfRectangle(
                popupRectArr.NumberAt(0, doc), popupRectArr.NumberAt(1, doc),
                popupRectArr.NumberAt(2, doc), popupRectArr.NumberAt(3, doc));
        }

        return new PdfAnnotation(
            subtype, rect, contents, author,
            modDate, creationDate, color, flags, name,
            quadPoints, destPage, uri, isOpen, iconName,
            lineEndpoints, lineEndings, vertices, inkStrokes,
            attachmentFileName, attachmentBytes, attachmentMimeType,
            borderWidth, interior, borderStyle, borderDash,
            hasAppearance,
            annot,
            popupRect)
        {
            IsReply = annot.ResolveDictionary(doc, "IRT") is not null
                && annot.ResolveName(doc, "RT") != "Group",
        };
    }

    private static IReadOnlyList<double> ToNumberList(PdfDocument doc, PdfArray arr)
    {
        var list = new List<double>(arr.Count);
        for (int k = 0; k < arr.Count; k++)
            if (doc.Resolve(arr[k]).TryGetNumber(out var v)) list.Add(v);
        return list;
    }

    private static (double X1, double Y1, double X2, double Y2)? ParseLineEndpoints(
        PdfDocument doc, PdfDictionary annot)
    {
        if (annot.GetOptional("L") is not { } lObj) return null;
        if (doc.Resolve(lObj) is not PdfArray arr || arr.Count < 4) return null;
        return (arr.NumberAt(0, doc), arr.NumberAt(1, doc), arr.NumberAt(2, doc), arr.NumberAt(3, doc));
    }

    private static (string Start, string End)? ParseLineEndings(
        PdfDocument doc, PdfDictionary annot)
    {
        if (annot.GetOptional("LE") is not { } leObj) return null;
        if (doc.Resolve(leObj) is not PdfArray arr || arr.Count < 2) return null;
        if (doc.Resolve(arr[0]) is not PdfName start || doc.Resolve(arr[1]) is not PdfName end) return null;
        return (start.Value, end.Value);
    }

    private static IReadOnlyList<(double, double)>? ParseVertices(
        PdfDocument doc, PdfDictionary annot)
    {
        if (annot.GetOptional("Vertices") is not { } vObj) return null;
        if (doc.Resolve(vObj) is not PdfArray arr || arr.Count < 2) return null;
        var list = new List<(double, double)>(arr.Count / 2);
        for (int k = 0; k + 1 < arr.Count; k += 2)
            list.Add((arr.NumberAt(k, doc), arr.NumberAt(k + 1, doc)));
        return list;
    }

    private static IReadOnlyList<IReadOnlyList<(double, double)>>? ParseInkList(
        PdfDocument doc, PdfDictionary annot)
    {
        if (annot.GetOptional("InkList") is not { } ilObj) return null;
        if (doc.Resolve(ilObj) is not PdfArray strokes) return null;
        var result = new List<IReadOnlyList<(double, double)>>(strokes.Count);
        foreach (var s in strokes)
        {
            if (doc.Resolve(s) is not PdfArray pts) continue;
            var stroke = new List<(double, double)>(pts.Count / 2);
            for (int k = 0; k + 1 < pts.Count; k += 2)
                stroke.Add((pts.NumberAt(k, doc), pts.NumberAt(k + 1, doc)));
            if (stroke.Count > 0) result.Add(stroke);
        }
        return result.Count > 0 ? result : null;
    }

    private static (string? name, byte[]? bytes, string? mime) ParseFileAttachment(
        PdfDocument doc, PdfDictionary annot)
    {
        if (annot.GetOptional("FS") is not { } fsObj) return (null, null, null);
        if (doc.Resolve(fsObj) is not PdfDictionary fs) return (null, null, null);

        // /UF preferred (Unicode), /F is the legacy 7-bit/PDFDocEncoded name.
        var fileName = fs.ResolveString(doc, "UF") ?? fs.ResolveString(doc, "F");

        if (fs.GetOptional("EF") is not { } efObj) return (fileName, null, null);
        if (doc.Resolve(efObj) is not PdfDictionary ef) return (fileName, null, null);

        // /EF /F (or /UF for PDF 2.0) → embedded-file stream
        var fileStreamObj = ef.GetOptional("F") ?? ef.GetOptional("UF");
        if (fileStreamObj == null) return (fileName, null, null);
        if (doc.Resolve(fileStreamObj) is not PdfStream stream) return (fileName, null, null);

        byte[]? bytes;
        try { bytes = stream.DecodedData; }
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex)) { bytes = null; }

        var mime = stream.ResolveName(doc, "Subtype");
        return (fileName, bytes, mime);
    }

    private static (double? width, IReadOnlyList<double>? dash) ParseBorderArray(
        PdfDocument doc, PdfDictionary annot)
    {
        if (annot.GetOptional("Border") is not { } bObj) return (null, null);
        if (doc.Resolve(bObj) is not PdfArray b || b.Count < 3) return (null, null);

        double width = b.NumberAt(2, doc);
        IReadOnlyList<double>? dash = null;
        if (b.Count >= 4 && doc.Resolve(b[3]) is PdfArray dashArr)
            dash = ToNumberList(doc, dashArr);
        return (width, dash);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static PdfAnnotationSubtype ParseSubtype(string? name) => name switch
    {
        "Text" => PdfAnnotationSubtype.Text,
        "Link" => PdfAnnotationSubtype.Link,
        "FreeText" => PdfAnnotationSubtype.FreeText,
        "Line" => PdfAnnotationSubtype.Line,
        "Square" => PdfAnnotationSubtype.Square,
        "Circle" => PdfAnnotationSubtype.Circle,
        "Polygon" => PdfAnnotationSubtype.Polygon,
        "PolyLine" => PdfAnnotationSubtype.PolyLine,
        "Highlight" => PdfAnnotationSubtype.Highlight,
        "Underline" => PdfAnnotationSubtype.Underline,
        "Squiggly" => PdfAnnotationSubtype.Squiggly,
        "StrikeOut" => PdfAnnotationSubtype.StrikeOut,
        "Stamp" => PdfAnnotationSubtype.Stamp,
        "Caret" => PdfAnnotationSubtype.Caret,
        "Ink" => PdfAnnotationSubtype.Ink,
        "Popup" => PdfAnnotationSubtype.Popup,
        "FileAttachment" => PdfAnnotationSubtype.FileAttachment,
        "Sound" => PdfAnnotationSubtype.Sound,
        "Movie" => PdfAnnotationSubtype.Movie,
        "Widget" => PdfAnnotationSubtype.Widget,
        "Screen" => PdfAnnotationSubtype.Screen,
        "Watermark" => PdfAnnotationSubtype.Watermark,
        "Redact" => PdfAnnotationSubtype.Redact,
        _ => PdfAnnotationSubtype.Unknown
    };

    private static (double R, double G, double B)? ParseColor(PdfDocument doc, PdfDictionary annot)
        => ParseColorKey(doc, annot, "C");

    /// <summary>
    /// A colour-array entry, decoded by component count exactly as §12.5.6.8
    /// specifies: 1 = gray, 3 = RGB, 4 = CMYK. Zero components means "no
    /// colour" — for <c>/IC</c> that is an explicit request for a transparent
    /// interior, which is why an empty array returns null rather than black.
    /// </summary>
    private static (double R, double G, double B)? ParseColorKey(
        PdfDocument doc, PdfDictionary annot, string key)
    {
        if (annot.ResolveArray(doc, key) is not { } arr)
            return null;

        return arr.Count switch
        {
            1 => (arr.NumberAt(0, doc), arr.NumberAt(0, doc), arr.NumberAt(0, doc)), // Gray
            3 => (arr.NumberAt(0, doc), arr.NumberAt(1, doc), arr.NumberAt(2, doc)), // RGB
            4 => CmykToRgb(arr.NumberAt(0, doc), arr.NumberAt(1, doc), arr.NumberAt(2, doc), arr.NumberAt(3, doc)),
            _ => null
        };
    }

    private static (double R, double G, double B) CmykToRgb(double c, double m, double y, double k)
        => PdfColorSpace.ConvertDeviceCmykToRgb(c, m, y, k);

    internal static IReadOnlyList<PdfRectangle>? ParseQuadPoints(PdfDocument doc, PdfDictionary annot)
    {
        if (annot.ResolveArray(doc, "QuadPoints") is not { } arr)
            return null;
        if (arr.Count < 8 || arr.Count % 8 != 0) return null;

        var rects = new List<PdfRectangle>(arr.Count / 8);
        for (int i = 0; i < arr.Count; i += 8)
        {
            // Each group is x1y1 x2y2 x3y3 x4y4 (four corners, order per spec)
            // Build an axis-aligned bounding box from the four points
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            for (int j = 0; j < 8; j += 2)
            {
                var px = arr.NumberAt(i + j, doc);
                var py = arr.NumberAt(i + j + 1, doc);
                if (px < minX) minX = px;
                if (py < minY) minY = py;
                if (px > maxX) maxX = px;
                if (py > maxY) maxY = py;
            }
            rects.Add(new PdfRectangle(minX, minY, maxX, maxY));
        }
        return rects;
    }

    private static (int? destPage, string? uri) ResolveLink(
        PdfDocument doc,
        PdfDictionary annot,
        System.Func<System.Collections.Generic.Dictionary<string, PdfObject>?>? namedDests)
    {
        // Check for GoToR / URI action first
        var actionObj = annot.GetOptional("A");
        if (actionObj != null && doc.Resolve(actionObj) is PdfDictionary action)
        {
            var actionType = action.ResolveName(doc, "S");
            if (actionType == "URI")
            {
                var u = action.ResolveString(doc, "URI");
                return (null, u);
            }
            if (actionType == "GoTo")
            {
                var d = action.GetOptional("D");
                var page = ResolveDestPage(doc, d, namedDests);
                return (page, null);
            }
            return (null, null);
        }

        var dest = annot.GetOptional("Dest");
        var destPage2 = ResolveDestPage(doc, dest, namedDests);
        return (destPage2, null);
    }

    private static int? ResolveDestPage(
        PdfDocument doc,
        PdfObject? dest,
        System.Func<System.Collections.Generic.Dictionary<string, PdfObject>?>? namedDests)
    {
        if (dest == null) return null;

        // Built only when a link actually names its destination: most annotations never need the map, and
        // building it walks the whole catalog name tree (#2077).
        var named = dest is PdfName or PdfString ? namedDests?.Invoke() : null;
        if (dest is PdfName n && named != null && named.TryGetValue(n.Value, out var nd))
            dest = nd;
        else if (dest is PdfString s && named != null && named.TryGetValue(s.Value, out var sd))
            dest = sd;
        else
            dest = doc.Resolve(dest);

        return dest is PdfArray arr && arr.Count > 0 && doc.TryGetPageNumber(arr[0], out var pageNum) ? pageNum : null;
    }

    /// <summary>The subtypes a comment list reads; links, widgets and popups are never comments and never parsed.</summary>
    internal static bool IsReviewSubtype(PdfAnnotationSubtype subtype) => subtype is
        PdfAnnotationSubtype.Text or PdfAnnotationSubtype.FreeText or PdfAnnotationSubtype.Line
        or PdfAnnotationSubtype.Square or PdfAnnotationSubtype.Circle
        or PdfAnnotationSubtype.Polygon or PdfAnnotationSubtype.PolyLine
        or PdfAnnotationSubtype.Highlight or PdfAnnotationSubtype.Underline
        or PdfAnnotationSubtype.Squiggly or PdfAnnotationSubtype.StrikeOut
        or PdfAnnotationSubtype.Stamp or PdfAnnotationSubtype.Caret or PdfAnnotationSubtype.Ink
        or PdfAnnotationSubtype.FileAttachment or PdfAnnotationSubtype.Redact;
}
