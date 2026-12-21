using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.TestSupport;
using Xunit;
using static Excise.Core.Tests.Text.Segmentation.FormXObjectRedactionTests;

namespace Excise.Core.Tests.Content;

/// <summary>
/// #2386 step 5 groundwork: <see cref="ContentStreamWalker"/> walks a Type 3
/// glyph procedure (§9.6.5) and a tiling-pattern cell (§8.7.3) as nested
/// streams, the way it walks forms. MuPDF is the oracle: <c>mutool trace</c>
/// prints each tile's pattern-space transform and the state its cell paints
/// with, and <c>mutool draw</c> rasterises the Type 3 glyph, which the trace
/// device does not expand.
///
/// <para>The spec defaults pinned here (CLAUDE.md rule 7): a cell starts from
/// the graphics state at the BEGINNING of the stream that selected the
/// pattern, not the state at the paint (§8.7.3.3), so neither a <c>cm</c> nor
/// a <c>w</c> between the start of that stream and the paint reaches it; a
/// pattern selected in one stream and painted in a form keeps the selecting
/// stream's space (§8.7.2); a pattern inside a cell maps onto the cell.</para>
/// </summary>
public class WalkerType3AndPatternNestingTests
{
    private const double PageHeight = 792;

    private readonly record struct Paint(string Op, ContentTransform Ctm, double LineWidth, bool ColorIgnored, bool InType3Glyph);

    /// <summary>Records path painting and descends into every glyph procedure and every fill pattern's first cell.</summary>
    private struct NestingSink : IContentStreamSink
    {
        public ContentStreamWalker Walker;
        public PdfDocument Document;
        public List<Paint> Paints;
        public List<ContentTransform> Cells;
        public int Depth;

        public void OnOperator(string name, List<PdfObject> operands)
        {
            if (name is "re" or "m")
                Paints.Add(new Paint(name, Walker.Ctm, Walker.LineWidth, Walker.ColorOperatorsIgnored, Walker.InType3Glyph));
            if (name is "f" or "S" && Depth < 8 && Walker.FillPatternName is { } patternName
                && Walker.ResolveResource("Pattern", patternName) is PdfStream pattern)
            {
                Depth++;
                var frame = Walker.EnterTilingPatternCell(pattern, stroking: false, 0, 0);
                Cells.Add(Walker.Ctm);
                Walker.ExitNested(frame);
                Walker.RunTilingPatternCell(pattern, pattern.DecodedData, stroking: false, 0, 0, ref this);
                Depth--;
            }
        }

        public void OnGlyph(in WalkedGlyph glyph)
        {
            if (Depth < 8 && Walker.TryGetType3CharProc(glyph.CharCode, out var proc))
            {
                Depth++;
                Walker.RunType3Glyph(proc.DecodedData, ref this);
                Depth--;
            }
        }

        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }

    private static (List<Paint> Paints, List<ContentTransform> Cells, ContentStreamWalker Walker) Walk(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var page = doc.GetPage(1);
        var walker = new ContentStreamWalker(page.GetContentStreamBytes(), page);
        if (page.Resources != null) walker.PushResources(page.Resources);
        var sink = new NestingSink { Walker = walker, Document = doc, Paints = [], Cells = [] };
        walker.Walk(ref sink);
        return (sink.Paints, sink.Cells, walker);
    }

