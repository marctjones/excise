using System.Collections.Generic;
using System.Linq;
using static Excise.Rendering.Tests.Differential.Conformance.Pdf20.Pdf20Fixture;
using Excise.TestSupport;

namespace Excise.Rendering.Tests.Differential.Conformance.Pdf20;

/// <summary>
/// One synthetic fixture per operator variant (#1709). The id is the join key
/// with <c>scripts/build-pdf20-conformance.py</c>: it must be a variant in that
/// script's <c>VARIANTS</c> catalogue (the build fails otherwise), and the
/// test's outcome becomes that row's render status.
///
/// <para><b>Every case is a pair.</b> <see cref="VariantCase.Variant"/> exercises
/// the variant; <see cref="VariantCase.Control"/> is what a renderer that
/// ignored it would show: <c>J:1</c> against <c>J:0</c>, a colour family against
/// the default black, a clip mode against no clip. The test refuses a case
/// whose control the reference renders like the variant, because such a case
/// passes when excise does nothing (the four "output unchanged" probes found on
/// 2026-12-18 were exactly that).</para>
///
/// <para><b>To add coverage</b>, add a case here under a catalogue id. A variant
/// the catalogue lists without a case stays <c>unknown</c> in the table.</para>
/// </summary>
internal static class OperatorVariantCases
{
    public sealed record VariantCase(string Id, byte[] Variant, byte[] Control);

    public static readonly IReadOnlyDictionary<string, VariantCase> All =
        TextRenderModes()
            .Concat(LineCaps()).Concat(LineJoins())
            .Concat(ColourFamilies("cs", Fill)).Concat(ColourFamilies("CS", Stroke))
            .Concat(Patterns("scn", Fill)).Concat(Patterns("SCN", Stroke))
            .Concat(ShadingTypes())
            .Concat(XObjectTypes())
            .Concat(FontTypes())
            .ToDictionary(c => c.Id);

    /// <summary>
    /// One case per operator that enumerates no values but has an effect a
    /// renderer can get wrong: the id is the operator, which
    /// <c>OPERATOR_PROBES</c> in the generator credits. Same pair discipline as
    /// <see cref="All"/>: the control is what a renderer ignoring the operator
    /// draws. Operators with no visual effect for any renderer to get wrong
    /// (<c>MP</c>, <c>DP</c>, <c>BX</c>, <c>EX</c>, <c>d0</c>, <c>ri</c>, <c>i</c>)
    /// have no case: a probe for them could only assert "output unchanged".
    /// Nor do <c>ID</c> and <c>EI</c>, which reach no renderer as operators.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, VariantCase> Probes =
        TextObjectAndSpacingProbes()
            .Concat(PathProbes())
            .Concat(Type3ColourProbe())
            .Concat(MarkedContentProbes())
            .Append(InlineImageProbe())
            .ToDictionary(c => c.Id);

    /// <summary>Operators whose variants are values of one operand. Each such
    /// variant must also render apart from every sibling, not only from its
    /// control: otherwise an excise that mapped one value onto another (mode 4
    /// drawn as mode 7) would pass both.</summary>
    public static readonly IReadOnlySet<string> OperandEnumerations = new HashSet<string> { "Tr", "J", "j" };

    // ── Tr: Table 104 ─────────────────────────────────────────────────────
    // An embedded TrueType H (no font substitution, so both references draw
    // the same outline), blue fill and red 6pt stroke. The clip modes then
    // paint green over the upper half of the page inside q/Q: green confined
    // to the glyph shows the clip, and the lower half still shows what the
    // mode painted, so fill-and-clip (4) and clip-only (7) differ.
    //
    // Tr:0 is the initial value (§9.3.6), so a renderer that ignores Tr
    // passes it. scripts/build-pdf20-conformance.py credits it only when a
    // non-default sibling matches too.

