using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Markup;

/// <summary>
/// GROUP A (#1053): an annotation that CARRIES an <c>/AP</c>. §12.5.5 says the
/// appearance stream <b>shall</b> be used — it is an ordinary content stream, so
/// every conforming renderer executes the same operators and any disagreement
/// is a real defect in somebody's code, not a matter of taste.
///
/// <para><b>This is the case nothing measured.</b> All 45 rows of
/// <c>tests/annotation-synthesis-policy.json</c> are <c>/AP</c>-ABSENT — the
/// case where the spec declines to specify a look and pixel agreement is
/// therefore the wrong instrument. The annotation work had studied the
/// undetermined case in detail and never measured the determined one.</para>
///
/// <para>What this asks is narrow and answerable: <b>does excise put the
/// appearance in the same place, at the same size, as the independent
/// renderers?</b> The fixtures exercise §12.5.5's appearance-to-<c>/Rect</c>
/// mapping — the algorithm that transforms <c>/BBox</c> by <c>/Matrix</c>,
/// takes the bounding box of the result, and fits that to <c>/Rect</c>. Every
/// step of it is a place to be wrong, and being wrong there misplaces or
/// mis-scales every <c>/AP</c> annotation in every document.</para>
///
/// <para>Comparison is by INKED TILE, not by pixel: excise rasterises through
/// Skia by choice and Skia's scan conversion differs from Cairo's and MuPDF's.
/// Antialiasing must not register as a defect, while a wrong position, a
/// missing scale or a dropped appearance must. A 10pt tile is far coarser than
/// any AA fringe and far finer than any of those errors.</para>
///
/// <para><b>Discrimination, measured by mutating the renderer:</b> dropping the
/// scale is caught by <c>bbox-smaller-than-rect</c> and <c>non-square-rect</c>;
/// dropping the translation by <c>bbox-offset-from-origin</c> and
/// <c>matrix-translate</c>; ignoring <c>/Matrix</c> by <c>matrix-scale</c> and
/// <c>matrix-translate</c>; resolving <c>/AS</c> to the wrong state by both
/// <c>as-*</c> cases. <c>bbox-equals-rect</c> never fires — it is the
/// control.</para>
///
/// <para>⚠️ A mutation that made the renderer IGNORE <c>/AS</c> entirely is
/// <b>not</b> caught, and that is a finding rather than a gap here: with no
/// <c>/AS</c>, excise falls through to the first resolvable entry of
/// <c>/AP /N</c>, and <c>PdfDictionary</c> iteration order is unspecified — so
/// which state it lands on does not follow the file. Filed as #1054. The
/// <c>as-*</c> fixtures deliberately write the NON-selected state first so a
/// first-entry fallback would land on the wrong one; it still passed, which is
/// how the instability was found.</para>
///
/// <para>Distinct from <c>AnnotationAppearanceDrawnTests</c> (#888), which pins
/// three specific past defects — indirect <c>/BBox</c>, absent <c>/BBox</c>, an
/// unbalanced CTM in page content. That file answers "did we re-break these
/// three?"; this one answers "is the mapping right in general?".</para>
/// </summary>
[Trait("Kind", "Oracle")]
public class AppearanceStreamDifferentialTests
{
    private const int Dpi = 72;        // 1 PDF point == 1 pixel
    private const int PageSize = 200;
    private const int Tile = 10;       // px

    /// <summary>
    /// An <c>/AP</c> case. <paramref name="ApContent"/> always paints a filled
    /// rectangle over the LEFT HALF of its own <c>/BBox</c> — asymmetric on
    /// purpose, so that a mapping which loses the translation, drops the scale
    /// or flips an axis moves the ink somewhere a symmetric shape would hide.
    /// </summary>
    private sealed record ApCase(
        string Id, string Why, string BBox, string? Matrix, string Rect, string ApContent,
        /// <summary>
        /// When set, <c>/AP /N</c> becomes a SUB-DICTIONARY of appearance
        /// states and <c>/AS</c> selects one of them (§12.5.5). The selected
        /// state paints <see cref="ApContent"/>; the other paints
        /// <see cref="OtherStateContent"/>, deliberately somewhere else, so
        /// choosing the wrong one is visible rather than merely different.
        /// </summary>
        string? SelectedState = null, string? OtherStateContent = null);