    private static byte[] OnePage(string resources, string content, params byte[][] more) => Build(
        [
            Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 {PageHeight}] /Contents 4 0 R /Resources << {resources} >> >>"),
            Stream("", content),
            .. more,
        ]);

    private const string PatternResources = "/ColorSpace << /P1 [/Pattern] >> /Pattern << /Pat 5 0 R >>";

    private static byte[] TilingPattern(string matrix, string cell, string resources = "") => Stream(
        $"/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 20 /YStep 20 /Matrix [{matrix}] /Resources << {resources} >>",
        cell);

    // ---- Type 3 glyph procedures -------------------------------------------------

    // FontMatrix [0.002 0 0 0.001 0 0], 10 Tf, Tm at (30, 40), Ts 3, under a 2x cm at (10, 20):
    // the 400x400 glyph-space box lands on x 70..86, y 106..114 in user space.
    private static byte[] Type3Page(string page, string glyph) => OnePage(
        "/Font << /T3 5 0 R >>",
        page,
        Obj("<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.002 0 0 0.001 0 0] " +
            "/CharProcs << /ga 6 0 R >> /Encoding << /Type /Encoding /Differences [97 /ga] >> " +
            "/FirstChar 97 /LastChar 97 /Widths [500] /Resources << >> >>"),
        Stream("", glyph));

    private const string Type3Show = "q 2 0 0 2 10 20 cm BT /T3 10 Tf 1 0 0 1 30 40 Tm 3 Ts (a) Tj ET Q";

    [Fact]
    public void Type3Glyph_RunsAtFontMatrixTimesTextRenderingMatrix_WhereMuPdfPaintsIt()
    {
        var pdf = Type3Page(Type3Show, "500 0 0 0 400 400 d1 0 0 400 400 re f");

        var box = Walk(pdf).Paints.Should().ContainSingle(p => p.InType3Glyph).Subject
            .Ctm.TransformBounds(new PdfRectangle(0, 0, 400, 400));
        box.Left.Should().BeApproximately(70, 1e-9);
        box.Bottom.Should().BeApproximately(106, 1e-9);
        box.Right.Should().BeApproximately(86, 1e-9);
        box.Top.Should().BeApproximately(114, 1e-9);

        var ink = MutoolInkBounds(pdf);
        box.Left.Should().BeApproximately(ink.Left, 0.3, "mutool paints the glyph's left edge there");
        box.Bottom.Should().BeApproximately(ink.Bottom, 0.3);
        box.Right.Should().BeApproximately(ink.Right, 0.3);
        box.Top.Should().BeApproximately(ink.Top, 0.3);
    }

    [Fact]
    public void Type3Glyph_D1LocksColour_D0DoesNot_AndBothRestoreTheShow()
    {
        var (d1, _, walker) = Walk(Type3Page(Type3Show + " 0 0 1 1 re", "500 0 0 0 400 400 d1 0 0 400 400 re f"));
        d1.Single(p => p.InType3Glyph).ColorIgnored.Should().BeTrue("§9.6.5: after d1 colour operators are ignored");
        d1.Last().InType3Glyph.Should().BeFalse("the glyph's state ends with the glyph");
        d1.Last().Ctm.Should().Be(ContentTransform.Identity, "the page's Q restored the CTM the glyph left untouched");
        walker.ColorOperatorsIgnored.Should().BeFalse();

        var (d0, _, _) = Walk(Type3Page(Type3Show, "500 0 d0 1 0 0 rg 0 0 400 400 re f"));
        d0.Single(p => p.InType3Glyph).ColorIgnored.Should().BeFalse("a d0 glyph is coloured");
    }

    [Fact]
    public void Type3Glyph_UnbalancedStateInTheProcedure_DoesNotLeakIntoTheShow()
    {
        // A stray Q (#1901) and an unclosed q with a cm inside the procedure.
        var (paints, _, _) = Walk(Type3Page(
            "q 2 0 0 2 10 20 cm BT /T3 10 Tf 1 0 0 1 30 40 Tm (a) Tj ET 0 0 1 1 re Q",
            "500 0 d0 Q q 9 0 0 9 0 0 cm 0 0 400 400 re f"));

        paints.Last().InType3Glyph.Should().BeFalse();
        paints.Last().Ctm.Should().Be(new ContentTransform(2, 0, 0, 2, 10, 20),
            "neither the procedure's stray Q nor its unclosed q reaches the page's state");
    }

    [Fact]
    public void TryGetType3CharProc_MapsThroughDifferences_AndRefusesOthers()
    {
        using var doc = PdfDocument.Open(Type3Page("BT /T3 10 Tf ET", "500 0 d0"));
        var page = doc.GetPage(1);
        var walker = new ContentStreamWalker(page.GetContentStreamBytes(), page);
        walker.PushResources(page.Resources!);
        var sink = new NestingSink { Walker = walker, Document = doc, Paints = [], Cells = [] };
        walker.Walk(ref sink);

        // Tf stays in force after ET (text state is graphics state, §9.3.1).
        walker.TryGetType3CharProc(97, out var proc).Should().BeTrue();
        proc!.DecodedData.Should().Equal(System.Text.Encoding.ASCII.GetBytes("500 0 d0"));
        walker.TryGetType3CharProc(98, out _).Should().BeFalse("code 98 has no glyph name");
    }

    // ---- Tiling-pattern cells ----------------------------------------------------

    [Fact]
    public void TilingCell_PatternSelectedInAType3Glyph_MapsOntoGlyphSpace_ButStartsFromThePagesState()
    {
        // §8.7.2: the glyph procedure is the pattern's parent stream, so pattern space is glyph
        // space (70, 106, scaled 0.04 x 0.02; see Type3Page). The cell's other state comes from
        // the page's start, not the 7 w in force at the show: mutool and pdftocairo stroke the
        // pdf.js ContentStreamNoCycleType3insideType3 cells that way (#2386 steps 6c, 6d).
        var pdf = OnePage(
            "/Font << /T3 5 0 R >>",
            "7 w " + Type3Show,
            Obj("<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.002 0 0 0.001 0 0] " +
                "/CharProcs << /ga 6 0 R >> /Encoding << /Type /Encoding /Differences [97 /ga] >> " +
                "/FirstChar 97 /LastChar 97 /Widths [500] /Resources << " + PatternResources.Replace("5 0 R", "7 0 R") + " >> >>"),
            Stream("", "500 0 d0 /P1 cs /Pat scn 0 0 400 400 re f"),
            TilingPattern("1 0 0 1 0 0", "0 0 m 4 4 l S"));

        var (paints, cells, walker) = Walk(pdf);

        var cell = cells.Should().ContainSingle().Subject;
        double[] actual = [cell.A, cell.B, cell.C, cell.D, cell.E, cell.F];
        actual.Should().Equal([0.04, 0, 0, 0.02, 70, 106], (a, e) => System.Math.Abs(a - e) < 1e-9,
            "a cell at (0, 0) under an identity /Matrix sits on glyph space");
        paints.Single(p => p.Op == "m").LineWidth.Should().Be(1, "the page's initial line width");
        walker.FillPatternSpace.Should().Be(ContentTransform.Identity, "the glyph's entry ends with the glyph");
    }

    [Fact]
    public void TilingCell_StartsFromTheSelectingStreamsStart_NotThePaint()
    {
        // The cm and both w come before the paint; §8.7.3.3 starts the cell from the
        // page's initial state, so the cell's CTM is /Matrix alone and its line width 1.
        var pdf = OnePage(PatternResources,
            "5 w q 1 0 0 1 5 7 cm 7 w /P1 cs /Pat scn 0 0 100 50 re f Q",
            TilingPattern("3 0 0 3 11 13", "0 0 m 4 4 l S"));

        var (paints, cells, _) = Walk(pdf);
        var tiles = MutoolTiles(pdf);
        cells.Should().ContainSingle().Which.Should().Be(new ContentTransform(3, 0, 0, 3, 11, 13));
        AssertSameTransform(cells[0], tiles.Single().Transform);

        var stroke = paints.Single(p => p.Op == "m");
        stroke.LineWidth.Should().Be(1, "the page's initial line width, not the 7 in force at the paint");
        stroke.LineWidth.Should().Be(tiles.Single().StrokeWidth!.Value, "mutool strokes the cell at that width");
    }

    [Fact]
    public void TilingCell_PatternSelectedOnThePage_KeepsThePageSpace_WhenPaintedInAForm()
    {
        var pdf = OnePage(PatternResources + " /XObject << /Fm 6 0 R >>",
            "q 1 0 0 1 5 7 cm /P1 cs /Pat scn /Fm Do Q",
            TilingPattern("3 0 0 3 11 13", "1 0 0 rg 0 0 4 4 re f"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 500 500] /Matrix [1 0 0 1 100 200]", "0 0 100 50 re f"));

        var cells = WalkWithForms(pdf);
        cells.Should().ContainSingle().Which.Should().Be(new ContentTransform(3, 0, 0, 3, 11, 13),
            "§8.7.2: the space of the stream whose scn selected it, not the form's");
        AssertSameTransform(cells[0], MutoolTiles(pdf).Single().Transform);
    }

    [Fact]
    public void TilingCell_PatternSelectedInAForm_MapsOntoTheFormsSpace()
    {
        var pdf = OnePage("/XObject << /Fm 6 0 R >>",
            "q 1 0 0 1 5 7 cm /Fm Do Q",
            TilingPattern("3 0 0 3 11 13", "1 0 0 rg 0 0 4 4 re f"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 500 500] /Matrix [1 0 0 1 100 200] /Resources << " + PatternResources + " >>",
                "2 0 0 2 0 0 cm /P1 cs /Pat scn 0 0 100 50 re f"));

        var cells = WalkWithForms(pdf);
        cells.Should().ContainSingle().Which.Should().Be(new ContentTransform(3, 0, 0, 3, 116, 220),
            "the form's space is its /Matrix on the CTM at the Do; the form's own cm comes after its start");
        AssertSameTransform(cells[0], MutoolTiles(pdf).Single().Transform);
    }

    [Fact]
    public void TilingCell_PatternInsideACell_MapsOntoTheCell()
    {
        var pdf = OnePage(PatternResources,
            "/P1 cs /Pat scn 0 0 200 100 re f",
            Stream("/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 40 40] /XStep 50 /YStep 50 /Matrix [2 0 0 2 11 13] " +
                   "/Resources << /ColorSpace << /P1 [/Pattern] >> /Pattern << /In 6 0 R >> >>",
                "1 0 0 1 3 4 cm /P1 cs /In scn 0 0 30 30 re f"),
            TilingPattern("1 0 0 1 2 1", "0 0 1 rg 0 0 2 2 re f"));

        var (_, cells, _) = Walk(pdf);
        var tiles = MutoolTiles(pdf);
        cells.Should().HaveCount(2);
        cells[1].Should().Be(new ContentTransform(2, 0, 0, 2, 15, 15),
            "§8.7.2 NOTE: the inner /Matrix lands on the outer cell's space, not on its cm");
        AssertSameTransform(cells[0], tiles[0].Transform);
        AssertSameTransform(cells[1], tiles[1].Transform);
    }

    [Fact]
    public void TilingCell_IsPlacedByTheCellOffset_InPatternSpace()
    {
        using var doc = PdfDocument.Open(OnePage(PatternResources,
            "/P1 cs /Pat scn", TilingPattern("3 0 0 3 11 13", "")));
        var page = doc.GetPage(1);
        var walker = new ContentStreamWalker(page.GetContentStreamBytes(), page);
        walker.PushResources(page.Resources!);
        var sink = new NestingSink { Walker = walker, Document = doc, Paints = [], Cells = [] };
        walker.Walk(ref sink);

        var pattern = (PdfStream)walker.ResolveResource("Pattern", "Pat")!;
        var frame = walker.EnterTilingPatternCell(pattern, stroking: false, 20, 40);
        walker.Ctm.Should().Be(new ContentTransform(3, 0, 0, 3, 71, 133), "T(20, 40) × /Matrix");
        walker.ContentStreamBase.Should().Be(walker.Ctm, "the cell is the default space of its own stream");
        walker.ExitNested(frame);
        walker.Ctm.Should().Be(ContentTransform.Identity);
    }

    [Fact]
    public void UncolouredCell_IgnoresColourOperators_ColouredCellDoesNot()
    {
        var uncoloured = OnePage("/ColorSpace << /P1 [/Pattern /DeviceRGB] >> /Pattern << /Pat 5 0 R >>",
            "/P1 cs 0 1 0 /Pat scn 0 0 100 50 re f",
            Stream("/PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 20 /YStep 20 /Resources << >>",
                "1 0 0 rg 0 0 4 4 re f"));
        Walk(uncoloured).Paints.Last().ColorIgnored.Should().BeTrue("§8.7.3.3: an uncoloured cell's colour comes from scn");

        var coloured = OnePage(PatternResources, "/P1 cs /Pat scn 0 0 100 50 re f",
            TilingPattern("1 0 0 1 0 0", "1 0 0 rg 0 0 4 4 re f"));
        var (paints, _, walker) = Walk(coloured);
        paints.Last().ColorIgnored.Should().BeFalse();
        walker.ColorOperatorsIgnored.Should().BeFalse("the lock ends with the cell");
    }

    [Fact]
    public void PatternSelection_IsClearedByAnyOtherColour_AndRestoredByQ()
    {
        using var doc = PdfDocument.Open(OnePage(PatternResources, "", TilingPattern("1 0 0 1 0 0", "")));
        var page = doc.GetPage(1);
        var walker = new ContentStreamWalker(System.Text.Encoding.ASCII.GetBytes(
            "1 0 0 1 9 9 cm /P1 cs /Pat scn q 0.5 g Q"), page);
        walker.PushResources(page.Resources!);
        var names = new List<string?>();
        var sink = new SelectionSink { Walker = walker, Names = names };
        walker.Walk(ref sink);

        names.Should().Equal("Pat", null);
        walker.FillPatternName.Should().Be("Pat", "Q restores the selection the g replaced");
        walker.FillPatternSpace.Should().Be(ContentTransform.Identity,
            "the page stream's start, before its cm");
    }

    [Fact]
    public void ExitNested_RefusesAnOuterFrameFirst()
    {
        var walker = new ContentStreamWalker([]);
        var outer = walker.EnterNested(null, [2, 0, 0, 2, 0, 0], fromIdentityCtm: false);
        var inner = walker.EnterNested(null, [1, 0, 0, 1, 5, 5], fromIdentityCtm: false);
        walker.Ctm.Should().Be(new ContentTransform(2, 0, 0, 2, 10, 10));

        var act = () => walker.ExitNested(outer);
        act.Should().Throw<System.InvalidOperationException>();
        walker.ExitNested(inner);
        walker.ExitNested(outer);
        walker.Ctm.Should().Be(ContentTransform.Identity);
    }

    private struct SelectionSink : IContentStreamSink
    {
        public ContentStreamWalker Walker;
        public List<string?> Names;
        public void OnOperator(string name, List<PdfObject> operands)
        {
            // OnOperator runs before its operator executes: at q the scn is in
            // force, at Q the g that replaced it.
            if (name is "q" or "Q") Names.Add(Walker.FillPatternName);
        }
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnGlyph(in WalkedGlyph glyph) { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }

    /// <summary>Like <see cref="Walk"/>, also following <c>Do</c> into forms.</summary>
    private static List<ContentTransform> WalkWithForms(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var page = doc.GetPage(1);
        var walker = new ContentStreamWalker(page.GetContentStreamBytes(), page);
        walker.PushResources(page.Resources!);
        var sink = new FormSink { Inner = new NestingSink { Walker = walker, Document = doc, Paints = [], Cells = [] } };
        walker.Walk(ref sink);
        return sink.Inner.Cells;
    }

    private struct FormSink : IContentStreamSink
    {
        public NestingSink Inner;
        public void OnOperator(string name, List<PdfObject> operands)
        {
            Inner.OnOperator(name, operands);
            if (name == "Do" && operands.Count == 1 && operands[0] is PdfName formName
                && Inner.Walker.ResolveXObject(formName.Value) is PdfStream form)
            {
                var matrix = form.GetOptional("Matrix") is PdfArray m
                    ? m.Select(v => v.TryGetNumber(out var d) ? d : 0).ToArray()
                    : null;
                Inner.Walker.RunNested(form.DecodedData,
                    Inner.Document.Resolve(form.GetOptional("Resources") ?? PdfNull.Instance) as PdfDictionary,
                    matrix, fromIdentityCtm: false, ref this);
            }
        }
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnGlyph(in WalkedGlyph glyph) => Inner.OnGlyph(glyph);
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }

    // ---- mutool ------------------------------------------------------------------

    private readonly record struct MutoolTile(double[] Transform, double? StrokeWidth);

    /// <summary>
    /// <c>mutool trace</c>'s tiles in document order. Its transforms are in
    /// MuPDF device space, which flips y: user (a b c d e f) traces as
    /// (a −b c −d e H−f).
    /// </summary>
    private static List<MutoolTile> MutoolTiles(byte[] pdf)
    {
        var xml = System.Text.Encoding.UTF8.GetString(RunMutoolCore(pdf, ["trace"]));
        return XDocument.Parse(xml).Descendants("tile").Select(t => new MutoolTile(
            Numbers((string)t.Attribute("transform")!),
            t.Elements("stroke_path").Select(s => (double?)Number((string)s.Attribute("linewidth")!)).FirstOrDefault()))
            .ToList();
    }

    private static void AssertSameTransform(ContentTransform user, double[] device)
    {
        double[] expected = [user.A, -user.B, user.C, -user.D, user.E, PageHeight - user.F];
        for (var i = 0; i < 6; i++)
            device[i].Should().BeApproximately(expected[i], 1e-3, $"mutool's tile transform term {i}");
    }

    /// <summary>The page's ink bounds in user space, from <c>mutool draw</c> at 288 dpi (a quarter point a pixel).</summary>
    private static PdfRectangle MutoolInkBounds(byte[] pdf)
    {
        const int Scale = 4;
        var pgm = RunMutoolBytes(pdf);
        // P5\n<w> <h>\n255\n<bytes>
        var header = 0;
        for (var lines = 0; lines < 3; header++)
            if (pgm[header] == '\n') lines++;
        var dims = System.Text.Encoding.ASCII.GetString(pgm, 3, header - 3).Split((char[])[' ', '\n'], System.StringSplitOptions.RemoveEmptyEntries);
        int width = int.Parse(dims[0], CultureInfo.InvariantCulture), height = int.Parse(dims[1], CultureInfo.InvariantCulture);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (pgm[header + y * width + x] < 128)
                {
                    minX = System.Math.Min(minX, x); maxX = System.Math.Max(maxX, x);
                    minY = System.Math.Min(minY, y); maxY = System.Math.Max(maxY, y);
                }
        maxX.Should().BeGreaterThanOrEqualTo(0, "mutool should paint the glyph");
        return new PdfRectangle((double)minX / Scale, PageHeight - (maxY + 1.0) / Scale,
            (maxX + 1.0) / Scale, PageHeight - (double)minY / Scale);
    }

    private static byte[] RunMutoolBytes(byte[] pdf) =>
        RunMutoolCore(pdf, ["draw", "-q", "-F", "pgm", "-r", "288", "-o", "-"]);

    private static byte[] RunMutoolCore(byte[] pdf, string[] args)
    {
        OracleTools.Require(MutoolStextOracle.IsAvailable, "mutool not on PATH");
        var path = Path.Combine(Path.GetTempPath(), $"excise-nesting-{System.Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            var psi = new ProcessStartInfo("mutool")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            psi.ArgumentList.Add(path);
            psi.ArgumentList.Add("1");

            using var proc = Process.Start(psi)!;
            using var stdout = new MemoryStream();
            var copy = proc.StandardOutput.BaseStream.CopyToAsync(stdout);
            var stderr = proc.StandardError.ReadToEndAsync();
            proc.WaitForExit(30_000).Should().BeTrue("mutool should exit within 30 seconds");
            copy.GetAwaiter().GetResult();
            proc.ExitCode.Should().Be(0, stderr.GetAwaiter().GetResult());
            return stdout.ToArray();
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    private static double[] Numbers(string text) =>
        text.Split(' ', System.StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
}