    private static IEnumerable<VariantCase> TextRenderModes()
    {
        var font = EmbeddedTrueType();
        static string Show(int mode, bool clipProbe) =>
            $"q 0 0 1 rg 1 0 0 RG 6 w BT /F0 160 Tf {mode} Tr 30 45 Td (H) Tj ET " +
            (clipProbe ? "0 1 0 rg 0 100 200 100 re f " : "") + "Q";
        // (mode, control): the control is the same mode family without the
        // effect under test.
        var pairs = new[] { (0, 3), (1, 3), (2, 1), (3, 0), (4, 0), (5, 1), (6, 2), (7, 3) };
        foreach (var (mode, control) in pairs)
        {
            bool clips = mode >= 4;
            yield return new($"Tr:{mode}",
                Page(Show(mode, clips), "/Font << /F0 5 0 R >>", font),
                Page(Show(control, clips), "/Font << /F0 5 0 R >>", font));
        }
    }

    // Object 5 is the font dictionary, 6 its descriptor, 7 the font program.
    private static string[] EmbeddedTrueType()
    {
        var (bytes, _, width) = Font("Excise.Fonts/Resources/StandardFonts/LiberationSans-Bold.ttf");
        return
        [
            $"<< /Type /Font /Subtype /TrueType /BaseFont /LiberationSans-Bold /FirstChar 72 /LastChar 72 " +
            $"/Widths [{width}] /Encoding /WinAnsiEncoding /FontDescriptor 6 0 R >>",
            Descriptor("LiberationSans-Bold", "/FontFile2 7 0 R"),
            HexStream($"/Length1 {bytes.Length}", bytes),
        ];
    }

    private static string Descriptor(string name, string file) =>
        $"<< /Type /FontDescriptor /FontName /{name} /Flags 32 /FontBBox [-500 -300 1500 1000] " +
        $"/ItalicAngle 0 /Ascent 900 /Descent -200 /CapHeight 700 /StemV 100 {file} >>";

    /// <summary>A tracked font program, the glyph id of H in it and its advance
    /// in 1/1000 em, read from the file so nothing is hand-copied.</summary>
    private static (byte[] Bytes, ushort Gid, int Width) Font(string repoPath)
    {
        var bytes = FontBytes(repoPath);
        var path = TestRepoLayout.FindFile(repoPath)!;
        // A glyph id of 0 would draw .notdef in every renderer and agree.
        using var typeface = SkiaSharp.SKTypeface.FromFile(path)
            ?? throw new System.InvalidOperationException($"Skia cannot read fixture font {repoPath}");
        var gids = typeface.GetGlyphs("H");
        if (gids.Length != 1 || gids[0] == 0)
            throw new System.InvalidOperationException($"fixture font {repoPath} has no glyph for H");
        using var font = new SkiaSharp.SKFont(typeface, 1000);
        var widths = font.GetGlyphWidths(gids);
        return (bytes, gids[0], (int)System.Math.Round(widths[0]));
    }

    private static byte[] FontBytes(string repoPath) =>
        System.IO.File.ReadAllBytes(TestRepoLayout.FindFile(repoPath)
            ?? throw new System.IO.FileNotFoundException($"fixture font {repoPath} not found"));

    // ── J: Table 53, j: Table 54 ──────────────────────────────────────────
    // Each fixture first sets a DIFFERENT value through an ExtGState (/LC,
    // /LJ), then the value under test with the operator. The control is the
    // ExtGState alone, which is exactly what an excise that ignored J or j
    // would draw. Value 0 is the initial state, and a preset equal to the
    // value would hide the operator too (found by mutation, 2026-12-18).

    private static IEnumerable<VariantCase> LineCaps()
    {
        static string Cap(string set) => $"/GS0 gs 0 G 40 w {set} 60 100 m 140 100 l S";
        foreach (int cap in new[] { 0, 1, 2 })
        {
            string gs = $"/ExtGState << /GS0 << /LC {(cap == 1 ? 2 : 1)} >> >>";
            yield return new($"J:{cap}", Page(Cap($"{cap} J"), gs), Page(Cap(""), gs));
        }
    }

