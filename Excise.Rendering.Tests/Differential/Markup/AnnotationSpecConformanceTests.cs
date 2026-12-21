using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Markup;

/// <summary>
/// Annotation behaviour checked against ISO 32000-2:2020 §12.5 rather than against excise.
/// Saved entries are read back by qpdf, round-trip fixtures are written by mutool, and the
/// display rules are the spec's. A test whose expectation excise does not meet yet is skipped
/// with the issue that tracks it (#2502-#2508; index comment on #2378).
/// What other tests already pin: Hidden, NoView and Print on screen and paper
/// (<see cref="AnnotationPrintIntentTests"/>, against Ghostscript), /Rect, /QuadPoints, /InkList,
/// /Vertices and /L (<see cref="AnnotationStructuralOracleTests"/>), and preservation of the
/// subtypes excise cannot author (<see cref="UnauthoredAnnotationPreservationTests"/>).
/// </summary>
[Trait("Kind", "Oracle")]
public sealed partial class AnnotationSpecConformanceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-annot-spec-{Guid.NewGuid():N}");

    public AnnotationSpecConformanceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* temp dir */ }
    }

    // ── Saved entries ────────────────────────────────────────────────────────

    /// <summary>
    /// §12.5.6.4 Table 175 and §12.5.6.14 Table 186: a note saves its icon name, its author,
    /// the NoZoom and NoRotate it always behaves as, and a /Popup that points back with /Parent.
    /// A note authored closed says so on both the note and the popup (/Open defaults to false).
    /// </summary>
    [Fact]
    public void Text_SavesIconAuthorFlagsAndALinkedClosedPopup()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var path = Save(doc => doc.AddTextAnnotation(
            1, new PdfRectangle(400, 700, 417, 717), "note body", "Reviewer", open: false,
            withPopup: true, popupRect: new PdfRectangle(420, 600, 620, 717)));

        var objects = QpdfObjects.Read(path);
        var note = objects.Annotations("Text").Single();

        objects.Name(note, "/Name").Should().BeOneOf(StandardTextIcons);
        objects.Text(note, "/T").Should().Be("Reviewer");
        objects.Text(note, "/Contents").Should().Be("note body");
        var flags = (PdfAnnotationFlags)objects.Int(note, "/F");
        flags.Should().HaveFlag(PdfAnnotationFlags.Print);
        flags.Should().HaveFlag(PdfAnnotationFlags.NoZoom);
        flags.Should().HaveFlag(PdfAnnotationFlags.NoRotate);
        objects.BoolOrDefault(note, "/Open", false).Should().BeFalse();

        var popup = objects.Target(note, "/Popup");
        popup.Should().NotBeNull("a note's comment window is its /Popup (§12.5.6.14)");
        objects.Name(popup!.Value, "/Subtype").Should().Be("/Popup");
        objects.Ref(popup.Value, "/Parent").Should().Be(objects.RefOf(note));
        objects.BoolOrDefault(popup.Value, "/Open", false).Should().BeFalse();
        objects.PageAnnots().Should().Contain(objects.RefOf(popup.Value),
            "a popup is an annotation in its own right and is listed in the page's /Annots");
    }

    /// <summary>§12.5.6.2 Table 172: a reply names its parent with an indirect /IRT, and /RT is R or Group.</summary>
    [Fact]
    public void Reply_SavesIrtAsAReferenceToTheParent()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var path = Save(doc =>
        {
            var parent = doc.AddSquareAnnotation(1, new PdfRectangle(72, 600, 200, 700), "parent");
            var reply = doc.AddTextAnnotation(1, new PdfRectangle(210, 680, 227, 697), "reply");
            reply.SetReplyTo(doc, parent);
        });

        var objects = QpdfObjects.Read(path);
        var parentRef = objects.RefOf(objects.Annotations("Square").Single());
        var reply = objects.Annotations("Text").Single();
        objects.Ref(reply, "/IRT").Should().Be(parentRef);
        objects.Name(reply, "/RT").Should().BeOneOf("/R", "/Group");
    }

    /// <summary>
    /// §12.5.2 Table 166, /AP: PDF 2.0 requires an appearance dictionary on every annotation
    /// except Popup, Link and Projection and those with a zero-size /Rect. Without one, every
    /// other reader draws its own idea of the annotation, and PDF/A rejects the file.
    /// </summary>
    [Theory]
    [InlineData("Underline")]
    [InlineData("StrikeOut")]
    [InlineData("Squiggly")]
    [InlineData("Square")]
    [InlineData("Circle")]
    [InlineData("FreeText")]
    [InlineData("Ink")]
    [InlineData("Line")]
    [InlineData("Polygon")]
    [InlineData("PolyLine")]
    [InlineData("Stamp")]
    public void Authored_HasANormalAppearanceStream(string kind) => AssertAuthoredHasAppearance(kind);

    [Fact(Skip = "#2502: a sticky note is saved with no /AP")]
    public void AuthoredText_HasANormalAppearanceStream() => AssertAuthoredHasAppearance("Text");

    [Fact(Skip = "#2503: a Highlight is saved with no /AP")]
    public void AuthoredHighlight_HasANormalAppearanceStream()
    {
        AssertAuthoredHasAppearance("Highlight");
        AssertAuthoredHasAppearance("HighlightLines");
    }

    private void AssertAuthoredHasAppearance(string kind)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(Mutool.IsAvailable, "mutool not installed");
        var path = Save(doc => Author(doc, kind));

        var objects = QpdfObjects.Read(path);
        var subtype = kind == "HighlightLines" ? "Highlight" : kind;
        var annot = objects.Annotations(subtype).Single();
        var normal = objects.NormalAppearance(annot);
        normal.Should().NotBeNull($"{subtype}: §12.5.2 requires /AP in PDF 2.0, and qpdf finds no /AP /N stream");

        MutoolAnnotations.Read(path).Single(a => a.Type == subtype).HasAppearance.Should().BeTrue(
            $"{subtype}: mutool must see the same /AP qpdf does");
    }

    /// <summary>
    /// §12.5.6.6 Table 177 and §12.7.4.3: /DA is required on a FreeText, and the font it names
    /// is a resource in the interactive form's /DR. A reader that regenerates the appearance
    /// from /DA (after an edit, or because it ignores /AP) has nothing to resolve /Helv against
    /// when the document has no /AcroForm /DR.
    /// </summary>
    [Fact(Skip = "#2504: FreeText /DA names /Helv, but the file has no /AcroForm /DR")]
    public void FreeText_DaFontIsADefaultResource()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var path = Save(doc => Author(doc, "FreeText"));

        var objects = QpdfObjects.Read(path);
        var annot = objects.Annotations("FreeText").Single();
        var da = objects.Text(annot, "/DA");
        da.Should().NotBeNullOrEmpty("§12.5.6.6 makes /DA required on a FreeText");

        var font = DaFont().Match(da!).Groups[1].Value;
        var acroForm = objects.Target(objects.Catalog(), "/AcroForm");
        acroForm.Should().NotBeNull($"/DA names /{font}, which §12.7.4.3 resolves in /AcroForm /DR");
        var dr = objects.Target(acroForm!.Value, "/DR");
        dr.Should().NotBeNull();
        var fonts = objects.Target(dr!.Value, "/Font");
        fonts.Should().NotBeNull();
        fonts!.Value.TryGetProperty("/" + font, out _).Should().BeTrue($"/DR /Font must define /{font}");
    }

    // ── Display behaviour ────────────────────────────────────────────────────

    /// <summary>
    /// §12.5.3 Table 167, NoZoom: the appearance is not scaled with the page's magnification;
    /// its upper-left corner stays fixed. The viewer's zoom is the render resolution, so the
    /// annotation is as many pixels wide at 144 dpi as at 72.
    /// </summary>
    [Fact(Skip = "#2505: NoZoom and NoRotate are ignored when drawing")]
    public void NoZoom_AppearanceKeepsItsScreenSizeWhenZoomed()
    {
        var path = Save(doc =>
        {
            var square = doc.AddSquareAnnotation(1, new PdfRectangle(100, 600, 160, 620), "nozoom", borderWidth: 2);
            square.RawDictionary.SetInt("F", (int)(PdfAnnotationFlags.Print | PdfAnnotationFlags.NoZoom));
        });

        var at72 = RedInkBounds(path, dpi: 72, rotate: 0);
        var at144 = RedInkBounds(path, dpi: 144, rotate: 0);

        at72.Width.Should().BeInRange(56, 64);
        at144.Width.Should().BeApproximately(at72.Width, 3, "NoZoom keeps the on-screen size at any zoom");
        at144.Height.Should().BeApproximately(at72.Height, 3);
        at144.Left.Should().BeApproximately(at72.Left * 2, 4, "the upper-left corner stays where the page puts it");
        at144.Top.Should().BeApproximately(at72.Top * 2, 4);
    }

    /// <summary>
    /// §12.5.3 Table 167, NoRotate: the appearance does not rotate with the page's /Rotate; it
    /// pivots on its upper-left corner and stays upright. A 60x20 box on a page turned 90° is
    /// still wide, not tall.
    /// </summary>
    [Fact(Skip = "#2505: NoZoom and NoRotate are ignored when drawing")]
    public void NoRotate_AppearanceStaysUprightOnARotatedPage()
    {
        var path = Save(doc =>
        {
            var square = doc.AddSquareAnnotation(1, new PdfRectangle(100, 600, 160, 620), "norotate", borderWidth: 2);
            square.RawDictionary.SetInt("F", (int)(PdfAnnotationFlags.Print | PdfAnnotationFlags.NoRotate));
        });

        var turned = RedInkBounds(path, dpi: 72, rotate: 90);
        turned.Width.Should().BeGreaterThan(turned.Height * 2, "NoRotate keeps the box upright on a /Rotate 90 page");
    }

    /// <summary>Control for the two tests above: without the flags the box does scale and rotate.</summary>
    [Fact]
    public void WithoutNoZoomOrNoRotate_AppearanceScalesAndRotatesWithThePage()
    {
        var path = Save(doc => doc.AddSquareAnnotation(1, new PdfRectangle(100, 600, 160, 620), "plain", borderWidth: 2));

        var at72 = RedInkBounds(path, dpi: 72, rotate: 0);
        RedInkBounds(path, dpi: 144, rotate: 0).Width.Should().BeApproximately(at72.Width * 2, 4);
        var turned = RedInkBounds(path, dpi: 72, rotate: 90);
        turned.Height.Should().BeGreaterThan(turned.Width * 2);
    }

    /// <summary>
    /// §12.5.6.4 and §12.5.6.14: a closed note shows only its icon (drawn at a fixed size,
    /// whatever its /Rect) and its popup window starts closed. excise draws an open card instead.
    /// The note here is the shape excise's own window authors: a card-sized /Rect, no /AP.
    /// </summary>
    [Fact]
    public void ClosedNote_IsDrawnAsAnIconNotAnOpenWindow()
    {
        var path = Save(doc => doc.AddTextAnnotation(
            1, new PdfRectangle(100, 500, 300, 650), "A long comment that would fill a card", open: false,
            withPopup: true));

        var ink = InkBounds(path, dpi: 72, rotate: 0, IsNotWhite);
        ink.Width.Should().BeLessThanOrEqualTo(32, "a closed note is an icon, about 20 pt square in every reader");
        ink.Height.Should().BeLessThanOrEqualTo(32);
    }

    /// <summary>
    /// §12.5.6.14: a popup with /Open true is displayed open, at its own /Rect, showing the
    /// parent's /Contents. The file comes from mutool, so the note has its own icon /AP.
    /// </summary>
    [Fact(Skip = "#2507: a popup saved open by another program is not shown")]
    public void OpenPopupFromAnotherProgram_IsShownAtItsRect()
    {
        OracleTools.Require(Mutool.IsAvailable, "mutool not installed");
        var path = MutoolFixture();

        // mutool wrote the open note's popup at /Rect [300 600 500 700]; at 72 dpi on a 792 pt
        // page that is x 300..500, y 92..192 in pixels.
        var inside = CountInk(path, new SKRectI(305, 97, 495, 187));
        inside.Should().BeGreaterThan(500, "the open popup window is drawn where its /Rect says");
    }

    /// <summary>
    /// The same file's closed note (popup /Open false) shows no window. Passes today because
    /// excise draws the note's own /AP icon; pins it so a fix for the open case cannot open
    /// every popup.
    /// </summary>
    [Fact]
    public void ClosedPopupFromAnotherProgram_IsNotShown()
    {
        OracleTools.Require(Mutool.IsAvailable, "mutool not installed");
        var path = MutoolFixture();

        // The closed note's popup: mutool's default /Rect [32 680 232 780], pixels y 12..112.
        // Its icon sits at x 41..59, so the count starts right of it.
        CountInk(path, new SKRectI(70, 15, 230, 110)).Should().Be(0, "a closed popup is not displayed");
    }

    // ── Round trip of annotations another program made ───────────────────────

    /// <summary>
    /// Every annotation mutool writes (all the markup types, Popup, FileAttachment, Link and
    /// Redact) keeps every entry, value and link through an excise open and save, as qpdf
    /// reads both files.
    /// </summary>
    [Fact]
    public void OtherProgramsAnnotations_SurviveOpenAndSave()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(Mutool.IsAvailable, "mutool not installed");
        var source = MutoolFixture();
        var saved = Path.Combine(_dir, "resaved.pdf");
        using (var doc = PdfDocument.Open(File.ReadAllBytes(source)))
            doc.Save(saved);

        var before = QpdfObjects.Read(source);
        var after = QpdfObjects.Read(saved);
        var beforeByKey = before.AllAnnotations().ToDictionary(before.Identity);
        var afterByKey = after.AllAnnotations().ToDictionary(after.Identity);

        beforeByKey.Keys.Should().HaveCountGreaterThanOrEqualTo(19, "the fixture covers every type excise displays");
        afterByKey.Keys.Should().BeEquivalentTo(beforeByKey.Keys, "no annotation is lost or gained");
        foreach (var (key, original) in beforeByKey)
            QpdfObjects.AssertSubset(before, original, after, afterByKey[key], key, depth: 0);
    }

    /// <summary>
    /// Editing a note another program made changes /Contents and /M and nothing else: its icon
    /// name, colour, flags, appearance and popup link stay.
    /// </summary>
    [Fact]
    public void EditingAnotherProgramsNote_KeepsEverythingElse()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(Mutool.IsAvailable, "mutool not installed");
        var source = MutoolFixture();
        var saved = Path.Combine(_dir, "edited.pdf");
        using (var doc = PdfDocument.Open(File.ReadAllBytes(source)))
        {
            var note = doc.GetPage(1).GetAnnotations().First(a =>
                a.Subtype == PdfAnnotationSubtype.Text && a.Contents == "other-tool note");
            doc.UpdateTextAnnotation(1, note, "edited in excise", open: null);
            doc.Save(saved);
        }

        var before = QpdfObjects.Read(source);
        var after = QpdfObjects.Read(saved);
        var original = before.Annotations("Text").Single(a => before.Text(a, "/Contents") == "other-tool note");
        var edited = after.Annotations("Text").Single(a => after.Text(a, "/Contents") == "edited in excise");

        after.Text(edited, "/M").Should().MatchRegex(@"^D:\d{14}", "§12.5.2: an edit updates /M with a PDF date");
        foreach (var key in new[] { "/Name", "/C", "/F", "/T", "/Rect" })
            QpdfObjects.AssertSubset(before, original.GetProperty(key), after, edited.GetProperty(key), key, depth: 1);
        after.NormalAppearance(edited).Should().NotBeNull("the note's own icon appearance is kept");
        var popup = after.Target(edited, "/Popup");
        popup.Should().NotBeNull();
        after.Ref(popup!.Value, "/Parent").Should().Be(after.RefOf(edited));
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static readonly string[] StandardTextIcons =
        ["/Comment", "/Key", "/Note", "/Help", "/NewParagraph", "/Paragraph", "/Insert"];

    private static readonly PdfRectangle Box = new(72, 600, 300, 660);

    [GeneratedRegex(@"/([^\s/]+)\s+[\d.]+\s+Tf")]
    private static partial Regex DaFont();

    private static void Author(PdfDocument doc, string kind)
    {
        switch (kind)
        {
            case "Text": doc.AddTextAnnotation(1, new PdfRectangle(400, 700, 417, 717), "x", withPopup: true); break;
            case "Highlight": doc.AddHighlightAnnotation(1, Box, "x"); break;
            case "HighlightLines": doc.AddHighlightAnnotation(1, [Box, new PdfRectangle(72, 560, 200, 590)], "x"); break;
            case "Underline": doc.AddUnderlineAnnotation(1, Box, "x"); break;
            case "StrikeOut": doc.AddStrikeOutAnnotation(1, Box, "x"); break;
            case "Squiggly": doc.AddSquigglyAnnotation(1, Box, "x"); break;
            case "Square": doc.AddSquareAnnotation(1, Box, "x"); break;
            case "Circle": doc.AddCircleAnnotation(1, Box, "x"); break;
            case "FreeText": doc.AddFreeTextAnnotation(1, Box, "x"); break;
            case "Stamp": doc.AddStampAnnotation(1, Box, "Approved", "x"); break;
            case "Ink": doc.AddInkAnnotation(1, [[(80.0, 610.0), (290.0, 650.0)]], "x"); break;
            case "Line": doc.AddLineAnnotation(1, 80, 610, 290, 650, "x"); break;
            case "Polygon": doc.AddPolygonAnnotation(1, [(80.0, 610.0), (200.0, 655.0), (290.0, 610.0)], "x"); break;
            case "PolyLine": doc.AddPolyLineAnnotation(1, [(80.0, 610.0), (200.0, 655.0), (290.0, 610.0)], "x"); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    private string Save(Action<PdfDocument> author)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        using var doc = PdfDocument.CreateNew();
        doc.Pages.AddBlank();
        author(doc);
        doc.Save(path);
        return path;
    }

    private static SKRect RedInkBounds(string path, int dpi, int rotate) =>
        InkBounds(path, dpi, rotate, c => c.Alpha > 40 && c.Red > 150 && c.Green < 100 && c.Blue < 100);

    private static bool IsNotWhite(SKColor c) => c.Alpha > 40 && (c.Red < 235 || c.Green < 235 || c.Blue < 235);

    private static SKRect InkBounds(string path, int dpi, int rotate, Func<SKColor, bool> isInk)
    {
        using var doc = PdfDocument.Open(File.ReadAllBytes(path));
        if (rotate != 0) doc.GetPage(1).Rotation = rotate;
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = dpi })!;
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                if (!isInk(bitmap.GetPixel(x, y))) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        }
        right.Should().BeGreaterThanOrEqualTo(0, "the annotation must draw something to measure");
        return new SKRect(left, top, right + 1, bottom + 1);
    }

    private static int CountInk(string path, SKRectI area)
    {
        using var doc = PdfDocument.Open(File.ReadAllBytes(path));
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 })!;
        var count = 0;
        for (var y = area.Top; y < area.Bottom; y++)
            for (var x = area.Left; x < area.Right; x++)
                if (IsNotWhite(bitmap.GetPixel(x, y))) count++;
        return count;
    }

    /// <summary>
    /// A page of annotations written by MuPDF's own annotation API: every markup type with
    /// mutool's appearance streams, a closed and an open note with popups, a FileAttachment,
    /// a Redact and a URI Link. Built at test time, so the fixture is mutool's work, not ours.
    /// </summary>
    private string MutoolFixture()
    {
        var script = Path.Combine(_dir, "make-annots.js");
        var output = Path.Combine(_dir, "mutool-annots.pdf");
        if (File.Exists(output)) return output;
        File.WriteAllText(script, MutoolScript);
        var run = ReferenceProcess.Run("mutool", ["run", script, output], 30_000);
        run.ExitCode.Should().Be(0, $"mutool must build the fixture: {run.Stderr}");
        return output;
    }

    // mutool's JavaScript API places annotations in top-left page coordinates.
    private const string MutoolScript = """
        var out = scriptArgs[0];
        var doc = new PDFDocument();
        doc.insertPage(-1, doc.addPage([0, 0, 612, 792], 0, null, ""));
        var p = doc.loadPage(0);
        function mk(type, rect, contents) {
          var a = p.createAnnotation(type);
          if (rect) a.setRect(rect);
          a.setContents(contents);
          a.setAuthor("Other Tool");
          return a;
        }
        var t = mk("Text", [40, 40, 60, 60], "other-tool note"); t.setIcon("Comment"); t.setIsOpen(false); t.update();
        var t2 = mk("Text", [40, 100, 60, 120], "open note"); t2.setIsOpen(true); t2.update();
        t2.getObject().get("Popup").put("Rect", [300, 600, 500, 700]);
        t2.getObject().get("Popup").put("Open", true);
        mk("FreeText", [100, 200, 300, 240], "free text").update();
        ["Highlight", "Underline", "StrikeOut", "Squiggly"].forEach(function (s, i) {
          var a = mk(s, null, s);
          a.setQuadPoints([[100, 330 + i * 20, 250, 330 + i * 20, 100, 345 + i * 20, 250, 345 + i * 20]]);
          a.update();
        });
        var ink = mk("Ink", null, "ink"); ink.setInkList([[[100, 450], [150, 480], [200, 450]]]); ink.update();
        var ln = mk("Line", null, "line"); ln.setLine([100, 500], [300, 520]); ln.setLineEndingStyles("None", "OpenArrow"); ln.update();
        mk("Square", [320, 300, 400, 360], "square").update();
        mk("Circle", [420, 300, 500, 360], "circle").update();
        var pg = mk("Polygon", null, "polygon"); pg.setVertices([[320, 400], [400, 450], [480, 400]]); pg.update();
        var pl = mk("PolyLine", null, "polyline"); pl.setVertices([[320, 470], [400, 520], [480, 470]]); pl.update();
        var st = mk("Stamp", [320, 540, 500, 600], "stamp"); st.setIcon("Approved"); st.update();
        var ef = doc.addStream("hello attachment", { Type: doc.newName("EmbeddedFile") });
        var fs = doc.addObject({ Type: doc.newName("Filespec"), F: "hello.txt", UF: "hello.txt", EF: { F: ef } });
        var fa = mk("FileAttachment", [40, 600, 60, 620], "attachment"); fa.getObject().put("FS", fs); fa.update();
        var rd = mk("Redact", null, "redact"); rd.setQuadPoints([[100, 620, 250, 620, 100, 640, 250, 640]]); rd.update();
        p.createLink([100, 660, 300, 680], "https://example.com/");
        doc.save(out);
        """;

    private sealed record MutoolAnnotation(string Type, int Flags, bool HasAppearance);

    /// <summary>MuPDF's own reading of the annotations, through <c>mutool run</c>.</summary>
    private static class MutoolAnnotations
    {
        private const string Script = """
            var doc = Document.openDocument(scriptArgs[0]);
            var out = [];
            var annots = doc.loadPage(0).getAnnotations();
            for (var j = 0; j < annots.length; j++) {
              var a = annots[j];
              var ap = a.getObject().get("AP");
              out.push({ type: a.getType(), flags: a.getFlags(), ap: ap.isDictionary() && ap.get("N").isStream() });
            }
            print(JSON.stringify(out));
            """;

        public static IReadOnlyList<MutoolAnnotation> Read(string pdf)
        {
            var script = Path.Combine(Path.GetDirectoryName(pdf)!, "read-annots.js");
            File.WriteAllText(script, Script);
            var run = ReferenceProcess.Run("mutool", ["run", script, pdf], 30_000);
            run.ExitCode.Should().Be(0, run.Stderr);
            using var json = JsonDocument.Parse(run.Stdout);
            return json.RootElement.EnumerateArray()
                .Select(e => new MutoolAnnotation(
                    e.GetProperty("type").GetString()!, e.GetProperty("flags").GetInt32(), e.GetProperty("ap").GetBoolean()))
                .ToList();
        }
    }

    /// <summary>
    /// qpdf's object graph (JSON v2) and the few lookups these tests need. Values are qpdf's
    /// encoding: names keep their slash, text strings carry a <c>u:</c> prefix, references are
    /// <c>"N 0 R"</c>.
    /// </summary>
    private sealed partial class QpdfObjects
    {
        private readonly Dictionary<string, JsonElement> _byRef;
        private readonly string _root;

        private QpdfObjects(Dictionary<string, JsonElement> byRef, string root)
        {
            _byRef = byRef;
            _root = root;
        }

        public static QpdfObjects Read(string path)
        {
            var qpdf = QpdfReferenceTool.JsonKey(path, "qpdf");
            qpdf.Should().NotBeNull("qpdf must read the file");
            var byRef = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            string? root = null;
            foreach (var entry in qpdf!.Value[1].EnumerateObject())
            {
                if (entry.Name == "trailer")
                {
                    root = entry.Value.GetProperty("value").GetProperty("/Root").GetString();
                    continue;
                }
                if (!entry.Name.StartsWith("obj:", StringComparison.Ordinal)) continue;
                var value = entry.Value.TryGetProperty("value", out var v) ? v
                    : entry.Value.GetProperty("stream").GetProperty("dict");
                byRef[entry.Name["obj:".Length..]] = value;
            }
            root.Should().NotBeNull("the trailer names the catalog");
            return new QpdfObjects(byRef, root!);
        }

        public JsonElement Catalog() => _byRef[_root];

        public IEnumerable<JsonElement> AllAnnotations() =>
            PageAnnots().Select(r => _byRef[r]);

        public IEnumerable<JsonElement> Annotations(string subtype) =>
            AllAnnotations().Where(a => Name(a, "/Subtype") == "/" + subtype);

        public IReadOnlyList<string> PageAnnots()
        {
            var page = _byRef.Values.First(v => v.ValueKind == JsonValueKind.Object && Name(v, "/Type") == "/Page");
            var annots = Resolve(page.GetProperty("/Annots"));
            return annots.EnumerateArray().Select(e => e.GetString()!).ToList();
        }

        public string RefOf(JsonElement dict) =>
            _byRef.First(kv => kv.Value.ValueKind == JsonValueKind.Object && kv.Value.GetRawText() == dict.GetRawText()).Key;

        public string? Ref(JsonElement dict, string key) =>
            dict.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && IsRef(v.GetString()!) ? v.GetString() : null;

        public JsonElement? Target(JsonElement dict, string key) =>
            dict.TryGetProperty(key, out var v) ? Resolve(v) : null;

        public string? Name(JsonElement dict, string key) =>
            dict.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        public string? Text(JsonElement dict, string key)
        {
            if (!dict.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String) return null;
            var s = v.GetString()!;
            return s.StartsWith("u:", StringComparison.Ordinal) ? s[2..] : s;
        }

        public int Int(JsonElement dict, string key) => dict.GetProperty(key).GetInt32();

        public bool BoolOrDefault(JsonElement dict, string key, bool fallback) =>
            dict.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

        /// <summary>/AP /N as a stream dictionary, or null when absent or not a stream.</summary>
        public JsonElement? NormalAppearance(JsonElement annot)
        {
            if (Target(annot, "/AP") is not { ValueKind: JsonValueKind.Object } ap) return null;
            if (!ap.TryGetProperty("/N", out var n) || n.ValueKind != JsonValueKind.String) return null;
            return _byRef.TryGetValue(n.GetString()!, out var form) && form.TryGetProperty("/BBox", out _) ? form : null;
        }

        /// <summary>What an annotation is, independent of object numbers: subtype plus its text or target.</summary>
        public string Identity(JsonElement annot)
        {
            var subtype = Name(annot, "/Subtype");
            if (subtype == "/Popup" && Target(annot, "/Parent") is { } parent)
                return $"{subtype}|{Text(parent, "/Contents")}";
            if (subtype == "/Link" && Target(annot, "/A") is { } action)
                return $"{subtype}|{Text(action, "/URI")}";
            return $"{subtype}|{Text(annot, "/Contents")}";
        }

        public JsonElement Resolve(JsonElement value) =>
            value.ValueKind == JsonValueKind.String && IsRef(value.GetString()!) && _byRef.TryGetValue(value.GetString()!, out var t)
                ? t
                : value;

        private static bool IsRef(string s) => RefPattern().IsMatch(s);

        [GeneratedRegex(@"^\d+ \d+ R$")]
        private static partial Regex RefPattern();

        // Entries a full rewrite may legitimately change: stream framing, and back-links that
        // would loop (/P is the page, /Parent the note, both checked elsewhere).
        private static readonly HashSet<string> Unchecked = ["/Length", "/Filter", "/DecodeParms", "/P", "/Parent"];

        /// <summary>
        /// Every entry of <paramref name="expected"/> is in <paramref name="actual"/> with the same
        /// value, references followed into their targets (two levels deep).
        /// </summary>
        public static void AssertSubset(
            QpdfObjects before, JsonElement expected, QpdfObjects after, JsonElement actual, string where, int depth)
        {
            var e = before.Resolve(expected);
            var a = after.Resolve(actual);
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    a.ValueKind.Should().Be(JsonValueKind.Object, $"{where} is a dictionary");
                    if (depth > 2) return;
                    foreach (var p in e.EnumerateObject())
                    {
                        if (Unchecked.Contains(p.Name)) continue;
                        a.TryGetProperty(p.Name, out var av).Should().BeTrue($"{where} {p.Name} must survive the save");
                        AssertSubset(before, p.Value, after, av, $"{where} {p.Name}", depth + 1);
                    }
                    break;
                case JsonValueKind.Array:
                    a.ValueKind.Should().Be(JsonValueKind.Array, $"{where} is an array");
                    a.GetArrayLength().Should().Be(e.GetArrayLength(), $"{where} keeps its length");
                    for (var i = 0; i < e.GetArrayLength(); i++)
                        AssertSubset(before, e[i], after, a[i], $"{where}[{i}]", depth + 1);
                    break;
                case JsonValueKind.Number:
                    a.GetDouble().Should().BeApproximately(e.GetDouble(), 0.01, where);
                    break;
                default:
                    a.GetRawText().Should().Be(e.GetRawText(), where);
                    break;
            }
        }
    }
}
