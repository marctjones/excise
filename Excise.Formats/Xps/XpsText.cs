using System.Text;
using System.Xml.Linq;
using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Formats.Shared;

namespace Excise.Formats.Xps;

/// <summary>Draws Glyphs elements: every glyph where XPS puts it, in the document's own fonts.</summary>
internal sealed class XpsText(PdfDocument document, ZipPackage package, XpsPainter painter)
{
    /// <summary>The slant of simulated italics, as the tangent of 20 degrees.</summary>
    private const double ItalicSlant = 0.36397;

    /// <summary>The line drawn around a glyph to simulate bold, in em, and how much wider that makes it (ECMA-388, 12.1.5).</summary>
    private const double BoldStroke = 0.02;

    private readonly Dictionary<(string Part, int Face), PackageFont.Family?> _fonts = [];

    /// <summary>One glyph and where its origin goes, along the baseline to the right and up from it, in em.</summary>
    private readonly record struct Placed(int Glyph, double X, double Up, double Width, string? Text);

    public void Finish()
    {
        foreach (var family in _fonts.Values)
            family?.Finish();
    }

    /// <returns>About where the text is.</returns>
    public PageBounds Draw(XElement element, XpsScope scope, ContentCanvas canvas, double opacity)
    {
        var size = MarkupNumbers.Number(element, "FontRenderingEmSize", 0);
        if (size <= 0 || XpsBrush.Read(XpsMarkup.Property(element, "Fill", scope)) is not { } fill)
            return PageBounds.Empty;
        double x = MarkupNumbers.Number(element, "OriginX", 0), y = MarkupNumbers.Number(element, "OriginY", 0);
        if (Font((string?)element.Attribute("FontUri"), scope) is not { } family)
            return DrawWithoutFont(element, fill, canvas, opacity, size, x, y);

        var style = (string?)element.Attribute("StyleSimulations") ?? "";
        var isSideways = (string?)element.Attribute("IsSideways") is "true" or "1";
        var isRightToLeft = !isSideways && (int)MarkupNumbers.Number(element, "BidiLevel", 0) % 2 != 0;
        var run = new Run(family, size, x, y, isSideways, IsBold: style.StartsWith("Bold", StringComparison.Ordinal),
            Slant: style.Contains("Italic", StringComparison.Ordinal) ? ItalicSlant : 0);
        var glyphs = XpsGlyphRun.Read(element, family.File.Font,
            glyph => (isSideways ? family.File.SidewaysEm(glyph).Advance : family.File.AdvanceEm(glyph)) + (run.IsBold ? BoldStroke : 0));
        if (run.IsBold)
        {
            // Half the line falls outside the glyph. Up and to the right by that much, its left and lower edges stay in place.
            var shift = size * BoldStroke / 2;
            run = run with { X = x + (isSideways ? -shift : shift), Y = y - shift };
        }
        if (glyphs.Count == 0)
            return PageBounds.Empty;

        var placed = Place(glyphs, run, isRightToLeft, out var length);
        var font = family.File.Font;
        double up = Math.Max(0.7, (double)font.Ascent / font.UnitsPerEm), down = Math.Max(0.2, Math.Abs((double)font.Descent / font.UnitsPerEm));
        var bounds = isSideways
            ? new PageBounds(x, y - size / 2, x + length * size, y + size / 2)
            : new PageBounds(isRightToLeft ? x - length * size : x, y - up * size, isRightToLeft ? x : x + length * size, y + down * size);

        painter.Paint(fill, canvas, bounds.Grow(size), opacity, fills: true, strokes: run.IsBold, target =>
        {
            target.Write("BT");
            if (run.IsBold)
            {
                target.Write("Tr", 2);
                target.Write("w", size * BoldStroke);
            }
            Show(placed, run, target);
            target.Write("ET");
        });
        return bounds;
    }

    private sealed record Run(PackageFont.Family Family, double Size, double X, double Y, bool IsSideways, bool IsBold, double Slant);

    /// <summary>The glyphs from left to right, which is how a PDF viewer expects them for either direction.</summary>
    private static List<Placed[]> Place(List<XpsGlyph> glyphs, Run run, bool isRightToLeft, out double length)
    {
        var clusters = new List<Placed[]>();
        double pen = 0;
        for (var i = 0; i < glyphs.Count;)
        {
            var count = 1;
            while (i + count < glyphs.Count && !glyphs[i + count].StartsCluster)
                count++;
            var cluster = new Placed[count];
            for (var j = 0; j < count; j++)
            {
                var glyph = glyphs[i + j];
                var width = run.Family.File.AdvanceEm(glyph.Index);
                cluster[j] = isRightToLeft
                    // The pen is at the right edge of the glyph, and offsets go left with the text.
                    ? new Placed(glyph.Index, -pen - glyph.Advance - glyph.OffsetAlong, glyph.OffsetUp, width, glyph.Text)
                    : new Placed(glyph.Index, pen + glyph.OffsetAlong, glyph.OffsetUp, width, glyph.Text);
                pen += glyph.Advance;
            }
            clusters.Add(cluster);
            i += count;
        }
        if (isRightToLeft)
        {
            clusters.Reverse();
            clusters.ForEach(Array.Reverse);
        }
        length = pen;
        return clusters;
    }