    private static IEnumerable<VariantCase> LineJoins()
    {
        static string Join(string set) => $"/GS0 gs 0 G 40 w {set} 30 20 m 100 120 l 170 20 l S";
        foreach (int join in new[] { 0, 1, 2 })
        {
            string gs = $"/ExtGState << /GS0 << /LJ {(join == 1 ? 2 : 1)} >> >>";
            yield return new($"j:{join}", Page(Join($"{join} j"), gs), Page(Join(""), gs));
        }
    }

    // ── cs/CS: Table 61 colour space families ────────────────────────────
    // The control paints the same shape in the default black, which is what a
    // renderer shows when it cannot resolve the space. DeviceGray is the
    // initial colour space (§8.6.8), so it gets the same sibling rule as Tr:0.

    private static string Fill(string setColour) => $"{setColour} 20 20 160 160 re f";
    private static string Stroke(string setColour) => $"{setColour} 60 w 20 100 m 180 100 l S";

    private const string AxialPattern =
        "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [20 0 180 0] " +
        "/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >> /Extend [true true] >> >>";

    private static IEnumerable<VariantCase> ColourFamilies(string op, System.Func<string, string> paint)
    {
        bool stroke = op == "CS";
        string sc = stroke ? "SC" : "sc";
        string scn = stroke ? "SCN" : "scn";
        string black = stroke ? "0 G" : "0 g";
        const string white = "/WhitePoint [0.9505 1 1.089]";
        var families = new (string Family, string Resources, string Set, string[] Objects)[]
        {
            ("DeviceGray", "", $"/DeviceGray {op} 0.6 {sc}", []),
            ("DeviceRGB", "", $"/DeviceRGB {op} 0.2 0.6 0.9 {sc}", []),
            ("DeviceCMYK", "", $"/DeviceCMYK {op} 0.1 0.7 0 0 {sc}", []),
            // Gamma 1 at A = 0.25: both references draw 136, DeviceGray 0.25 is
            // 64, so an ignored cs shows. Gamma 2.2 cancels against sRGB and
            // hid it (found by mutation, 2026-12-18).
            ("CalGray", $"/ColorSpace << /C0 [/CalGray << {white} /Gamma 1 >>] >>", $"/C0 {op} 0.25 {sc}", []),
            ("CalRGB", $"/ColorSpace << /C0 [/CalRGB << {white} /Gamma [2.2 2.2 2.2] " +
                       "/Matrix [0.4124 0.2126 0.0193 0.3576 0.7152 0.1192 0.1805 0.0722 0.9505] >>] >>",
             $"/C0 {op} 0.2 0.6 0.9 {sc}", []),
            ("Lab", $"/ColorSpace << /C0 [/Lab << {white} /Range [-100 100 -100 100] >>] >>", $"/C0 {op} 60 40 -40 {sc}", []),
            ("Indexed", "/ColorSpace << /C0 [/Indexed /DeviceRGB 1 <FF000020A0F0>] >>", $"/C0 {op} 1 {sc}", []),
            ("Pattern", "/Pattern << /P0 5 0 R >>", $"/Pattern {op} /P0 {scn}", [AxialPattern]),
            ("Separation", "/ColorSpace << /C0 [/Separation /Spot /DeviceCMYK " +
                           "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0.8 0.9 0] /N 1 >>] >>",
             $"/C0 {op} 1 {scn}", []),
            ("DeviceN", "/ColorSpace << /C0 [/DeviceN [/A /B] /DeviceRGB 5 0 R] >>", $"/C0 {op} 0.9 0.3 {scn}",
             [Stream("/FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1]", "{ 0 }")]),
        };
        foreach (var f in families)
            yield return new($"{op}:{f.Family}",
                Page(paint(f.Set), f.Resources, f.Objects),
                Page(paint(black), f.Resources, f.Objects));

        // ICCBased: a profile written here (Pdf20Programs) whose red and blue
        // colorants are swapped, so 0.9 0.1 0.1 is mostly blue. The control is
        // the /Alternate DeviceRGB, which is what a renderer that does not
        // apply the profile draws: mostly red (mutool 89,89,243 against
        // 229,25,25, 2026-12-19). A black control would miss that renderer.
        string[] icc = [HexStream("/N 3 /Alternate /DeviceRGB", Pdf20Programs.SwappedPrimariesRgbProfile())];
        const string iccSpace = "/ColorSpace << /C0 [/ICCBased 5 0 R] >>";
        yield return new($"{op}:ICCBased",
            Page(paint($"/C0 {op} 0.9 0.1 0.1 {sc}"), iccSpace, icc),
            Page(paint($"/DeviceRGB {op} 0.9 0.1 0.1 {sc}"), iccSpace, icc));
    }

