using System.Globalization;
using System.Text;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Bakes the normal appearance streams that authored annotations carry
/// (<c>/AP /N</c>). <see cref="PdfAnnotationAuthoring"/> stays the one write
/// path onto a page's <c>/Annots</c> list, flags and dictionaries (#2823);
/// this type only draws those appearances. Signature appearances stay in
/// <see cref="SignatureAppearanceAuthoring"/>.
/// </summary>
internal static class PdfAnnotationAppearances
{
    internal static double HighlightOvershoot(PdfRectangle quad) => quad.Height * 0.2;

    /// <summary>
    /// The normal appearance of a Highlight (#2503): each quad filled in /C with Multiply blending,
    /// so the text under it stays dark, and its ends bulged out by <see cref="HighlightOvershoot"/>.
    /// PDF 2.0 requires /AP on every Highlight (§12.5.2 Table 166). The form's /BBox is /Rect in page
    /// space, so the §12.5.5 mapping is the identity.
    /// </summary>
    internal static PdfStream BuildHighlightAppearanceStream(
        PdfDocument document, PdfRectangle rect, IReadOnlyList<PdfRectangle> quads, (double R, double G, double B) color)
    {
        var sb = new StringBuilder();
        sb.Append("/GS0 gs\n");
        sb.Append(PdfAEdit.FillOp(document, color.R, color.G, color.B)).Append('\n');
        foreach (var q in quads)
        {
            // A cubic whose control points sit 4/3 of the overshoot out peaks at exactly the overshoot.
            var bulge = HighlightOvershoot(q) * 4.0 / 3.0;
            sb.Append(CultureInfo.InvariantCulture, $"{Num(q.Left)} {Num(q.Bottom)} m\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(q.Right)} {Num(q.Bottom)} l\n");
            sb.Append(CultureInfo.InvariantCulture,
                $"{Num(q.Right + bulge)} {Num(q.Bottom)} {Num(q.Right + bulge)} {Num(q.Top)} {Num(q.Right)} {Num(q.Top)} c\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(q.Left)} {Num(q.Top)} l\n");
            sb.Append(CultureInfo.InvariantCulture,
                $"{Num(q.Left - bulge)} {Num(q.Top)} {Num(q.Left - bulge)} {Num(q.Bottom)} {Num(q.Left)} {Num(q.Bottom)} c\n");
            sb.Append("f\n");
        }

        var multiply = new PdfDictionary();
        multiply.SetName("Type", "ExtGState");
        multiply.SetName("BM", "Multiply");
        var extGState = new PdfDictionary();
        extGState["GS0"] = multiply;
        var resources = new PdfDictionary();
        resources["ExtGState"] = extGState;

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(rect.Left, rect.Bottom, rect.Right, rect.Top);
        stream["Resources"] = resources;
        return stream;
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for an Ink annotation
    /// (§12.5.5 appearance streams). Each polyline is stroked with
    /// m/l…S in the annotation color at the /BS width, with round line
    /// caps and joins — the conventional freehand-pen look. The stream
    /// draws in a local space whose <c>/BBox</c> is <c>[0 0 w h]</c>
    /// (points translated by the /Rect origin); viewers map that box onto
    /// the annotation's <c>/Rect</c>. Fully self-contained: paths only.
    /// </summary>
    internal static PdfStream BuildInkAppearanceStream(
        PdfRectangle rect,
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes,
        (double R, double G, double B) stroke,
        double borderWidth)
    {
        double ox = rect.Left;
        double oy = rect.Bottom;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(stroke.R)} {Num(stroke.G)} {Num(stroke.B)} RG\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n");
        sb.Append("1 J\n1 j\n"); // round caps and joins — freehand pen look

        foreach (var polyline in strokes)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(polyline[0].X - ox)} {Num(polyline[0].Y - oy)} m\n");
            for (int i = 1; i < polyline.Count; i++)
                sb.Append(CultureInfo.InvariantCulture, $"{Num(polyline[i].X - ox)} {Num(polyline[i].Y - oy)} l\n");
            sb.Append("S\n");
        }

        var streamObj = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        streamObj.SetName("Type", "XObject");
        streamObj.SetName("Subtype", "Form");
        streamObj.SetInt("FormType", 1);
        streamObj["BBox"] = PdfArray.FromRectangle(0, 0, rect.Width, rect.Height);
        streamObj["Resources"] = new PdfDictionary();
        return streamObj;
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a FreeText annotation
    /// (§12.5.5 appearance streams). Draws, in order: the /C background fill,
    /// the border (stroked in the text color at /BS /W), then the text as
    /// BT/Tf/Td/Tj lines — word-wrapped to the box width with real Helvetica
    /// advance widths and offset per line for /Q quadding. The stream's own
    /// /Resources carries the /Helv font dictionary so the appearance is
    /// self-contained; the /BBox clips any overflowing text.
    /// </summary>
    internal static PdfStream BuildFreeTextAppearanceStream(
        PdfDocument document,
        PdfRectangle rect,
        string text,
        double fontSize,
        (double R, double G, double B) textColor,
        PdfFreeTextQuadding quadding,
        double borderWidth,
        (double R, double G, double B)? background,
        PdfFont? embedded = null,
        string fontName = "Helv")
    {
        double w = rect.Width;
        double h = rect.Height;

        var sb = new StringBuilder();

        if (background is { } bg)
        {
            sb.Append(PdfAEdit.FillOp(document, bg.R, bg.G, bg.B)).Append('\n');
            sb.Append(CultureInfo.InvariantCulture, $"0 0 {Num(w)} {Num(h)} re f\n");
        }

        if (borderWidth > 0)
        {
            // Inset by half the stroke width so the border lies fully inside
            // the BBox; never so far that the rectangle inverts.
            double inset = Math.Min(borderWidth / 2, Math.Min(w, h) / 2 * 0.999);
            sb.Append(PdfAEdit.StrokeOp(document, textColor.R, textColor.G, textColor.B)).Append('\n');
            sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(inset)} {Num(inset)} {Num(w - 2 * inset)} {Num(h - 2 * inset)} re S\n");
        }

        // Text area inset: border plus a 2pt padding, matching what common
        // viewers leave around FreeText content.
        double pad = borderWidth + 2;
        double availableWidth = Math.Max(1, w - 2 * pad);

        var font = embedded ?? PdfFont.Helvetica(fontSize);
        var lines = WrapFreeTextLines(text, font, availableWidth);
        double leading = fontSize * 1.2;

        sb.Append("BT\n");
        sb.Append(CultureInfo.InvariantCulture, $"/{fontName} {Num(fontSize)} Tf\n");
        sb.Append(PdfAEdit.FillOp(document, textColor.R, textColor.G, textColor.B)).Append('\n');

        // First baseline sits one ascender below the top padding edge.
        double prevX = 0, prevY = 0;
        double baseline = h - pad - fontSize * 0.8;
        foreach (var line in lines)
        {
            if (baseline < -fontSize)
                break; // fully below the BBox — clipped anyway, stop emitting

            double lineWidth = font.MeasureWidth(line);
            double x = quadding switch
            {
                PdfFreeTextQuadding.Centered => pad + (availableWidth - lineWidth) / 2,
                PdfFreeTextQuadding.RightJustified => w - pad - lineWidth,
                _ => pad
            };
            sb.Append(CultureInfo.InvariantCulture, $"{Num(x - prevX)} {Num(baseline - prevY)} Td\n");
            sb.Append(font.EncodeString(line)).Append(" Tj\n");
            prevX = x;
            prevY = baseline;
            baseline -= leading;
        }

        sb.Append("ET\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);

        var fonts = new PdfDictionary();
        if (embedded != null)
            fonts[fontName] = document.AddIndirectObject(embedded.BuildFontDictionary(document));
        else
        {
            // Self-contained resources: the /Helv the /DA and the Tf refer to.
            var helv = new PdfDictionary();
            helv.SetName("Type", "Font");
            helv.SetName("Subtype", "Type1");
            helv.SetName("BaseFont", "Helvetica");
            helv.SetName("Encoding", "WinAnsiEncoding");
            fonts["Helv"] = document.AddIndirectObject(helv);
        }
        var resources = new PdfDictionary();
        resources["Font"] = fonts;
        stream["Resources"] = resources;

        return stream;
    }

    /// <summary>
    /// A note's icon (#2502): a sheet of yellow note paper with a folded top-right corner and
    /// three ruled lines, <see cref="PdfAnnotation.TextIconSize"/> square at the top-left of the
    /// /BBox, which is the /Rect's size so the appearance maps onto /Rect unscaled (§12.5.5). The
    /// same artwork the renderer draws for a note with no /AP (SkiaRenderer.RenderStickyNoteDefault).
    /// </summary>
    internal static PdfStream BuildTextIconAppearanceStream(PdfDocument document, PdfRectangle rect)
    {
        double w = rect.Width, h = rect.Height;
        double size = Math.Min(PdfAnnotation.TextIconSize, Math.Min(w, h));
        double fold = size * 0.3, bottom = h - size;
        var sb = new StringBuilder();
        sb.Append(PdfAEdit.FillOp(document, 1, 0.878, 0.4)).Append(' ')
            .Append(PdfAEdit.StrokeOp(document, 0.45, 0.395, 0.18)).Append(" 1 j\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(size * 0.06)} w\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"0 {Num(h)} m {Num(size - fold)} {Num(h)} l {Num(size)} {Num(h - fold)} l {Num(size)} {Num(bottom)} l 0 {Num(bottom)} l b\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"{Num(size - fold)} {Num(h)} m {Num(size - fold)} {Num(h - fold)} l {Num(size)} {Num(h - fold)} l S\n");
        for (var i = 0; i < 3; i++)
        {
            var y = h - size * (0.45 + 0.17 * i);
            sb.Append(CultureInfo.InvariantCulture, $"{Num(size * 0.2)} {Num(y)} m {Num(size * 0.8)} {Num(y)} l S\n");
        }

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);
        stream["Resources"] = new PdfDictionary();
        return stream;
    }

    /// <summary>
    /// Split text on explicit newlines, then greedily word-wrap each paragraph
    /// to <paramref name="maxWidth"/> points using real font advance widths.
    /// A single word wider than the box is hard-broken by characters.
    /// </summary>
    internal static List<string> WrapFreeTextLines(string text, PdfFont font, double maxWidth)
    {
        var result = new List<string>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (font.MeasureWidth(paragraph) <= maxWidth)
            {
                result.Add(paragraph);
                continue;
            }

            var current = new StringBuilder();
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = current.Length == 0 ? word : $"{current} {word}";
                if (font.MeasureWidth(candidate) <= maxWidth)
                {
                    current.Clear();
                    current.Append(candidate);
                    continue;
                }

                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }

                // Word alone still too wide: hard-break by characters.
                var piece = new StringBuilder();
                foreach (var ch in word)
                {
                    if (piece.Length > 0 && font.MeasureWidth(piece.ToString() + ch) > maxWidth)
                    {
                        result.Add(piece.ToString());
                        piece.Clear();
                    }
                    piece.Append(ch);
                }
                current.Append(piece);
            }

            if (current.Length > 0)
                result.Add(current.ToString());
        }

        return result;
    }

    /// <summary>
    /// Build the <c>/Rect</c>-and-<c>/AP /N</c> pair for an Underline/StrikeOut/
    /// Squiggly markup annotation: a single stroked line (Underline/StrikeOut)
    /// or a zig-zag (Squiggly) across the marked-up width.
    ///
    /// <para><c>rect</c> is the marked-up text's own cell — <c>rect.Bottom</c> IS
    /// the baseline (see the caller's remark). StrikeOut draws through the
    /// visual middle of that cell, unchanged. Underline and Squiggly draw
    /// BELOW the baseline — grown out of the cell, not "12% up from the
    /// bottom" of it, which is 12% up from the baseline, i.e. through the
    /// lower strokes of the letters, reading as a second strikeout. The
    /// returned rect is padded down to hold that line without the Form
    /// XObject's own BBox clipping it.</para>
    /// </summary>
    internal static (PdfRectangle Rect, PdfStream Stream) BuildTextMarkupAppearance(
        PdfRectangle rect, string subtype, (double R, double G, double B) color)
    {
        bool belowBaseline = subtype is "Underline" or "Squiggly";
        double pad = belowBaseline ? Math.Max(1.0, rect.Height * 0.15) : 0;
        var apRect = belowBaseline
            ? new PdfRectangle(rect.Left, rect.Bottom - pad, rect.Right, rect.Top)
            : rect;

        double w = apRect.Width;
        double h = apRect.Height;
        double lineWidth = Math.Max(0.5, rect.Height * 0.06);

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} RG\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(lineWidth)} w\n");

        // Below-baseline placement, measured from the padded band (0 at
        // apRect.Bottom = rect.Bottom - pad); through-the-cell placement is
        // measured from the unpadded cell (0 at rect.Bottom == apRect.Bottom).
        double y = subtype switch
        {
            "StrikeOut" => rect.Height * 0.45,
            _ /* Underline, Squiggly */ => pad * 0.4,
        };

        if (subtype == "Squiggly")
        {
            double amplitude = Math.Max(1, rect.Height * 0.06);
            double period = Math.Max(2, rect.Height * 0.18);
            sb.Append(CultureInfo.InvariantCulture, $"0 {Num(y)} m\n");
            bool up = true;
            int emitted = 0;
            for (double x = period; x <= w + period && emitted < 200; x += period, emitted++)
            {
                double sy = y + (up ? amplitude : -amplitude);
                sb.Append(CultureInfo.InvariantCulture, $"{Num(Math.Min(x, w))} {Num(sy)} l\n");
                up = !up;
            }
            if (emitted == 0)
                sb.Append(CultureInfo.InvariantCulture, $"{Num(w)} {Num(y)} l\n");
            sb.Append("S\n");
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"0 {Num(y)} m\n{Num(w)} {Num(y)} l\nS\n");
        }

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);
        stream["Resources"] = new PdfDictionary();
        return (apRect, stream);
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a Line/Arrow annotation. The
    /// stream draws in a local space whose <c>/BBox</c> is <c>[0 0 w h]</c>
    /// (points translated by the /Rect origin), strokes the line itself, then
    /// appends a triangular arrowhead at each end whose <c>/LE</c> style is
    /// not "None".
    /// </summary>
    internal static PdfStream BuildLineAppearanceStream(
        PdfRectangle rect,
        double x1, double y1, double x2, double y2,
        (double R, double G, double B) color,
        double lineWidth,
        string startLineEnding,
        string endLineEnding,
        double headSize)
    {
        double ox = rect.Left, oy = rect.Bottom;
        double lx1 = x1 - ox, ly1 = y1 - oy, lx2 = x2 - ox, ly2 = y2 - oy;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} RG\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} rg\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(lineWidth)} w\n1 J\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(lx1)} {Num(ly1)} m\n{Num(lx2)} {Num(ly2)} l\nS\n");

        double dx = lx2 - lx1, dy = ly2 - ly1;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double ux = len > 0 ? dx / len : 1, uy = len > 0 ? dy / len : 0;

        if (endLineEnding != "None")
            AppendArrowHead(sb, lx2, ly2, ux, uy, endLineEnding, headSize);
        if (startLineEnding != "None")
            AppendArrowHead(sb, lx1, ly1, -ux, -uy, startLineEnding, headSize);

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, rect.Width, rect.Height);
        stream["Resources"] = new PdfDictionary();
        return stream;
    }

    /// <summary>
    /// Append a triangular arrowhead at (tipX,tipY) pointing along the unit
    /// direction (dirX,dirY) — the line's own direction for an end-of-line
    /// head, or its negation for a start-of-line head. "ClosedArrow" fills
    /// the triangle; "OpenArrow" strokes just the two wings (open at the
    /// base, per the ISO 32000-2 Table 179 line-ending gallery).
    /// </summary>
    private static void AppendArrowHead(
        StringBuilder sb, double tipX, double tipY, double dirX, double dirY, string style, double size)
    {
        double px = -dirY, py = dirX; // perpendicular to the direction
        double wingSpread = size * 0.4;

        double baseX = tipX - dirX * size, baseY = tipY - dirY * size;
        double leftX = baseX + px * wingSpread, leftY = baseY + py * wingSpread;
        double rightX = baseX - px * wingSpread, rightY = baseY - py * wingSpread;

        if (style == "ClosedArrow")
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(tipX)} {Num(tipY)} m\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(leftX)} {Num(leftY)} l\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(rightX)} {Num(rightY)} l\n");
            sb.Append("h\nB\n");
        }
        else // OpenArrow
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(leftX)} {Num(leftY)} m\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(tipX)} {Num(tipY)} l\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(rightX)} {Num(rightY)} l\nS\n");
        }
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a Polygon/PolyLine annotation
    /// — a single path visiting every vertex in order, closed with <c>h</c>
    /// for Polygon, left open for PolyLine.
    /// </summary>
    internal static PdfStream BuildPolyAppearanceStream(
        PdfRectangle rect,
        IReadOnlyList<(double X, double Y)> vertices,
        bool isClosed,
        (double R, double G, double B) stroke,
        (double R, double G, double B)? interior,
        double borderWidth)
    {
        double ox = rect.Left, oy = rect.Bottom;
        var sb = new StringBuilder();
        if (interior is { } ic)
            sb.Append(CultureInfo.InvariantCulture, $"{Num(ic.R)} {Num(ic.G)} {Num(ic.B)} rg\n");
        if (borderWidth > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(stroke.R)} {Num(stroke.G)} {Num(stroke.B)} RG\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n1 j\n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"{Num(vertices[0].X - ox)} {Num(vertices[0].Y - oy)} m\n");
        for (int i = 1; i < vertices.Count; i++)
            sb.Append(CultureInfo.InvariantCulture, $"{Num(vertices[i].X - ox)} {Num(vertices[i].Y - oy)} l\n");
        if (isClosed)
            sb.Append("h\n");

        sb.Append(interior != null
            ? (borderWidth > 0 ? "B\n" : "f\n")
            : "S\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, rect.Width, rect.Height);
        stream["Resources"] = new PdfDictionary();
        return stream;
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a standard-name Stamp: a
    /// stroked border plus the stamp name as bold Helvetica, sized to fit the
    /// box (bounded by both width and height) and centered.
    /// </summary>
    internal static PdfStream BuildStampAppearanceStream(
        PdfDocument document, PdfRectangle rect, string label, (double R, double G, double B) color)
    {
        double w = rect.Width, h = rect.Height;
        double borderWidth = Math.Max(1, Math.Min(w, h) * 0.04);
        double inset = borderWidth / 2;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} RG\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(inset)} {Num(inset)} {Num(w - 2 * inset)} {Num(h - 2 * inset)} re S\n");

        var unitFont = PdfFont.HelveticaBold(1);
        double widthAt1 = Math.Max(0.001, unitFont.MeasureWidth(label));
        double fontSizeByWidth = (w * 0.85) / widthAt1;
        double fontSizeByHeight = h * 0.4;
        double fontSize = Math.Max(4, Math.Min(fontSizeByWidth, fontSizeByHeight));
        var sized = PdfFont.HelveticaBold(fontSize);
        double textWidth = sized.MeasureWidth(label);
        double x = Math.Max(0, (w - textWidth) / 2);
        double y = h / 2 - fontSize * 0.35;

        sb.Append("BT\n");
        sb.Append(CultureInfo.InvariantCulture, $"/HelvB {Num(fontSize)} Tf\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} rg\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(x)} {Num(y)} Td\n");
        sb.Append(sized.EncodeString(label)).Append(" Tj\n");
        sb.Append("ET\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);

        var helvBold = new PdfDictionary();
        helvBold.SetName("Type", "Font");
        helvBold.SetName("Subtype", "Type1");
        helvBold.SetName("BaseFont", "Helvetica-Bold");
        helvBold.SetName("Encoding", "WinAnsiEncoding");

        var fonts = new PdfDictionary();
        fonts["HelvB"] = document.AddIndirectObject(helvBold);
        var resources = new PdfDictionary();
        resources["Font"] = fonts;
        stream["Resources"] = resources;

        return stream;
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a custom image Stamp: an
    /// uncompressed DeviceRGB Image XObject, drawn full-bleed into the
    /// <c>/BBox</c> via the standard <c>cx 0 0 cy 0 0 cm /Im0 Do</c> unit-square
    /// mapping (§8.9.5.2).
    /// </summary>
    internal static PdfStream BuildImageStampAppearanceStream(
        PdfDocument document, PdfRectangle rect, byte[] rgbPixels, int pixelWidth, int pixelHeight,
        byte[]? alphaPixels = null)
    {
        double w = rect.Width, h = rect.Height;

        var imageRef = PdfImageXObject.AddRgb(document, rgbPixels, pixelWidth, pixelHeight, alphaPixels);

        var sb = new StringBuilder();
        sb.Append("q\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(w)} 0 0 {Num(h)} 0 0 cm\n");
        sb.Append("/Im0 Do\n");
        sb.Append("Q\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);

        var xobjects = new PdfDictionary();
        xobjects["Im0"] = imageRef;
        var resources = new PdfDictionary();
        resources["XObject"] = xobjects;
        stream["Resources"] = resources;

        return stream;
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a Square or Circle annotation
    /// (§12.5.5 appearance streams). The stream draws in a local space whose
    /// <c>/BBox</c> is <c>[0 0 w h]</c>; viewers map that box onto the
    /// annotation's <c>/Rect</c>. Geometry is inset by half the border width so
    /// the stroke lies fully inside the BBox and nothing is clipped away.
    /// </summary>
    internal static PdfStream BuildShapeAppearanceStream(
        PdfRectangle rect,
        bool isEllipse,
        (double R, double G, double B) stroke,
        (double R, double G, double B)? interior,
        double borderWidth)
    {
        double w = rect.Width;
        double h = rect.Height;

        // Inset the path by half the stroke width, but never so far that the
        // shape inverts — an oversized border degrades gracefully instead of
        // producing a negative-extent rectangle.
        double inset = Math.Min(borderWidth / 2, Math.Min(w, h) / 2 * 0.999);

        var sb = new StringBuilder();
        if (interior is { } ic)
            sb.Append(CultureInfo.InvariantCulture, $"{Num(ic.R)} {Num(ic.G)} {Num(ic.B)} rg\n");
        if (borderWidth > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(stroke.R)} {Num(stroke.G)} {Num(stroke.B)} RG\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n");
        }

        if (isEllipse)
            AppendEllipsePath(sb, inset, inset, w - inset, h - inset);
        else
            sb.Append(CultureInfo.InvariantCulture, $"{Num(inset)} {Num(inset)} {Num(w - 2 * inset)} {Num(h - 2 * inset)} re\n");

        // Paint operator: fill+stroke, fill only, or stroke only.
        sb.Append(interior != null
            ? (borderWidth > 0 ? "B\n" : "f\n")
            : "S\n");

        var stream = new PdfStream(Encoding.ASCII.GetBytes(sb.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(0, 0, w, h);
        stream["Resources"] = new PdfDictionary();
        return stream;
    }

    /// <summary>
    /// Append a four-arc cubic Bézier approximation of the ellipse inscribed
    /// in the box (x0,y0)–(x1,y1), closed with <c>h</c>. Standard circle
    /// constant κ = 4(√2−1)/3 ≈ 0.5523 — the same approximation every PDF
    /// producer uses; the radial error is under 0.02% of the radius.
    /// </summary>
    private static void AppendEllipsePath(
        StringBuilder sb, double x0, double y0, double x1, double y1)
    {
        const double Kappa = 0.5522847498307936;
        double cx = (x0 + x1) / 2;
        double cy = (y0 + y1) / 2;
        double rx = (x1 - x0) / 2;
        double ry = (y1 - y0) / 2;
        double ox = rx * Kappa;
        double oy = ry * Kappa;

        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx + rx)} {Num(cy)} m\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx + rx)} {Num(cy + oy)} {Num(cx + ox)} {Num(cy + ry)} {Num(cx)} {Num(cy + ry)} c\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx - ox)} {Num(cy + ry)} {Num(cx - rx)} {Num(cy + oy)} {Num(cx - rx)} {Num(cy)} c\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx - rx)} {Num(cy - oy)} {Num(cx - ox)} {Num(cy - ry)} {Num(cx)} {Num(cy - ry)} c\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(cx + ox)} {Num(cy - ry)} {Num(cx + rx)} {Num(cy - oy)} {Num(cx + rx)} {Num(cy)} c\n");
        sb.Append("h\n");
    }

    private static string Num(double value) => PdfNumberFormatter.Format(value);
}

