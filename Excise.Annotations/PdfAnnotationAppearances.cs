using System.Globalization;
using System.Text;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Objects.Primitives;

namespace Excise.Annotations;

/// <summary>
/// Draws comments as Form XObjects, the normal appearance (<c>/AP /N</c>) of
/// an annotation. <see cref="PdfAnnotationAuthoring"/> stays the one write
/// path onto a page's <c>/Annots</c> list, flags and dictionaries (#2823), and
/// <see cref="AnnotationLook"/> decides what a comment that brings no
/// appearance looks like (#2876); this type only draws. Signature appearances
/// stay in <c>SignatureAppearanceAuthoring</c>.
/// </summary>
internal static class PdfAnnotationAppearances
{
    /// <summary>
    /// How far a highlight's rounded ends reach past its quad: a fifth of the line's height, whatever its
    /// width. Measured (#1004) at 72 dpi on a 100 pt quad, ink past each end in px:
    /// <code>
    ///   quad height     8    10    20    40
    ///   mutool          2     2     4     8
    ///   pdftocairo      2     2     4     8
    ///   ghostscript     1     2     3     5
    ///   pdfbox          2     2     5     8
    ///   pdfium          0     0     0     0
    ///   height/5      1.6     2     4     8
    /// </code>
    /// </summary>
    internal static double HighlightOvershoot(MarkedLine line) => line.Cross * 0.2;

    /// <summary>What a Highlight of <paramref name="lines"/> covers, with its rounded ends.</summary>
    internal static PdfRectangle HighlightArea(IReadOnlyList<MarkedLine> lines)
    {
        var ends = lines.SelectMany(l => new[]
        {
            l.At(-HighlightOvershoot(l), 0), l.At(l.Along + HighlightOvershoot(l), l.Cross),
        }).ToList();
        return new(ends.Min(p => p.X), ends.Min(p => p.Y), ends.Max(p => p.X), ends.Max(p => p.Y));
    }

    private static PdfStream Form(StringBuilder content, PdfRectangle box)
    {
        var stream = new PdfStream(Encoding.ASCII.GetBytes(content.ToString()));
        stream.SetName("Type", "XObject");
        stream.SetName("Subtype", "Form");
        stream.SetInt("FormType", 1);
        stream["BBox"] = PdfArray.FromRectangle(box.Left, box.Bottom, box.Right, box.Top);
        stream["Resources"] = new PdfDictionary();
        return stream;
    }