    public static TheoryData<string> Cases()
    {
        var d = new TheoryData<string>();
        foreach (var c in AllCases) d.Add(c.Id);
        return d;
    }

    private static readonly ApCase[] AllCases =
    {
        new("bbox-equals-rect",
            "the baseline: no scaling or translation needed, so any failure here is not about the mapping",
            "[0 0 100 100]", null, "[50 50 150 150]",
            "1 0 0 rg 0 0 50 100 re f"),

        new("bbox-smaller-than-rect",
            "/BBox is 10x10 and /Rect is 100x100 — the appearance must be scaled x10. " +
            "Skipping the scale leaves a tenth of the ink in a corner.",
            "[0 0 10 10]", null, "[50 50 150 150]",
            "1 0 0 rg 0 0 5 10 re f"),

        new("bbox-offset-from-origin",
            "/BBox does not start at the origin, so the mapping must TRANSLATE. " +
            "Ignoring the offset puts the ink outside /Rect entirely.",
            "[100 100 200 200]", null, "[50 50 150 150]",
            "1 0 0 rg 100 100 50 100 re f"),

        new("non-square-rect",
            "square /BBox into a 2:1 /Rect. §12.5.5 fits the box to /Rect, so the " +
            "appearance STRETCHES; preserving aspect ratio is the wrong answer here.",
            "[0 0 100 100]", null, "[20 80 180 130]",
            "1 0 0 rg 0 0 50 100 re f"),

        new("matrix-scale",
            "/Matrix scales the appearance space. The algorithm maps the TRANSFORMED " +
            "box to /Rect, so the result must be identical to the baseline — a renderer " +
            "that applies /Matrix without re-fitting draws it twice as large.",
            "[0 0 50 50]", "[2 0 0 2 0 0]", "[50 50 150 150]",
            "1 0 0 rg 0 0 25 50 re f"),

        new("as-selects-the-named-state",
            "/AP /N is a sub-dictionary of states and /AS names one. Picking the wrong " +
            "state — or the first entry regardless — draws the other half of the box.",
            "[0 0 100 100]", null, "[50 50 150 150]",
            "1 0 0 rg 0 0 50 100 re f",
            SelectedState: "On", OtherStateContent: "0 0 1 rg 50 0 50 100 re f"),

        new("as-selects-the-off-state",
            "the same, selecting the OTHER state — so a renderer that always takes the " +
            "first sub-dictionary entry passes the case above and fails this one.",
            "[0 0 100 100]", null, "[50 50 150 150]",
            "1 0 0 rg 50 0 50 100 re f",
            SelectedState: "Off", OtherStateContent: "0 0 1 rg 0 0 50 100 re f"),

        new("matrix-translate",
            "/Matrix translates the appearance space. Same reasoning: the transformed " +
            "box is re-fitted to /Rect, so the ink must land exactly where the baseline does.",
            "[0 0 100 100]", "[1 0 0 1 300 300]", "[50 50 150 150]",
            "1 0 0 rg 0 0 50 100 re f"),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ExciseDrawsTheAppearanceWhereTheIndependentRenderersDo(string id)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");

        var c = AllCases.Single(x => x.Id == id);
        var path = WriteFixture(c);

        try
        {
            var oracles = new (string Name, SKBitmap? Bmp)[]
            {
                ("mutool",      MutoolReferenceRenderer.RenderPage(path, 1, Dpi)),
                ("pdftocairo",  PdftocairoReferenceRenderer.RenderPage(path, 1, Dpi)),
                ("ghostscript", GhostscriptReferenceRenderer.IsAvailable
                                    ? GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi) : null),
                ("pdfium",      PdfiumNativeReferenceRenderer.IsAvailable
                                    ? PdfiumNativeReferenceRenderer.RenderPage(
                                          path, 1, Dpi, userPassword: null, renderAnnotations: true) : null),
                ("pdfbox",      PdfBoxReferenceRenderer.IsAvailable
                                    ? PdfBoxReferenceRenderer.RenderPage(path, 1, Dpi) : null),
            };

            var voters = oracles.Where(o => o.Bmp != null).ToList();
            // #932's rule, which these gates were missing: AN ORACLE THAT
            // RASTERISED A DIFFERENT PAGE BOX GETS NO VOTE. Its tiles address a
            // different part of the page, so comparing them is meaningless.
            //
            // Found on annotation-text-without-popup.pdf: excise and mutool
            // render the same page and place the note icon identically, while
            // pdftocairo renders a taller page (MediaBox where the others use
            // CropBox) and puts the icon 1,200px lower. Scored naively that read
            // as "no majority inked the /Rect" and the row SKIPPED — hiding a
            // case where excise is right.
            using var mineForSize = RenderWithExcise(path!);
            // A few pixels of tolerance: 200pt at 150 dpi is 416.67, and engines
            // round it differently. Exact equality excluded almost everyone and
            // pushed the voter count below three, turning passing rows into skips.
            // What must be caught is a DIFFERENT PAGE BOX — hundreds of pixels —
            // not a rounding disagreement.
            voters = voters.Where(o => Math.Abs(o.Bmp!.Width - mineForSize.Width) <= 2
                                    && Math.Abs(o.Bmp!.Height - mineForSize.Height) <= 2).ToList();


            // THREE, not two — the lesson of #976. At two voters a majority is
            // unanimity, so one dissenting renderer empties the reference set
            // and the failure surfaces as "no majority inked anything", which
            // reads like a broken fixture rather than a disagreement. Three
            // makes a real majority possible and keeps the diagnosis honest.
            //
            // mutool, pdftocairo and Ghostscript answer on any fully
            // provisioned box; pdfium and PDFBox join when scripts/download-pdfium.sh
            // and scripts/download-pdfbox.sh have run, taking the pool to five.
            Assert.SkipWhen(voters.Count < 3,
                $"only {voters.Count} reference renderer(s) available; a majority needs three");

            var oracleTiles = voters.ToDictionary(o => o.Name, o => InkedTiles(o.Bmp!));

            // The reference answer is the tile set a MAJORITY of the answering
            // oracles ink. Scoring against one renderer elects it, which is the
            // defect #932 removed from the corpus gate.
            var majority = MajorityTiles(oracleTiles.Values.ToList());

            using var mine = RenderWithExcise(path);
            var ours = InkedTiles(mine);

            var report = string.Join("\n", oracleTiles.Select(kv =>
                $"      {kv.Key,-12} {kv.Value.Count,4} tiles  {Describe(kv.Value)}"));

            // Guard first: an all-blank page passes every set comparison
            // trivially. The oracles must actually be drawing something.
            majority.Count.Should().BeGreaterThan(0,
                $"{c.Id}: no majority of oracles inked ANYTHING, so this fixture cannot " +
                $"discriminate. {c.Why}\n{report}");

            var missing = majority.Except(ours).ToList();   // they ink, we don't
            var extra = ours.Except(majority).ToList();     // we ink, they don't

            var tolerance = Math.Max(2, majority.Count / 5);

            missing.Count.Should().BeLessThanOrEqualTo(tolerance,
                $"{c.Id}: excise left {missing.Count} of {majority.Count} tiles blank that a " +
                $"majority of renderers inked.\n  WHY THIS CASE EXISTS: {c.Why}\n" +
                $"  excise {ours.Count} tiles {Describe(ours)}\n{report}");

            extra.Count.Should().BeLessThanOrEqualTo(tolerance,
                $"{c.Id}: excise inked {extra.Count} tiles no majority of renderers inked.\n" +
                $"  WHY THIS CASE EXISTS: {c.Why}\n" +
                $"  excise {ours.Count} tiles {Describe(ours)}\n{report}");
        }
        finally
        {
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// #1054 — no <c>/AS</c> and an <c>/AP /N</c> defining SEVERAL appearance
    /// states. §12.5.5 makes <c>/AS</c> the selector, so without it the
    /// appearance is simply not determined and nothing is drawn.
    ///
    /// <para>Before this, excise returned the first resolvable entry of the
    /// state dictionary — and <c>PdfDictionary</c> iteration order is not a
    /// specified property. Measured on one checkbox written two ways, identical
    /// apart from the order of <c>/On</c> and <c>/Off</c>: excise drew the ON
    /// state for one and the OFF state for the other. The same bytes could
    /// render a checkbox ticked or unticked.</para>
    ///
    /// <para>Nothing-drawn is also the majority: mutool and Ghostscript draw
    /// nothing, pdftocairo picks <c>/Off</c>.</para>
    /// </summary>
    [Fact]
    public void NoAppearanceStateSelector_DrawsNothingAndDoesNotDependOnDictionaryOrder()
    {
        var onFirst = StateFixture("/On 5 0 R /Off 6 0 R", selector: null);
        var offFirst = StateFixture("/Off 6 0 R /On 5 0 R", selector: null);

        var a = InkedTiles(RenderBytes(onFirst));
        var b = InkedTiles(RenderBytes(offFirst));

        a.Should().BeEquivalentTo(b,
            "the two files differ only in the ORDER of /On and /Off inside /AP /N, " +
            "which carries no meaning — excise used to render them differently");
        a.Should().BeEmpty(
            "§12.5.5 makes /AS the selector; with several states and no /AS the " +
            "appearance is undetermined, and mutool and Ghostscript draw nothing");
    }

    [Fact]
    public void AnAppearanceStateSelector_IsStillHonoured()
    {
        // The control. Without it, a renderer that drew NO state-dictionary
        // appearance at all would pass the test above perfectly.
        var pdf = StateFixture("/On 5 0 R /Off 6 0 R", selector: "Off");
        InkedTiles(RenderBytes(pdf)).Should().NotBeEmpty(
            "/AS names a state that /AP /N defines, so that state must be drawn");
    }

    /// <summary>A Widget whose /AP /N is a state dictionary; /On paints red, /Off blue.</summary>
    private static byte[] StateFixture(string states, string? selector)
    {
        const string on = "1 0 0 rg 0 0 100 100 re f";
        const string off = "0 0 1 rg 0 0 100 100 re f";
        var asEntry = selector == null ? "" : $" /AS /{selector}";
        var objs = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            $"2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 {PageSize} {PageSize}] >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>\nendobj\n",
            $"4 0 obj\n<< /Type /Annot /Subtype /Widget /FT /Btn /T (cb) /F 4 " +
            $"/Rect [50 50 150 150]{asEntry} /AP << /N << {states} >> >> >>\nendobj\n",
            $"5 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Length {on.Length} >>\n" +
            $"stream\n{on}\nendstream\nendobj\n",
            $"6 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Length {off.Length} >>\n" +
            $"stream\n{off}\nendstream\nendobj\n",
        };

        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var o in objs) { offsets.Add(sb.Length); sb.Append(o); }
        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(objs.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets)
            sb.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objs.Length + 1)
          .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static SKBitmap RenderBytes(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var b = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions
        {
            Dpi = Dpi,
            RenderAnnotations = true,
        });
        b.Should().NotBeNull();
        return b!;
    }

    private static string Describe(HashSet<(int X, int Y)> tiles)
    {
        if (tiles.Count == 0) return "(none)";
        return $"x{tiles.Min(t => t.X) * Tile}..{tiles.Max(t => t.X) * Tile + Tile}" +
               $" y{tiles.Min(t => t.Y) * Tile}..{tiles.Max(t => t.Y) * Tile + Tile}";
    }

    private static HashSet<(int X, int Y)> MajorityTiles(List<HashSet<(int X, int Y)>> sets)
    {
        var counts = new Dictionary<(int, int), int>();
        foreach (var s in sets)
            foreach (var t in s)
                counts[t] = counts.GetValueOrDefault(t) + 1;
        return counts.Where(kv => kv.Value * 2 > sets.Count).Select(kv => kv.Key).ToHashSet();
    }

    /// <summary>
    /// Tiles carrying meaningful ink. Coarse ON PURPOSE — Skia's scan
    /// conversion differs from Cairo's and MuPDF's, and those differences are an
    /// accepted limitation here, not a defect to chase.
    /// </summary>
    private static HashSet<(int X, int Y)> InkedTiles(SKBitmap bmp)
    {
        var tiles = new HashSet<(int, int)>();
        for (var ty = 0; ty * Tile < bmp.Height; ty++)
            for (var tx = 0; tx * Tile < bmp.Width; tx++)
            {
                var inked = 0;
                for (var y = ty * Tile; y < Math.Min((ty + 1) * Tile, bmp.Height); y++)
                    for (var x = tx * Tile; x < Math.Min((tx + 1) * Tile, bmp.Width); x++)
                    {
                        var c = bmp.GetPixel(x, y);
                        if (c.Alpha > 128 && (c.Red < 200 || c.Green < 200 || c.Blue < 200)) inked++;
                    }
                if (inked > Tile * Tile / 20) tiles.Add((tx, ty));
            }
        return tiles;
    }

    private static SKBitmap RenderWithExcise(string path)
    {
        using var doc = PdfDocument.Open(File.ReadAllBytes(path));
        var bmp = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions
        {
            Dpi = Dpi,
            RenderAnnotations = true,
        });
        bmp.Should().NotBeNull("excise must render the page");
        return bmp!;
    }

    private static string WriteFixture(ApCase c)
    {
        var ap = c.ApContent;
        var apLen = Encoding.Latin1.GetByteCount(ap);
        var matrix = c.Matrix == null ? "" : $" /Matrix {c.Matrix}";

        string apEntry, stateObjects;
        if (c.SelectedState == null)
        {
            apEntry = "/AP << /N 5 0 R >>";
            stateObjects =
                $"5 0 obj\n<< /Type /XObject /Subtype /Form /BBox {c.BBox}{matrix} /Length {apLen} >>\n" +
                $"stream\n{ap}\nendstream\nendobj\n";
        }
        else
        {
            var other = c.OtherStateContent!;
            var otherLen = Encoding.Latin1.GetByteCount(other);
            var otherName = c.SelectedState == "On" ? "Off" : "On";
            // ⚠️ The NON-selected state is written FIRST, deliberately. With
            // the selected one first, a renderer that ignores /AS and simply
            // takes the first entry of /AP /N lands on the right answer by
            // accident — which is exactly what the first version of these two
            // cases did, and a mutation that blanked /AS passed all eight.
            apEntry = $"/AP << /N << /{otherName} 6 0 R /{c.SelectedState} 5 0 R >> >> /AS /{c.SelectedState}";
            stateObjects =
                $"5 0 obj\n<< /Type /XObject /Subtype /Form /BBox {c.BBox}{matrix} /Length {apLen} >>\n" +
                $"stream\n{ap}\nendstream\nendobj\n" +
                $"6 0 obj\n<< /Type /XObject /Subtype /Form /BBox {c.BBox}{matrix} /Length {otherLen} >>\n" +
                $"stream\n{other}\nendstream\nendobj\n";
        }

        var objects = new List<string>
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            $"2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 {PageSize} {PageSize}] >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>\nendobj\n",
            // /F 4 (Print) so Ghostscript, which honours the flag, participates.
            $"4 0 obj\n<< /Type /Annot /Subtype /Square /F 4 /Rect {c.Rect} {apEntry} >>\nendobj\n",
            stateObjects,
        };

        var sb = new StringBuilder();
        var offsets = new List<int>();
        sb.Append("%PDF-1.7\n");
        foreach (var o in objects) { offsets.Add(sb.Length); sb.Append(o); }

        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets)
            sb.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1)
          .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");

        var path = Path.Combine(Path.GetTempPath(), $"excise-ap-{Guid.NewGuid():N}.pdf");
        File.WriteAllText(path, sb.ToString(), Encoding.Latin1);
        return path;
    }
}