    // ── scn/SCN: Table 74 (tiling), Table 75 (shading) patterns ──────────
    // 40pt tiles of 20pt quadrants, aligned to the 10px cells at 72 dpi.

    private static IEnumerable<VariantCase> Patterns(string op, System.Func<string, string> paint)
    {
        bool stroke = op == "SCN";
        string cs = stroke ? "CS" : "cs";
        string black = stroke ? "0 G" : "0 g";
        const string tile = "/PatternType 1 /TilingType 1 /BBox [0 0 40 40] /XStep 40 /YStep 40 /Resources << >>";
        var cases = new (string Name, string Resources, string Set, string Object)[]
        {
            ("tiling-coloured", "/Pattern << /P0 5 0 R >>", $"/Pattern {cs} /P0 {op}",
             Stream($"{tile} /PaintType 1", "1 0 0 rg 0 0 20 20 re f 0 0 1 rg 20 20 20 20 re f")),
            ("tiling-uncoloured", "/Pattern << /P0 5 0 R >> /ColorSpace << /C0 [/Pattern /DeviceRGB] >>",
             $"/C0 {cs} 0.1 0.7 0.2 /P0 {op}",
             Stream($"{tile} /PaintType 2", "0 0 20 20 re f 20 20 20 20 re f")),
            ("shading", "/Pattern << /P0 5 0 R >>", $"/Pattern {cs} /P0 {op}", AxialPattern),
        };
        foreach (var p in cases)
            yield return new($"{op}:{p.Name}",
                Page(paint(p.Set), p.Resources, p.Object),
                Page(paint(black), p.Resources, p.Object));
    }

    // ── sh: Tables 78-83, one case per ShadingType ───────────────────────
    // The control is an empty page: a renderer that cannot evaluate the type
    // paints nothing. Mesh corners are red, green, blue and yellow so a wrong
    // vertex order or colour interpolation also shows.