    /// <summary>
    /// The normal appearance of a Highlight (#2503): each quad filled in /C with Multiply blending,
    /// so the text under it stays dark, and its ends bulged out by <see cref="HighlightOvershoot"/>.
    /// PDF 2.0 requires /AP on every Highlight (§12.5.2 Table 166). The form's /BBox is /Rect in page
    /// space, so the §12.5.5 mapping is the identity.
    /// </summary>
    internal static PdfStream BuildHighlightAppearanceStream(
        PdfRectangle rect, IReadOnlyList<MarkedLine> quads, (double R, double G, double B) color)
    {
        var sb = new StringBuilder();
        sb.Append("/GS0 gs\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} rg\n");
        foreach (var line in quads)
        {
            var q = line.Rect;
            // A cubic whose control points sit 4/3 of the overshoot out peaks at exactly the overshoot.
            if (line.IsVertical)
            {
                var rise = HighlightOvershoot(line) * 4.0 / 3.0;
                sb.Append(CultureInfo.InvariantCulture, $"{Num(q.Left)} {Num(q.Top)} m\n{Num(q.Left)} {Num(q.Bottom)} l\n");
                sb.Append(CultureInfo.InvariantCulture,
                    $"{Num(q.Left)} {Num(q.Bottom - rise)} {Num(q.Right)} {Num(q.Bottom - rise)} {Num(q.Right)} {Num(q.Bottom)} c\n");
                sb.Append(CultureInfo.InvariantCulture, $"{Num(q.Right)} {Num(q.Top)} l\n");
                sb.Append(CultureInfo.InvariantCulture,
                    $"{Num(q.Right)} {Num(q.Top + rise)} {Num(q.Left)} {Num(q.Top + rise)} {Num(q.Left)} {Num(q.Top)} c\n");
                sb.Append("f\n");
                continue;
            }
            var bulge = HighlightOvershoot(line) * 4.0 / 3.0;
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

        var stream = Form(sb, new PdfRectangle(rect.Left, rect.Bottom, rect.Right, rect.Top));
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
        double borderWidth,
        string dash = "")
    {
        double ox = rect.Left;
        double oy = rect.Bottom;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(stroke.R)} {Num(stroke.G)} {Num(stroke.B)} RG\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n");
        sb.Append(CapAndDash(dash)).Append("1 j\n"); // round caps and joins — freehand pen look

        foreach (var polyline in strokes)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(polyline[0].X - ox)} {Num(polyline[0].Y - oy)} m\n");
            // A single point still marks the page: with round caps, a line to itself is a dot (§8.5.3.2).
            for (int i = Math.Min(1, polyline.Count - 1); i < polyline.Count; i++)
                sb.Append(CultureInfo.InvariantCulture, $"{Num(polyline[i].X - ox)} {Num(polyline[i].Y - oy)} l\n");
            sb.Append("S\n");
        }

        return Form(sb, new PdfRectangle(0, 0, rect.Width, rect.Height));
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
    /// <param name="text">Null draws the box only.</param>
    /// <param name="font">One of the standard fonts; its name is the resource name.</param>
    /// <param name="fontResource">The font dictionary, or a reference to it.</param>
    internal static PdfStream BuildFreeTextAppearanceStream(
        PdfRectangle rect,
        string? text,
        PdfFont font,
        PdfObject fontResource,
        (double R, double G, double B) textColor,
        PdfFreeTextQuadding quadding,
        double borderWidth,
        (double R, double G, double B)? background,
        string dash = "")
    {
        double fontSize = font.Size;
        double w = rect.Width;
        double h = rect.Height;

        var sb = new StringBuilder();

        if (background is { } bg)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(bg.R)} {Num(bg.G)} {Num(bg.B)} rg\n");
            sb.Append(CultureInfo.InvariantCulture, $"0 0 {Num(w)} {Num(h)} re f\n");
        }

        if (borderWidth > 0)
        {
            // Inset by half the stroke width so the border lies fully inside
            // the BBox; never so far that the rectangle inverts.
            double inset = Math.Min(borderWidth / 2, Math.Min(w, h) / 2 * 0.999);
            sb.Append(CultureInfo.InvariantCulture, $"{Num(textColor.R)} {Num(textColor.G)} {Num(textColor.B)} RG\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n{dash}");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(inset)} {Num(inset)} {Num(w - 2 * inset)} {Num(h - 2 * inset)} re S\n");
        }

        if (string.IsNullOrEmpty(text))
            return Form(sb, new PdfRectangle(0, 0, w, h));

        // Text area inset: border plus a 2pt padding, matching what common
        // viewers leave around FreeText content.
        double pad = borderWidth + 2;
        double availableWidth = Math.Max(1, w - 2 * pad);

        var lines = WrapFreeTextLines(text, font, availableWidth);
        double leading = fontSize * 1.2;

        // The page renderer draws this without clipping it to the box, which is slow, so text that may stick out clips itself.
        if (pad < fontSize * 0.2 || h - pad - fontSize * 1.05 < leading * (lines.Count - 1)
            || lines.Exists(line => font.MeasureWidth(line) > availableWidth))
            sb.Append(CultureInfo.InvariantCulture, $"0 0 {Num(w)} {Num(h)} re W n\n");

        sb.Append("BT\n");
        sb.Append(CultureInfo.InvariantCulture, $"/{font.Name} {Num(fontSize)} Tf\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(textColor.R)} {Num(textColor.G)} {Num(textColor.B)} rg\n");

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

        var stream = Form(sb, new PdfRectangle(0, 0, w, h));

        stream["Resources"] = FontResources(font.Name, fontResource);
        return stream;
    }

    private static PdfDictionary FontResources(string name, PdfObject font) =>
        new() { ["Font"] = new PdfDictionary { [name] = font } };

    /// <summary>
    /// A note's icon (#2502): a sheet of yellow note paper with a folded top-right corner and
    /// three ruled lines, <see cref="PdfAnnotation.TextIconSize"/> square at the top-left of the
    /// /BBox, which is the /Rect's size so the appearance maps onto /Rect unscaled (§12.5.5). The
    /// outline is a darker shade of the paper, so a note in another color still looks coherent. The spec
    /// names the icon and says nothing about its artwork, so every /Name draws this one.
    /// </summary>
    internal static PdfStream BuildTextIconAppearanceStream(PdfRectangle rect, (double R, double G, double B)? color = null)
    {
        var paper = color ?? (1, 0.878, 0.4);
        double w = rect.Width, h = rect.Height;
        double size = Math.Min(PdfAnnotation.TextIconSize, Math.Min(w, h));
        // Half the outline inward, so the /BBox doesn't cut it.
        double line = size * 0.06, left = line / 2, right = size - left, top = h - left, bottom = h - right;
        double foldX = size * 0.7, foldY = h - size * 0.3;
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(paper.R)} {Num(paper.G)} {Num(paper.B)} rg ");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(paper.R * 0.45)} {Num(paper.G * 0.45)} {Num(paper.B * 0.45)} RG 1 j\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(line)} w\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"{Num(left)} {Num(top)} m {Num(foldX)} {Num(top)} l {Num(right)} {Num(foldY)} l {Num(right)} {Num(bottom)} l {Num(left)} {Num(bottom)} l b\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"{Num(foldX)} {Num(top)} m {Num(foldX)} {Num(foldY)} l {Num(right)} {Num(foldY)} l S\n");
        for (var i = 0; i < 3; i++)
        {
            var y = h - size * (0.45 + 0.17 * i);
            sb.Append(CultureInfo.InvariantCulture, $"{Num(size * 0.2)} {Num(y)} m {Num(size * 0.8)} {Num(y)} l S\n");
        }

        return Form(sb, new PdfRectangle(0, 0, w, h));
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
    /// Where the line of an underline, strikeout or squiggly goes, in the frame of the text it marks: up from
    /// the low edge of the marked box, whose height is <paramref name="cross"/>.
    /// </summary>
    internal readonly record struct MarkupLine(double Offset, double Width, double Amplitude, double Step, double Pad)
    {
        /// <summary>
        /// For the text Excise marks itself, whose box stands on the baseline (#1796): letter cells run from the
        /// baseline up, so an underline or squiggly has to draw BELOW the box, or it runs through the lower
        /// strokes of the letters and reads as a second strikeout. <see cref="Pad"/> is the room it takes there.
        /// </summary>
        internal static MarkupLine UnderBaseline(string subtype, double cross)
        {
            var pad = subtype == "StrikeOut" ? 0 : Math.Max(1.0, cross * 0.15);
            return new(subtype == "StrikeOut" ? cross * 0.45 : -pad * 0.6, Math.Max(0.5, cross * 0.06),
                Math.Max(1, cross * 0.06), Math.Max(2, cross * 0.18), pad);
        }

        /// <summary>
        /// For the text a file marks. Other programs start the box at the descenders, so the line goes inside
        /// it, where mutool, Ghostscript, PDFBox and PDFium draw it (rows <c>underline.with-color</c>,
        /// <c>strikeout.with-color</c> and <c>squiggly.with-color</c> of the synthesis policy).
        /// </summary>
        internal static MarkupLine InsideBox(string subtype, double cross)
        {
            var amplitude = Math.Clamp(cross * 0.08, 1, 3);
            return subtype == "Squiggly"
                ? new(cross * 0.16, Math.Clamp(cross * 0.06, 1, 2.5), amplitude, Math.Max(2, amplitude * 2), 0)
                : new(cross * (subtype == "StrikeOut" ? 0.5 : 0.12), Math.Clamp(cross * 0.08, 1, 3), 0, 0, 0);
        }
    }

    /// <summary>A line of marked text: its box, and the way the text reads, a quarter turn in user space.</summary>
    internal readonly record struct MarkedLine(PdfRectangle Rect, int DirX = 1, int DirY = 0)
    {
        internal bool IsVertical => DirX == 0;
        internal double Along => IsVertical ? Rect.Height : Rect.Width;
        internal double Cross => IsVertical ? Rect.Width : Rect.Height;

        /// <summary>The user-space point <paramref name="along"/> the text and <paramref name="up"/> from the box's low edge.</summary>
        internal (double X, double Y) At(double along, double up)
        {
            // "Down" in the text frame is the reading direction turned a quarter clockwise.
            int downX = DirY, downY = -DirX;
            var x = IsVertical ? (downX > 0 ? Rect.Right : Rect.Left) : DirX > 0 ? Rect.Left : Rect.Right;
            var y = IsVertical ? (DirY > 0 ? Rect.Bottom : Rect.Top) : downY > 0 ? Rect.Top : Rect.Bottom;
            return (x + along * DirX - up * downX, y + along * DirY - up * downY);
        }
    }

    /// <summary>
    /// The <c>/Rect</c> and <c>/AP /N</c> of an Underline, StrikeOut or Squiggly: a stroke along each line of
    /// text, on the text's own baseline side (#1984). It is drawn in user space with its BBox equal to
    /// <c>/Rect</c>, so the §12.5.5 mapping is the identity.
    /// </summary>
    /// <param name="cover">What <c>/Rect</c> has to cover besides the lines, if anything.</param>
    internal static (PdfRectangle Rect, PdfStream Stream) BuildTextMarkupAppearance(
        IReadOnlyList<MarkedLine> lines, string subtype, (double R, double G, double B) color,
        Func<string, double, MarkupLine> place, PdfRectangle? cover = null)
    {
        var path = new StringBuilder();
        var corners = new List<(double X, double Y)>();
        var width = 0.5;
        foreach (var line in lines)
        {
            var (offset, lineWidth, amplitude, step, pad) = place(subtype, line.Cross);
            var along = line.Along;
            width = Math.Max(width, lineWidth);
            foreach (var t in new[] { 0, along })
            {
                corners.Add(line.At(t, -pad));
                corners.Add(line.At(t, line.Cross));
            }

            void To(double t, double up, string op)
            {
                var (x, y) = line.At(t, up);
                path.Append(CultureInfo.InvariantCulture, $"{Num(x)} {Num(y)} {op}\n");
            }

            To(0, offset, "m");
            if (subtype == "Squiggly" && step > 0)
            {
                // A line too long for this many turns is not text.
                step = Math.Max(step, along / 1000);
                var up = true;
                for (var t = step; t <= along + step; t += step, up = !up)
                    To(Math.Min(t, along), offset + (up ? amplitude : -amplitude), "l");
            }
            else
            {
                To(along, offset, "l");
            }
            path.Append("S\n");
        }

        // A single line keeps its own width; several share the widest, so the lines match.
        path.Insert(0, string.Create(CultureInfo.InvariantCulture,
            $"{Num(color.R)} {Num(color.G)} {Num(color.B)} RG\n{Num(width)} w\n"));
        var rect = Around(corners, 0, cover);
        return (rect, Form(path, rect));
    }

    /// <summary>The box around these points, <paramref name="pad"/> wider on each side, that also covers <paramref name="cover"/>.</summary>
    internal static PdfRectangle Around(IReadOnlyList<(double X, double Y)> points, double pad, PdfRectangle? cover = null)
    {
        var box = new PdfRectangle(points.Min(p => p.X) - pad, points.Min(p => p.Y) - pad, points.Max(p => p.X) + pad, points.Max(p => p.Y) + pad);
        return cover is { } c
            ? new PdfRectangle(Math.Min(box.Left, c.Left), Math.Min(box.Bottom, c.Bottom), Math.Max(box.Right, c.Right), Math.Max(box.Top, c.Top))
            : box;
    }

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a Line/Arrow annotation. The
    /// stream draws in a local space whose <c>/BBox</c> is <c>[0 0 w h]</c>
    /// (points translated by the /Rect origin), strokes the line itself, then
    /// appends the ornament of each end whose <c>/LE</c> style is not "None".
    /// </summary>
    /// <param name="interior">Fills the closed endings; without it they are hollow (<c>/IC</c>, Table 178).</param>
    internal static PdfStream BuildLineAppearanceStream(
        PdfRectangle rect,
        double x1, double y1, double x2, double y2,
        (double R, double G, double B) color,
        double lineWidth,
        string startLineEnding,
        string endLineEnding,
        double headSize,
        (double R, double G, double B)? interior,
        double wing = 0.4,
        string dash = "")
    {
        double ox = rect.Left, oy = rect.Bottom;
        double lx1 = x1 - ox, ly1 = y1 - oy, lx2 = x2 - ox, ly2 = y2 - oy;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Num(color.R)} {Num(color.G)} {Num(color.B)} RG\n");
        if (interior is { } ic)
            sb.Append(CultureInfo.InvariantCulture, $"{Num(ic.R)} {Num(ic.G)} {Num(ic.B)} rg\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(lineWidth)} w\n{CapAndDash(dash)}");
        sb.Append(CultureInfo.InvariantCulture, $"{Num(lx1)} {Num(ly1)} m\n{Num(lx2)} {Num(ly2)} l\nS\n");

        double dx = lx2 - lx1, dy = ly2 - ly1;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double ux = len > 0 ? dx / len : 1, uy = len > 0 ? dy / len : 0;

        if (dash.Length > 0)
            sb.Append("[] 0 d\n");
        AppendLineEnding(sb, lx2, ly2, ux, uy, endLineEnding, headSize, wing, interior != null);
        AppendLineEnding(sb, lx1, ly1, -ux, -uy, startLineEnding, headSize, wing, interior != null);

        return Form(sb, new PdfRectangle(0, 0, rect.Width, rect.Height));
    }

    /// <summary>
    /// Append the ornament of a line's end at (x,y), where the line leaves in the unit direction
    /// (dirX,dirY): the ISO 32000-2 Table 179 gallery. An unknown style draws nothing, as "None" does.
    /// </summary>
    /// <param name="wing">Half the width of an arrowhead's base, as a part of its length.</param>
    private static void AppendLineEnding(
        StringBuilder sb, double x, double y, double dirX, double dirY, string style, double size, double wing, bool isFilled)
    {
        // Along the line's direction, and to its left, from the end point.
        void To(double along, double side, string op) => sb.Append(CultureInfo.InvariantCulture,
            $"{Num(x + dirX * along - dirY * side)} {Num(y + dirY * along + dirX * side)} {op}\n");
        var close = isFilled ? "h\nB\n" : "h\nS\n";
        var half = size / 2;
        switch (style)
        {
            case "ClosedArrow" or "RClosedArrow":
                var back = style == "ClosedArrow" ? -size : size;
                To(0, 0, "m");
                To(back, size * wing, "l");
                To(back, -size * wing, "l");
                sb.Append(close);
                break;
            case "OpenArrow" or "ROpenArrow":
                var behind = style == "OpenArrow" ? -size : size;
                To(behind, size * wing, "m");
                To(0, 0, "l");
                To(behind, -size * wing, "l");
                sb.Append("S\n");
                break;
            case "Butt":
                To(0, half, "m");
                To(0, -half, "l");
                sb.Append("S\n");
                break;
            case "Slash":
                // 30 degrees clockwise from the perpendicular.
                To(half * 0.5, half * 0.866, "m");
                To(-half * 0.5, -half * 0.866, "l");
                sb.Append("S\n");
                break;
            case "Square":
                To(-half, -half, "m");
                To(half, -half, "l");
                To(half, half, "l");
                To(-half, half, "l");
                sb.Append(close);
                break;
            case "Diamond":
                To(-half, 0, "m");
                To(0, -half, "l");
                To(half, 0, "l");
                To(0, half, "l");
                sb.Append(close);
                break;
            case "Circle":
                AppendEllipsePath(sb, x - half, y - half, x + half, y + half);
                sb.Append(isFilled ? "B\n" : "S\n");
                break;
        }
    }

    /// <summary>
    /// Round ends for a solid line. A dashed one keeps butt ends: round caps bleed each dash into the gap
    /// either side, which at a 3pt width closes a [6 3] pattern into a solid line.
    /// </summary>
    private static string CapAndDash(string dash) => dash.Length > 0 ? dash : "1 J\n";

    /// <summary>
    /// Build the <c>/AP /N</c> Form XObject for a Polygon/PolyLine annotation
    /// — a single path visiting every vertex in order, closed with <c>h</c>
    /// for Polygon, left open for PolyLine, whose ends can carry the ornaments of a line.
    /// </summary>
    internal static PdfStream BuildPolyAppearanceStream(
        PdfRectangle rect,
        IReadOnlyList<(double X, double Y)> vertices,
        bool isClosed,
        (double R, double G, double B) stroke,
        (double R, double G, double B)? interior,
        double borderWidth,
        string dash = "",
        (string Start, string End)? endings = null,
        double headSize = 0,
        double wing = 0.4)
    {
        double ox = rect.Left, oy = rect.Bottom;
        var sb = new StringBuilder();
        if (interior is { } ic)
            sb.Append(CultureInfo.InvariantCulture, $"{Num(ic.R)} {Num(ic.G)} {Num(ic.B)} rg\n");
        if (borderWidth > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{Num(stroke.R)} {Num(stroke.G)} {Num(stroke.B)} RG\n");
            sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n1 j\n{dash}");
        }

        sb.Append(CultureInfo.InvariantCulture, $"{Num(vertices[0].X - ox)} {Num(vertices[0].Y - oy)} m\n");
        for (int i = 1; i < vertices.Count; i++)
            sb.Append(CultureInfo.InvariantCulture, $"{Num(vertices[i].X - ox)} {Num(vertices[i].Y - oy)} l\n");
        if (isClosed)
            sb.Append("h\n");

        // An open path has no inside: /IC fills the endings of a PolyLine (§12.5.6.9).
        sb.Append(interior != null && endings == null
            ? (borderWidth > 0 ? "B\n" : "f\n")
            : "S\n");
        if (endings is { } ends && borderWidth > 0)
        {
            if (dash.Length > 0)
                sb.Append("[] 0 d\n");
            void End((double X, double Y) at, (double X, double Y) from, string style)
            {
                double dx = at.X - from.X, dy = at.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
                if (length > 0)
                    AppendLineEnding(sb, at.X - ox, at.Y - oy, dx / length, dy / length, style, headSize, wing, interior != null);
            }
            End(vertices[^1], vertices[^2], ends.End);
            End(vertices[0], vertices[1], ends.Start);
        }

        return Form(sb, new PdfRectangle(0, 0, rect.Width, rect.Height));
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

        var stream = Form(sb, new PdfRectangle(0, 0, w, h));

        stream["Resources"] = FontResources("HelvB", document.AddIndirectObject(sized.CreateFontDictionary()));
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

        var stream = Form(sb, new PdfRectangle(0, 0, w, h));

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
        double borderWidth,
        string dash = "")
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
            sb.Append(CultureInfo.InvariantCulture, $"{Num(borderWidth)} w\n{dash}");
        }

        if (isEllipse)
            AppendEllipsePath(sb, inset, inset, w - inset, h - inset);
        else
            sb.Append(CultureInfo.InvariantCulture, $"{Num(inset)} {Num(inset)} {Num(w - 2 * inset)} {Num(h - 2 * inset)} re\n");

        // Paint operator: fill+stroke, fill only, or stroke only.
        sb.Append(interior != null
            ? (borderWidth > 0 ? "B\n" : "f\n")
            : "S\n");

        return Form(sb, new PdfRectangle(0, 0, w, h));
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

