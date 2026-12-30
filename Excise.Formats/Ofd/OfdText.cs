using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Excise.Content;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>
/// Text objects. A glyph that the document names by number is drawn from the embedded font and stands for
/// the characters the document gives it, so searching and copying read the document's own text.
/// </summary>
internal sealed class OfdText(PdfDocument document, OfdPackage package)
{
    /// <summary>The width of the line around letters that are made bold, in em.</summary>
    private const double BoldStroke = 0.02;

    /// <summary>The widest outline of letters whose document states no width, in em.</summary>
    private const double MaxOutline = 0.04;

    /// <summary>How far slanted letters lean: 12 degrees.</summary>
    private const double Slant = 0.2126;

    private const int BoldWeight = 600;

    /// <summary>How far letters may reach out of their box, in ems.</summary>
    private const double BoxMargin = 0.25;

    private readonly Dictionary<XElement, PackageFont.Family?> _embedded = [];

    /// <summary>Fonts that number their characters themselves, whose document counts glyphs instead.</summary>
    private readonly HashSet<PackageFont.Family> _countsGlyphs = [];

    /// <summary>The glyph numbers that a page's text gives, by the font's number.</summary>
    private (XElement Page, ILookup<string?, int> Glyphs)? _page;

    private readonly Dictionary<(XElement? Font, bool Bold, bool Italic), OfdSubstituteFont> _substitutes = [];

    /// <summary>How a run is shown: PDF's text rendering modes.</summary>
    private enum Mode { Fill, Stroke, FillAndStroke, Hidden, Clip = 7 }

    /// <param name="Glyph">Its number in the embedded font, when <paramref name="Letter"/> is null.</param>
    /// <param name="Letter">Its place in a substitute font.</param>
    /// <param name="X">The start of its baseline, in the text's own coordinates.</param>
    /// <param name="Y">See <paramref name="X"/>.</param>
    private readonly record struct Placed(int Glyph, OfdSubstituteFont.Letter? Letter, double X, double Y);

    /// <summary>Glyphs that together stand for a text; null when it is not known.</summary>
    private sealed record Cluster(string? Text, Placed[] Glyphs);

    /// <param name="Embedded">The font in the file; null for none.</param>
    /// <param name="Cids">The glyph for each number the document gives, when those are the font's own character numbers.</param>
    /// <param name="Substitute">The font for what <paramref name="Embedded"/> doesn't have.</param>
    /// <param name="MakeBold">The letters are made bold.</param>
    /// <param name="MakeItalic">The letters are slanted.</param>
    private sealed record Font(PackageFont.Family? Embedded, IReadOnlyDictionary<int, int>? Cids, OfdSubstituteFont Substitute, bool MakeBold, bool MakeItalic);

    /// <param name="Font">The fonts.</param>
    /// <param name="Size">The size in the stream's coordinates.</param>
    /// <param name="Axes">From a glyph's space, in em times <paramref name="Size"/>, to the stream's, without the position.</param>
    /// <param name="ToStream">From the text's own coordinates to the stream's.</param>
    private sealed record Run(Font Font, double Size, ContentTransform Axes, ContentTransform ToStream);

    /// <param name="element">A TextObject, or the Text of a clip.</param>
    /// <param name="style">Its style.</param>
    /// <param name="canvas">Where to draw.</param>
    /// <param name="data">From the text's own coordinates to the stream's.</param>
    /// <param name="box">The object's box in the stream, where the text ends; null for no end.</param>
    /// <param name="fill">What to fill the letters with; null for nothing.</param>
    /// <param name="stroke">What to draw their outlines with; null for nothing.</param>
    /// <param name="paint">Sets the paint and calls back, once or for each paint by itself.</param>
    public void Draw(XElement element, OfdStyle style, ContentCanvas canvas, ContentTransform data, PageBounds? box, OfdPaint? fill, OfdPaint? stroke,
        Action<OfdPaint?, OfdPaint?, Action<bool, bool>> paint)
    {
        if (Read(element, style, data) is not var (run, clusters))
            return;
        if (fill == null && stroke == null)
        {
            // Text that shows nothing, such as the text behind a scanned page, stays there to search.
            Show(run, clusters, canvas, Mode.Hidden);
            return;
        }
        // Real files have boxes that cut a comma's tail or a p's stem, so the text ends a little outside its
        // box, and only where a whole letter stands there.
        if (box?.Grow(run.Size * BoxMargin) is { } room && clusters.Any(c => c.Glyphs.Any(g => !room.Contains(Point(data, g)))))
            OfdPainter.Clip(canvas, room, ContentTransform.Identity);
        // Programs that outline letters to make them bold state no width, and the usual one would fill them in.
        var width = stroke == null ? run.Size * BoldStroke
            : style.Text("LineWidth") == null ? Math.Min(OfdPainter.DefaultLineWidth * Scale(data), run.Size * MaxOutline)
            : style.Number("LineWidth", 0) * Scale(data);
        if (stroke == null && run.Font.MakeBold)
            stroke = fill;
        paint(fill, stroke, (fills, strokes) =>
        {
            if (strokes)
                canvas.Write("w", Math.Round(width, 4));
            Show(run, clusters, canvas, fills && strokes ? Mode.FillAndStroke : fills ? Mode.Fill : Mode.Stroke);
        });
    }