    private static IEnumerable<VariantCase> ShadingTypes()
    {
        const string res = "/Shading << /Sh0 5 0 R >>";
        const string rgbFn = "/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>";
        const string mesh = "/ColorSpace /DeviceRGB /BitsPerCoordinate 8 /BitsPerComponent 8";
        const string decode = "/Decode [0 200 0 200 0 1 0 1 0 1]";
        byte[] blank = Page("");

        static IEnumerable<byte> V(double x, double y, byte r, byte g, byte b) => [Coord(x), Coord(y), r, g, b];
        static IEnumerable<byte> F(byte flag, IEnumerable<byte> vertex) => vertex.Prepend(flag);
        static IEnumerable<byte> P(double x, double y) => [Coord(x), Coord(y)];
        static IEnumerable<byte> C(byte r, byte g, byte b) => [r, g, b];

        var types = new (int Type, string Shading, string[] More)[]
        {
            (1, "<< /ShadingType 1 /ColorSpace /DeviceRGB /Domain [0 1 0 1] /Matrix [200 0 0 200 0 0] /Function 6 0 R >>",
             [Stream("/FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1]", "{ 0.5 }")]),
            (2, $"<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 200 0] {rgbFn} /Extend [true true] >>", []),
            (3, $"<< /ShadingType 3 /ColorSpace /DeviceRGB /Coords [100 100 0 100 100 100] {rgbFn} /Extend [true true] >>", []),
            (4, HexStream($"/ShadingType 4 {mesh} /BitsPerFlag 8 {decode}",
                F(0, V(0, 0, 255, 0, 0)).Concat(F(0, V(200, 0, 0, 255, 0))).Concat(F(0, V(0, 200, 0, 0, 255)))
                .Concat(F(0, V(200, 0, 0, 255, 0))).Concat(F(0, V(200, 200, 255, 255, 0))).Concat(F(0, V(0, 200, 0, 0, 255)))), []),
            (5, HexStream($"/ShadingType 5 {mesh} /VerticesPerRow 2 {decode}",
                V(0, 0, 255, 0, 0).Concat(V(200, 0, 0, 255, 0)).Concat(V(0, 200, 0, 0, 255)).Concat(V(200, 200, 255, 255, 0))), []),
            (6, HexStream($"/ShadingType 6 {mesh} /BitsPerFlag 8 {decode}", CoonsPatch(interior: false)), []),
            (7, HexStream($"/ShadingType 7 {mesh} /BitsPerFlag 8 {decode}", CoonsPatch(interior: true)), []),
        };
        foreach (var t in types)
            yield return new($"sh:{t.Type}", Page("/Sh0 sh", res, [t.Shading, .. t.More]), blank);

        // A straight-edged square patch, boundary points in the §8.7.4.5.7
        // order (up the left edge, along the top, down the right, back along
        // the bottom), the tensor patch's four interior points after them.
        static IEnumerable<byte> CoonsPatch(bool interior)
        {
            var pts = new (double X, double Y)[]
            {
                (0, 0), (0, 67), (0, 133), (0, 200), (67, 200), (133, 200),
                (200, 200), (200, 133), (200, 67), (200, 0), (133, 0), (67, 0),
            };
            var data = new List<byte> { 0 };
            foreach (var (x, y) in pts) data.AddRange(P(x, y));
            if (interior)
                foreach (var (x, y) in new (double, double)[] { (67, 67), (67, 133), (133, 133), (133, 67) })
                    data.AddRange(P(x, y));
            data.AddRange(C(255, 0, 0)); data.AddRange(C(0, 255, 0));
            data.AddRange(C(0, 0, 255)); data.AddRange(C(255, 255, 0));
            return data;
        }
    }

    // ── Do: Table 87 (image), Table 93 (form) ────────────────────────────