    private static void Show(List<Placed[]> clusters, Run run, ContentCanvas canvas)
    {
        // Most runs need one font. One that uses a glyph for two texts changes font between clusters.
        var uses = clusters.SelectMany(c => c).Select(g => (g.Glyph, g.Text)).ToList();
        var whole = PackageFont.Conflicts(uses) ? null : run.Family.For(uses);
        var line = new Line(run, canvas);
        foreach (var cluster in clusters)
        {
            var font = whole ?? run.Family.For([.. cluster.Select(g => (g.Glyph, g.Text))]);
            // More glyphs than characters: the text is stated once for all of them.
            var text = cluster.Any(g => g.Text == null) && cluster.Length > 1 ? string.Concat(cluster.Select(g => g.Text)) : "";
            if (text.Length > 0)
            {
                line.End();
                canvas.WriteRaw($"/Span <</ActualText <FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text))}>>> BDC");
            }
            foreach (var glyph in cluster)
                line.Add(font, glyph);
            if (text.Length > 0)
            {
                line.End();
                canvas.Write("EMC");
            }
        }
        line.End();
    }

    /// <summary>Glyphs on one baseline in one font, written as a TJ with the gaps between them.</summary>
    private sealed class Line(Run run, ContentCanvas canvas)
    {
        private readonly StringBuilder _codes = new();
        private PackageFont? _font, _set;
        private double _up, _at;
        private bool _inString;

        public void Add(PackageFont font, Placed glyph)
        {
            if (run.IsSideways)
            {
                End();
                AddSideways(font, glyph);
                return;
            }
            if (_font != font || _up != glyph.Up)
                End();
            if (_font == null)
            {
                (_font, _up, _at) = (font, glyph.Up, glyph.X);
                SetFont(font);
                canvas.Write("Tm", 1, 0, run.Slant, -1, run.X + glyph.X * run.Size, run.Y - glyph.Up * run.Size);
            }

            var gap = (_at - glyph.X) * 1000;
            if (Math.Abs(gap) >= 0.05)
            {
                CloseString();
                _codes.Append(ContentCanvas.Text(Math.Round(gap, 2))).Append(' ');
                _at -= Math.Round(gap, 2) / 1000;
            }
            if (!_inString)
                _codes.Append('<');
            _inString = true;
            _codes.Append(font.Code(glyph.Glyph).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            _at += font.Width(glyph.Glyph) / 1000;
        }

        public void End()
        {
            if (_font == null)
                return;
            CloseString();
            canvas.WriteRaw($"[{_codes}] TJ");
            _codes.Clear();
            _font = null;
        }

        /// <summary>A quarter turn to the left, its top centre on the origin.</summary>
        private void AddSideways(PackageFont font, Placed glyph)
        {
            SetFont(font);
            var top = run.Family.File.SidewaysEm(glyph.Glyph).Top;
            canvas.Write("Tm", 0, -1, -1, -run.Slant,
                run.X + (glyph.X + top) * run.Size, run.Y + (glyph.Width / 2 - glyph.Up) * run.Size);
            canvas.WriteRaw($"<{font.Code(glyph.Glyph):X4}> Tj");
        }

        private void SetFont(PackageFont font)
        {
            if (_set != font)
                canvas.WriteRaw($"{canvas.Name("Font", font.Reference)} {ContentCanvas.Text(run.Size)} Tf");
            _set = font;
        }

        private void CloseString()
        {
            if (_inString)
                _codes.Append("> ");
            _inString = false;
        }
    }

    // ── Fonts ───────────────────────────────────────────────────────────────

    private PackageFont.Family? Font(string? uri, XpsScope scope)
    {
        if (ZipPackage.Resolve(scope.Part, uri) is not { } part)
            return null;
        var face = PackageFontFile.FaceIndex(uri!);
        if (_fonts.TryGetValue((part, face), out var known))
            return known;
        PackageFont.Family? family = null;
        try
        {
            family = new PackageFont.Family(document, PackageFontFile.Read(package.Read(part), part, face));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            // Its text is drawn in a standard font.
        }
        return _fonts[(part, face)] = family;
    }

    /// <summary>The text in Helvetica, when its own font is missing or damaged. Letters outside Latin-1 become question marks.</summary>
    private PageBounds DrawWithoutFont(XElement element, XpsBrush fill, ContentCanvas canvas, double opacity, double size, double x, double y)
    {
        var text = (string?)element.Attribute("UnicodeString") ?? "";
        if (text.StartsWith("{}", StringComparison.Ordinal))
            text = text[2..];
        if (text.Length == 0)
            return PageBounds.Empty;
        var bounds = new PageBounds(x, y - size, x + text.Length * size / 2, y + size / 4);
        painter.Paint(fill, canvas, bounds.Grow(size), opacity, fills: true, strokes: false, target =>
        {
            target.WriteRaw($"BT {PageNote.HelveticaName(target, document)} {ContentCanvas.Text(size)} Tf");
            target.Write("Tm", 1, 0, 0, -1, x, y);
            target.WriteRaw($"<{Convert.ToHexString(Encoding.Latin1.GetBytes(text))}> Tj ET");
        });
        return bounds;
    }
}