    /// <summary>Draw next only inside the letters.</summary>
    /// <returns>False when there are none.</returns>
    public bool Clip(XElement element, OfdStyle style, ContentCanvas canvas, ContentTransform data)
    {
        if (Read(element, style, data) is not var (run, clusters))
            return false;
        Show(run, clusters, canvas, Mode.Clip);
        return true;
    }

    private static PageBounds Point(ContentTransform data, Placed glyph)
    {
        var (x, y) = data.TransformPoint(glyph.X, glyph.Y);
        return new PageBounds(x, y, x, y);
    }

    private static double Scale(ContentTransform m) => Math.Sqrt(Math.Abs(m.A * m.D - m.B * m.C));

    private (Run Run, List<Cluster> Clusters)? Read(XElement element, OfdStyle style, ContentTransform data)
    {
        var size = Math.Abs(element.Number("Size", 0));
        var scale = Scale(data);
        var stretch = element.Number("HScale", 1);
        if (size * scale == 0 || stretch <= 0 || !double.IsFinite(size * scale))
            return null;

        var font = FindFont(element, style);
        var clusters = Layout(element, font, size, stretch);
        if (clusters.Count == 0)
            return null;

        // Letters stand up, against the way y grows, and turn clockwise by the character direction.
        var (sin, cos) = Math.SinCos(element.Number("CharDirection", 0) * Math.PI / 180);
        var letters = new ContentTransform(stretch, 0, font.MakeItalic ? Slant : 0, -1, 0, 0).Multiply(new ContentTransform(cos, sin, -sin, cos, 0, 0));
        var axes = letters.Multiply(new ContentTransform(data.A / scale, data.B / scale, data.C / scale, data.D / scale, 0, 0));
        return (new Run(font, size * scale, axes, data), clusters);
    }

    // ── Layout ──────────────────────────────────────────────────────────────

    private static List<Cluster> Layout(XElement element, Font font, double size, double stretch)
    {
        var clusters = new List<Cluster>();
        var maps = new List<XElement>();
        double x = 0, y = 0;
        var (stepY, stepX) = Math.SinCos(element.Number("ReadDirection", 0) * Math.PI / 180);
        foreach (var child in element.Elements())
        {
            if (child.Name.LocalName == "CGTransform")
                maps.Add(child);
            if (child.Name.LocalName != "TextCode")
                continue;
            // A code without its own start uses the one before it.
            (x, y) = (child.Number("X", x), child.Number("Y", y));
            var characters = Characters(child.Value);
            var parts = Split(characters, maps, font);
            maps.Clear();

            double[] dx = OfdXml.Numbers(child.Text("DeltaX")), dy = OfdXml.Numbers(child.Text("DeltaY"));
            var glyphCount = parts.Sum(p => p.IsSubstitute ? 1 : p.Glyphs.Length);
            var isNatural = dx.Length == 0 && dy.Length == 0;
            // The distances are between glyphs. Where a ligature has fewer glyphs than characters, some
            // programs give one for each character.
            var countsCharacters = !isNatural && glyphCount < characters.Length && Math.Max(dx.Length, dy.Length) >= characters.Length - 1;
            double penX = x, penY = y;
            var index = 0;
            foreach (var (text, count, glyphs, isSubstitute) in parts)
            {
                var placed = new Placed[glyphs.Length];
                if (isSubstitute)
                {
                    // Letters in place of a ligature share the room the ligature had.
                    var (inX, inY) = (penX, penY);
                    for (var i = 0; i < glyphs.Length; i++)
                    {
                        placed[i] = new Placed(0, glyphs[i].Letter, inX, inY);
                        var advance = Width(font, glyphs[i]) / 1000 * size * stretch;
                        (inX, inY) = (inX + advance * stepX, inY + advance * stepY);
                    }
                    if (isNatural)
                        (penX, penY) = (inX, inY);
                    for (var steps = isNatural ? 0 : countsCharacters ? count : 1; steps > 0; steps--, index++)
                        (penX, penY) = (penX + At(dx, index), penY + At(dy, index));
                    clusters.Add(new Cluster(text, placed));
                    continue;
                }
                for (var i = 0; i < glyphs.Length; i++)
                {
                    placed[i] = new Placed(glyphs[i].Glyph, glyphs[i].Letter, penX, penY);
                    if (isNatural)
                    {
                        var advance = Width(font, glyphs[i]) / 1000 * size * stretch;
                        (penX, penY) = (penX + advance * stepX, penY + advance * stepY);
                    }
                    else
                    {
                        // The last glyph of a cluster takes what is left of its characters.
                        var steps = !countsCharacters ? 1 : i < glyphs.Length - 1 ? (i < count ? 1 : 0) : Math.Max(0, count - i);
                        for (; steps > 0; steps--, index++)
                            (penX, penY) = (penX + At(dx, index), penY + At(dy, index));
                    }
                }
                clusters.Add(new Cluster(text, placed));
            }
        }
        return clusters;

        // A list that is too short goes on with its last distance.
        static double At(double[] distances, int index) => distances.Length == 0 ? 0 : distances[Math.Min(index, distances.Length - 1)];
    }