    private static IEnumerable<VariantCase> XObjectTypes()
    {
        byte[] blank = Page("");
        yield return new("Do:Image", Page("q 160 0 0 160 20 20 cm /Im0 Do Q", "/XObject << /Im0 5 0 R >>",
            HexStream("/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8",
                [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0])), blank);
        yield return new("Do:Form", Page("/Fm0 Do", "/XObject << /Fm0 5 0 R >>",
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Matrix [1.6 0 0 1.6 20 20] /Resources << >>",
                "1 0 0 rg 0 0 50 100 re f 0 0 1 rg 50 0 50 50 re f")), blank);
    }

    // ── Tf: Table 108 font types ─────────────────────────────────────────
    // Every font is embedded, so the references draw the same glyph program
    // and the case measures the font type's machinery, not substitution.
    // MMType1: ISO 32000-2 §9.6.2.3 says an embedded multiple master instance
    // "shall be an ordinary Type 1 font program", a snapshot of the instance,
    // so the fixture is /Subtype /MMType1 over a Type 1 program written here
    // (Pdf20Programs), whose H is a notched square, not a letter.
    // Its planted failure stays green (excise has no MMType1 path of its own),
    // so the table does not credit a pass (UNCREDITED_VARIANTS, #2339).

    private static IEnumerable<VariantCase> FontTypes()
    {
        byte[] blank = Page("");
        const string res = "/Font << /F0 5 0 R >>";
        const string text = "0 0 1 rg BT /F0 150 Tf 30 45 Td (H) Tj ET";

        yield return new("Tf:TrueType", Page(text, res, EmbeddedTrueType()), blank);

        const string snapshot = "ExciseMM_400_";
        var (clear, encrypted, trailer) = Pdf20Programs.Type1Program(snapshot);
        yield return new("Tf:MMType1", Page(text, res,
            $"<< /Type /Font /Subtype /MMType1 /BaseFont /{snapshot} /FirstChar 72 /LastChar 72 /Widths [1000] " +
            "/FontDescriptor 6 0 R >>",
            $"<< /Type /FontDescriptor /FontName /{snapshot} /Flags 32 /FontBBox [0 0 1000 1000] /ItalicAngle 0 " +
            "/Ascent 1000 /Descent 0 /CapHeight 800 /StemV 100 /FontFile 7 0 R >>",
            HexStream($"/Length1 {clear.Length} /Length2 {encrypted.Length} /Length3 {trailer.Length}",
                [.. clear, .. encrypted, .. trailer])), blank);

        // A bare CFF: Skia cannot open it, and a simple font reaches the glyph
        // by name (H through WinAnsiEncoding), so only the bytes are needed.
        var cff = FontBytes("Excise.Core.Tests/Fixtures/Fonts/Inconsolata.cff");
        yield return new("Tf:Type1", Page(text, res,
            "<< /Type /Font /Subtype /Type1 /BaseFont /Inconsolata /FirstChar 72 /LastChar 72 /Widths [500] " +
            "/Encoding /WinAnsiEncoding /FontDescriptor 6 0 R >>",
            Descriptor("Inconsolata", "/FontFile3 7 0 R"),
            HexStream("/Subtype /Type1C", cff)), blank);

        yield return new("Tf:Type3", Page(text, res,
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 100 100] /FontMatrix [0.01 0 0 0.01 0 0] " +
            "/CharProcs << /sq 6 0 R >> /Encoding << /Type /Encoding /Differences [72 /sq] >> " +
            "/FirstChar 72 /LastChar 72 /Widths [100] /Resources << >> >>",
            Stream("", "100 0 0 0 100 100 d1 0 0 50 100 re f 50 0 50 50 re f")), blank);

        // Type0 fonts, Identity-H: the two-byte code is the CID, and with
        // /CIDToGIDMap /Identity (CIDFontType2) or a non-CID-keyed CFF
        // (CIDFontType0, §9.7.4.2) the CID is the glyph id.
        var (ttf, ttfGid, ttfWidth) = Font("Excise.Fonts/Resources/StandardFonts/LiberationSans-Bold.ttf");
        yield return new("Tf:Type0-CIDFontType2", Page($"0 0 1 rg BT /F0 150 Tf 30 45 Td <{ttfGid:X4}> Tj ET", res,
            "<< /Type /Font /Subtype /Type0 /BaseFont /LiberationSans-Bold /Encoding /Identity-H /DescendantFonts [6 0 R] >>",
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /LiberationSans-Bold " +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
            $"/FontDescriptor 7 0 R /DW {ttfWidth} /CIDToGIDMap /Identity >>",
            Descriptor("LiberationSans-Bold", "/FontFile2 8 0 R"),
            HexStream($"/Length1 {ttf.Length}", ttf)), blank);

        var (otf, otfGid, otfWidth) = Font("Excise.Core.Tests/Fixtures/Fonts/LibertinusSerif-Regular.otf");
        yield return new("Tf:Type0-CIDFontType0", Page($"0 0 1 rg BT /F0 150 Tf 30 45 Td <{otfGid:X4}> Tj ET", res,
            "<< /Type /Font /Subtype /Type0 /BaseFont /LibertinusSerif-Regular /Encoding /Identity-H /DescendantFonts [6 0 R] >>",
            "<< /Type /Font /Subtype /CIDFontType0 /BaseFont /LibertinusSerif-Regular " +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
            $"/FontDescriptor 7 0 R /DW {otfWidth} >>",
            Descriptor("LibertinusSerif-Regular", "/FontFile3 8 0 R"),
            HexStream("/Subtype /OpenType", otf)), blank);
    }

    // ── Probes: BT, ET (Table 105), Tc, Tw (Table 103) ───────────────────

    private static IEnumerable<VariantCase> TextObjectAndSpacingProbes()
    {
        const string res = "/Font << /F0 5 0 R >>";
        var font = EmbeddedTrueTypeWithSpace();

        // BT resets the text matrix to the identity (§9.4.1), so the second
        // object's Td starts from the origin. Ignored, the second Td moves on
        // from the first line start: one text object with both Td.
        yield return new("BT",
            Page("0 0 1 rg BT /F0 60 Tf 100 100 Td (H) Tj ET BT /F0 60 Tf 20 20 Td (H) Tj ET", res, font),
            Page("0 0 1 rg BT /F0 60 Tf 100 100 Td (H) Tj /F0 60 Tf 20 20 Td (H) Tj ET", res, font));

        // A clipping render mode adds the glyphs to the clip at ET (§9.3.6),
        // so the fill after ET is confined to the H. Ignored, nothing clips.
        yield return new("ET",
            Page("q BT /F0 160 Tf 7 Tr 30 45 Td (H) Tj ET 0 1 0 rg 0 0 200 200 re f Q", res, font),
            Page("q 0 1 0 rg 0 0 200 200 re f Q", res, font));

        // Tc adds 25 after every glyph: the H's land 25 and 50 further right.
        yield return new("Tc",
            Page("0 0 1 rg BT /F0 50 Tf 25 Tc 10 80 Td (HHH) Tj ET", res, font),
            Page("0 0 1 rg BT /F0 50 Tf 10 80 Td (HHH) Tj ET", res, font));

        // Tw applies to single-byte code 32 only (§9.3.3): the second H moves 60.
        yield return new("Tw",
            Page("0 0 1 rg BT /F0 50 Tf 60 Tw 10 80 Td (H H) Tj ET", res, font),
            Page("0 0 1 rg BT /F0 50 Tf 10 80 Td (H H) Tj ET", res, font));
    }

    /// <summary>The embedded TrueType of <see cref="EmbeddedTrueType"/>, with
    /// code 32 declared too, so Tw has a space to act on.</summary>
    private static string[] EmbeddedTrueTypeWithSpace()
    {
        const string path = "Excise.Fonts/Resources/StandardFonts/LiberationSans-Bold.ttf";
        var (bytes, _, width) = Font(path);
        using var typeface = SkiaSharp.SKTypeface.FromFile(TestRepoLayout.FindFile(path)!);
        using var skFont = new SkiaSharp.SKFont(typeface, 1000);
        int space = (int)System.Math.Round(skFont.GetGlyphWidths(typeface.GetGlyphs(" "))[0]);
        var widths = Enumerable.Repeat(0, 72 - 32 + 1).ToArray();
        widths[0] = space;
        widths[^1] = width;
        return
        [
            "<< /Type /Font /Subtype /TrueType /BaseFont /LiberationSans-Bold /FirstChar 32 /LastChar 72 " +
            $"/Widths [{string.Join(' ', widths)}] /Encoding /WinAnsiEncoding /FontDescriptor 6 0 R >>",
            Descriptor("LiberationSans-Bold", "/FontFile2 7 0 R"),
            HexStream($"/Length1 {bytes.Length}", bytes),
        ];
    }

    // ── Probes: h (Table 58), n (Table 59) ───────────────────────────────

    private static IEnumerable<VariantCase> PathProbes()
    {
        // h closes the subpath, so S strokes the third side. Ignored, the
        // triangle is stroked open. (A fill closes implicitly and hides this:
        // the LVYH probe passed with h ignored, 2026-12-18.)
        yield return new("h",
            Page("0 G 30 w 40 40 m 160 40 l 100 160 l h S"),
            Page("0 G 30 w 40 40 m 160 40 l 100 160 l S"));

        // n ends the path unpainted, so the later f paints only the second
        // square. Ignored, the first square is still in the path and f fills both.
        yield return new("n",
            Page("0 0 1 rg 20 20 80 80 re n 100 100 80 80 re f"),
            Page("0 0 1 rg 20 20 80 80 re 100 100 80 80 re f"));
    }

    // ── Probe: d1 (Table 111) ────────────────────────────────────────────
    // d1 declares an uncoloured glyph: colour operators in its procedure are
    // ignored and the glyph paints in the text's fill colour (§9.6.4). The
    // page fills blue, the procedure sets red. The control declares the same
    // procedure with d0 (coloured), which is what ignoring d1 draws: red.

    private static IEnumerable<VariantCase> Type3ColourProbe()
    {
        static byte[] Glyph(string declare) => Page("0 0 1 rg BT /F0 150 Tf 30 45 Td (H) Tj ET", "/Font << /F0 5 0 R >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 100 100] /FontMatrix [0.01 0 0 0.01 0 0] " +
            "/CharProcs << /sq 6 0 R >> /Encoding << /Type /Encoding /Differences [72 /sq] >> " +
            "/FirstChar 72 /LastChar 72 /Widths [100] /Resources << >> >>",
            Stream("", $"{declare} 1 0 0 rg 0 0 100 100 re f"));
        yield return new("d1", Glyph("100 0 0 0 100 100 d1"), Glyph("100 0 d0"));
    }

    // ── Probe: BI (Table 90) ─────────────────────────────────────────────
    // The 2x2 image of Do:Image, inline. The control is the empty page a
    // renderer ignoring BI draws; the four colours also show a data window
    // shifted off ID or EI.

    private static VariantCase InlineImageProbe() => new("BI",
        Page("q 160 0 0 160 20 20 cm BI /W 2 /H 2 /CS /RGB /BPC 8 /F /AHx ID FF000000FF000000FFFFFF00> EI Q"),
        Page(""));

    // ── Probes: BMC, EMC (Table 352) ─────────────────────────────────────
    // Marked content paints nothing itself; what it changes is the extent of
    // an optional-content span. /oc1 is OFF in the default configuration, so
    // content between /OC /oc1 BDC and its own EMC is hidden (§8.11.3.3).
    // Red is inside the hidden span, blue after it.

    private const string OffGroup = "/OCProperties << /OCGs [5 0 R] /D << /OFF [5 0 R] >> >>";
    private const string OffGroupResources = "/Properties << /oc1 5 0 R >>";
    private const string Ocg = "<< /Type /OCG /Name (Hidden) >>";
    private const string Red = "1 0 0 rg 20 20 160 80 re f";
    private const string Blue = "0 0 1 rg 20 120 160 60 re f";

    private static IEnumerable<VariantCase> MarkedContentProbes()
    {
        static byte[] OcPage(string content) => PageWithCatalog(OffGroup, content, OffGroupResources, Ocg);

        // A nested BMC is paired with the first EMC. Ignored, that EMC ends
        // the hidden span early and red paints.
        yield return new("BMC",
            OcPage($"/OC /oc1 BDC /Span BMC EMC {Red} EMC {Blue}"),
            OcPage($"{Red} {Blue}"));

        // EMC ends the hidden span, so blue paints. Ignored, blue stays hidden.
        yield return new("EMC",
            OcPage($"/OC /oc1 BDC {Red} EMC {Blue}"),
            OcPage(""));
    }
}