    private static double Width(Font font, (int Glyph, OfdSubstituteFont.Letter? Letter) glyph) =>
        glyph.Letter?.Width ?? font.Embedded!.File.AdvanceEm(glyph.Glyph) * 1000;

    /// <summary>
    /// The characters of a TextCode. A line break after the opening tag, and the indent after it, only lay
    /// out the XML. "\0007" is a character that XML cannot hold.
    /// </summary>
    private static Rune[] Characters(string text)
    {
        if (text.Length > 0 && text[0] is '\r' or '\n')
            text = text.TrimStart();
        var end = text.LastIndexOfAny(['\r', '\n']);
        if (end >= 0 && text.AsSpan(end).IsWhiteSpace())
            text = text[..end].TrimEnd('\r', '\n');
        if (!text.Contains('\\'))
            return [.. text.EnumerateRunes()];

        var characters = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 4 < text.Length
                && ushort.TryParse(text.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) && code < 0x20)
            {
                characters.Append((char)code);
                i += 4;
            }
            else
            {
                characters.Append(text[i]);
            }
        }
        return [.. characters.ToString().EnumerateRunes()];
    }

    /// <summary>The characters with their glyphs: those the document names, and for the others what the font has for them.</summary>
    private static List<(string? Text, int Characters, (int Glyph, OfdSubstituteFont.Letter? Letter)[] Glyphs, bool IsSubstitute)> Split(Rune[] characters, List<XElement> maps, Font font)
    {
        var parts = new List<(string?, int, (int, OfdSubstituteFont.Letter?)[], bool)>();
        var at = 0;
        foreach (var map in maps.OrderBy(m => m.Number("CodePosition", 0)))
        {
            var position = (int)map.Number("CodePosition", 0);
            var count = (int)Math.Clamp(map.Number("CodeCount", 1), 1, characters.Length + 1);
            var glyphs = OfdXml.Words(map.ChildText("Glyphs")).Select(w => int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out var g) ? g : 0).ToArray();
            if (position < at || position >= characters.Length || glyphs.Length == 0)
                continue;
            count = Math.Min(count, characters.Length - position);
            while (at < position)
                AddCharacter(characters[at++]);
            if (font.Embedded == null && glyphs.Length != count)
            {
                // Glyph numbers mean nothing in another font.
                var letters = characters[at..(at + count)];
                parts.Add((string.Concat(letters), count, [.. letters.Select(c => (0, (OfdSubstituteFont.Letter?)font.Substitute.Find(c)))], true));
                at += count;
                continue;
            }
            if (glyphs.Length == count)
            {
                for (var i = 0; i < count; i++)
                    AddGlyph(characters[at++], glyphs[i]);
                continue;
            }
            parts.Add((string.Concat(characters[at..(at + count)]), count, [.. glyphs.Select(g => (Known(g), (OfdSubstituteFont.Letter?)null))], false));
            at += count;
        }
        while (at < characters.Length)
            AddCharacter(characters[at++]);
        return parts;

        int Known(int glyph) => font.Embedded?.File is not { } file ? 0
            : font.Cids is { } cids ? cids.GetValueOrDefault(glyph)
            : glyph < file.Font.GlyphCount ? glyph : 0;

        void AddGlyph(Rune character, int glyph)
        {
            glyph = Known(glyph);
            if (glyph == 0)
            {
                AddCharacter(character);
                return;
            }
            parts.Add((Text(character, glyph), 1, [(glyph, null)], false));
        }

        void AddCharacter(Rune character)
        {
            var glyph = font.Embedded?.File.Font is not { } file ? 0
                : file.GidForCodepoint(character.Value) is > 0 and var found ? found
                : file.HasSymbolCmap && character.Value < 0x100 ? file.GidForSymbolByte(character.Value) : 0;
            parts.Add(glyph > 0
                ? (character.ToString(), 1, [(glyph, null)], false)
                : (Rune.IsControl(character) ? null : character.ToString(), 1, [(0, font.Substitute.Find(Rune.IsControl(character) ? new Rune(' ') : character))], false));
        }

        // "¤" stands for a character the program did not know. The font can know it.
        string? Text(Rune character, int glyph) =>
            character.Value != 0xA4 ? Rune.IsControl(character) ? null : character.ToString()
            : font.Embedded!.File.Font.GlyphToCodepoint.TryGetValue(glyph, out var known) && Rune.IsValid(known) ? char.ConvertFromUtf32(known) : null;
    }

    // ── Writing ─────────────────────────────────────────────────────────────

    private static void Show(Run run, List<Cluster> clusters, ContentCanvas canvas, Mode mode)
    {
        canvas.Write("BT");
        if (mode != Mode.Fill)
            canvas.Write("Tr", (int)mode);
        // Most runs need one font. One that uses a glyph for two texts changes font between clusters.
        var uses = clusters.SelectMany(Uses).ToList();
        var whole = uses.Count == 0 || PackageFont.Conflicts(uses) ? null : run.Font.Embedded!.For(uses);
        var line = new Line(run, canvas);
        foreach (var cluster in clusters)
        {
            var own = whole;
            if (own == null && Uses(cluster).ToList() is { Count: > 0 } few)
                own = run.Font.Embedded!.For(few);
            // Not one glyph for one text: the text is stated once for all of them.
            var isSpan = cluster is { Text.Length: > 0, Glyphs.Length: > 1 };
            if (isSpan)
            {
                line.End();
                canvas.WriteRaw($"/Span <</ActualText <FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(cluster.Text!))}>>> BDC");
            }
            foreach (var glyph in cluster.Glyphs)
            {
                if (glyph.Letter is { } letter)
                    line.Add(letter.Font, letter.Code, letter.Width, glyph);
                else
                    line.Add(own!.Reference, own.Code(glyph.Glyph).ToString("X4", CultureInfo.InvariantCulture), own.Width(glyph.Glyph), glyph);
            }
            if (isSpan)
            {
                line.End();
                canvas.Write("EMC");
            }
        }
        line.End();
        canvas.Write("ET");
        if (mode != Mode.Fill)
            canvas.Write("Tr", 0);

        static IEnumerable<(int, string?)> Uses(Cluster cluster) =>
            cluster.Glyphs.Where(g => g.Letter == null).Select(g => (g.Glyph, cluster.Glyphs.Length == 1 ? cluster.Text : null));
    }

    /// <summary>Glyphs on one baseline in one font, written as a TJ with the gaps between them.</summary>
    private sealed class Line(Run run, ContentCanvas canvas)
    {
        /// <summary>A jump of more than this many em starts again.</summary>
        private const double MaxGap = 2;

        private readonly StringBuilder _codes = new();
        private readonly ContentTransform _back = run.Axes.TryInvert(out var inverse) ? inverse : ContentTransform.Identity;
        private PdfReference? _font, _set;

        /// <summary>Where the next glyph falls, along and above the baseline, in em.</summary>
        private double _along, _above;
        private bool _inString;

        public void Add(PdfReference font, string code, double width, Placed glyph)
        {
            var (x, y) = run.ToStream.TransformPoint(glyph.X, glyph.Y);
            var (along, above) = _back.TransformPoint(x, y);
            (along, above) = (along / run.Size, above / run.Size);
            if (_font != font || Math.Abs(above - _above) > 0.001 || Math.Abs(along - _along) > MaxGap)
                End();
            if (_font == null)
            {
                (_font, _along, _above) = (font, along, above);
                if (_set != font)
                    canvas.WriteRaw($"{canvas.Name("Font", font)} {ContentCanvas.Text(Math.Round(run.Size, 4))} Tf");
                _set = font;
                canvas.Write("Tm", Round(run.Axes.A), Round(run.Axes.B), Round(run.Axes.C), Round(run.Axes.D), Math.Round(x, 4), Math.Round(y, 4));
            }

            var gap = Math.Round((_along - along) * 1000, 2);
            if (Math.Abs(gap) >= 0.05)
            {
                CloseString();
                _codes.Append(ContentCanvas.Text(gap)).Append(' ');
                _along -= gap / 1000;
            }
            if (!_inString)
                _codes.Append('<');
            _inString = true;
            _codes.Append(code);
            _along += width / 1000;
        }

        private static double Round(double number) => Math.Round(number, 6);

        public void End()
        {
            if (_font == null)
                return;
            CloseString();
            canvas.WriteRaw($"[{_codes}] TJ");
            _codes.Clear();
            _font = null;
        }

        private void CloseString()
        {
            if (_inString)
                _codes.Append("> ");
            _inString = false;
        }
    }

    // ── Fonts ───────────────────────────────────────────────────────────────

    private Font FindFont(XElement element, OfdStyle style)
    {
        var resource = style.Resources.Find("Font", element.Text("Font"));
        var font = resource?.Element;
        var name = $"{font.Text("FontName")} {font.Text("FamilyName")}";
        var isBold = font.Flag("Bold", false) || name.Contains("bold", StringComparison.OrdinalIgnoreCase) || name.Contains("black", StringComparison.OrdinalIgnoreCase)
            || name.Contains("heavy", StringComparison.OrdinalIgnoreCase);
        var isItalic = font.Flag("Italic", false);
        bool wantsBold = element.Number("Weight", 400) >= BoldWeight, wantsItalic = element.Flag("Italic", false);

        var embedded = resource == null ? null : Embedded(resource);
        var key = (font, isBold || wantsBold, isItalic || wantsItalic);
        if (!_substitutes.TryGetValue(key, out var substitute))
            _substitutes[key] = substitute = new OfdSubstituteFont(document, font, key.Item2, key.Item3);
        var makesBold = embedded != null ? wantsBold && !isBold && !embedded.File.Font.IsBold : key.Item2 && !substitute.IsStandard;
        var makesItalic = embedded != null ? wantsItalic && !isItalic && !embedded.File.Font.IsItalic : key.Item3 && !substitute.IsStandard;
        return new Font(embedded, embedded == null ? null : Cids(embedded, element), substitute, makesBold, makesItalic);
    }

    /// <summary>
    /// Where a font numbers its characters itself, many programs write those numbers, and others write the glyphs'
    /// places in the font. The two differ in a font cut down to what the document uses. They are places when every
    /// number on the page is one and the font lacks a character with one of them.
    /// </summary>
    private IReadOnlyDictionary<int, int>? Cids(PackageFont.Family family, XElement text)
    {
        if (family.File.CidToGlyph is not { } cids || _countsGlyphs.Contains(family))
            return null;
        var root = text.AncestorsAndSelf().Last();
        if (_page?.Page != root)
        {
            _page = (root, root.Descendants().Where(e => e.Name.LocalName == "Glyphs")
                .SelectMany(e => OfdXml.Words(e.Value).Select(w => (Font: e.Parent?.Parent.Text("Font"), Number: w)))
                .Where(g => int.TryParse(g.Number, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                .Distinct().ToLookup(g => g.Font, g => int.Parse(g.Number, CultureInfo.InvariantCulture)));
        }
        var numbers = _page.Value.Glyphs[text.Text("Font")];
        if (numbers.All(cids.ContainsKey) || !numbers.All(n => n < family.File.Font.GlyphCount))
            return cids;
        _countsGlyphs.Add(family);
        return null;
    }

    private PackageFont.Family? Embedded(OfdResource resource)
    {
        if (_embedded.TryGetValue(resource.Element, out var known))
            return known;
        PackageFont.Family? family = null;
        if (package.Find(resource.Part, resource.Element.ChildText("FontFile"), resource.Folder) is { } part)
        {
            try
            {
                family = new PackageFont.Family(document, OfdFontFile.Read(package.Read(part), part, resource.Element.Text("FontName") ?? ""));
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
            {
                // Its text is drawn in a substitute.
            }
        }
        return _embedded[resource.Element] = family;
    }

    /// <summary>Write the fonts, once every use of them is known.</summary>
    public void Finish()
    {
        foreach (var family in _embedded.Values)
            family?.Finish();
        foreach (var substitute in _substitutes.Values)
            substitute.Finish();
    }
}
