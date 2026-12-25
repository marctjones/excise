using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using AwesomeAssertions.Execution;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Printing;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace Excise.App.Tests.Printing;

/// <summary>
/// Prints through the operating system to a printer that keeps what it is sent, and checks that (#2374).
/// Everything runs as in the app but the dialog, whose answers are given. The tests add a printer to the
/// computer, so they run only when asked for: <c>scripts/run-print-tests.sh</c> or <c>.ps1</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class PrintedPaperTests(UnattendedPrinting printers) : IClassFixture<UnattendedPrinting>, IDisposable
{
    /// <summary>The share of a sheet that two renderers may draw differently. Measured in the tests' output.</summary>
    private const double Alike = 0.005;

    private readonly string _folder = Directory.CreateTempSubdirectory("excise-printing-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<PrintRoute> Routes => new(UnattendedPrinting.RoutesHere);

    [Theory, MemberData(nameof(Routes))]
    public async Task EveryPage_IsPrintedAsExciseDrawsIt(PrintRoute route)
    {
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(Rulers((612, 792), (612, 792), (612, 792)));

        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.Letter), 1, 2, 3);
    }

    [Theory, MemberData(nameof(Routes))]
    public async Task OnlyTheChosenPages_ArePrinted(PrintRoute route)
    {
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(Rulers([.. Enumerable.Repeat((612, 792), 6)]));

        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.Letter) { Pages = new(3, 5) }, 3, 4, 5);
    }

    [Theory, MemberData(nameof(Routes))]
    public async Task ThePaperChosen_IsThePaperPrintedOn(PrintRoute route)
    {
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(Rulers((595, 842), (595, 842)));

        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.A4), 1, 2);
    }

    /// <summary>A page wider than it is high is printed along the paper, whatever the pages around it are.</summary>
    [Theory, MemberData(nameof(Routes))]
    public async Task WideAndUprightPages_EachFillTheirSheet(PrintRoute route)
    {
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(Rulers((612, 792), (792, 612), (612, 792)));

        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.Letter), 1, 2, 3);
    }

    [Theory, MemberData(nameof(Routes))]
    public async Task ADocumentOfWidePages_IsPrintedLandscape(PrintRoute route)
    {
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(Rulers((792, 612), (792, 612)));

        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.Letter), 1, 2);
    }

    [Theory, MemberData(nameof(Routes))]
    public async Task ASmallPage_IsEnlargedOnlyWhenAsked(PrintRoute route)
    {
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(Rulers((288, 432)));

        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.Letter), 1);
        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.Letter) { Scaling = PrintScalingMode.FitToPage }, 1);
    }

    /// <summary>A page of exactly the paper's size, which macOS shrinks but does not center by itself.</summary>
    [Theory, MemberData(nameof(Routes))]
    public async Task APageOfThePapersSize_IsShrunkAndCentered(PrintRoute route)
    {
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(Rulers((612, 792), (792, 612)));

        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.Letter) { Scaling = PrintScalingMode.ShrinkOversized }, 1, 2);
        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.Letter) { Scaling = PrintScalingMode.FitToPage }, 1, 2);
    }

    [Theory, MemberData(nameof(Routes))]
    public async Task ALargePage_IsShrunkToThePaper(PrintRoute route)
    {
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(Rulers((792, 1224)));

        await PrintAndCompareAsync(printing, document, new PrintChoice(PrintPaper.Letter) { Scaling = PrintScalingMode.ShrinkOversized }, 1);
    }

    [Theory, MemberData(nameof(Routes))]
    public async Task ThreeCopies_AreThreeOfEachPage(PrintRoute route)
    {
        Assert.SkipWhen(route == PrintRoute.Windows, "Windows makes the copies itself, from its dialog");
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(Rulers((612, 792), (612, 792)));

        var job = await PrintAsync(printing, document, new PrintChoice(PrintPaper.Letter) { Copies = 3 });

        // A printer that can repeat a document is told to; for one that cannot, the document holds the copies.
        using var paper = new PrintedPaper(job.Document);
        (paper.SheetCount * job.Copies).Should().Be(6);
    }

    /// <summary>
    /// Real documents: a report with a map of blended shapes, which other print code turned black, a form,
    /// and text in many scripts.
    /// </summary>
    [Theory]
    [MemberData(nameof(Documents))]
    public async Task ARealDocument_IsPrintedAsExciseDrawsIt(PrintRoute route, string name)
    {
        var printing = await printers.StartAsync(route);
        using var document = PdfDocument.Open(File.ReadAllBytes(Sample(name)));

        await PrintAndCompareAsync(
            printing, document, new PrintChoice(PrintPaper.Letter) { Scaling = PrintScalingMode.ShrinkOversized },
            [.. Enumerable.Range(1, document.PageCount)]);
    }

    public static TheoryData<PrintRoute, string> Documents => new(
        from route in UnattendedPrinting.RoutesHere
        from name in new[]
        {
            "usgs-fs-2020-3001-north-slope-oil-gas-assessment.pdf",
            "birth-certificate-request-scrambled.pdf",
            "multilingual-noto-cjk.pdf",
        }
        select (route, name));

    /// <summary>What cannot be seen on the page, or is marked to be redacted, does not reach the printer.</summary>
    [Theory, MemberData(nameof(Routes))]
    public async Task HiddenContent_DoesNotReachThePrinter(PrintRoute route)
    {
        var printing = await printers.StartAsync(route);
        const string shown = """
            BT /F1 14 Tf 72 700 Td (Plain words) Tj ET
            0 g 70 645 200 20 re f
            """;
        using var document = PdfDocument.Open(Pdf(
            """
            /OpenAction << /S /JavaScript /JS (app.alert\("planted secret"\)) >>
            /Names << /EmbeddedFiles << /Names [(planted-secret.txt) << /Type /Filespec /F (planted-secret.txt) /EF << /F 4 0 R >> >>] >> >>
            """,
            "BT /F1 14 Tf 72 650 Td (Covered secret) Tj ET\n" + shown + """

            1 g BT /F1 14 Tf 72 500 Td (White secret) Tj ET
            0 g BT /F1 14 Tf 3 Tr 72 450 Td (Invisible secret) Tj 0 Tr ET
            BT /F1 14 Tf 700 400 Td (Outside secret) Tj ET
            q 72 300 5 5 re W n BT /F1 14 Tf 72 280 Td (Clipped secret) Tj ET Q
            BT /F1 14 Tf 72 200 Td (Marked secret) Tj ET
            """,
            (612, 792)));
        // The same page as a person sees it, with the box of the redaction.
        using var seen = PdfDocument.Open(Pdf("", shown + "\n0 g 60 190 150 30 re f", (612, 792)));
        var mark = new PendingRedaction
        {
            PageNumber = 1,
            PageArea = PdfPageRect.FromContentPoints(1, new PdfRectangle(60, 190, 210, 220)),
            PageIdentity = document.Pages[0].Dictionary,
        };
        var choice = new PrintChoice(PrintPaper.Letter);

        var job = await PrintAsync(printing, document, choice, mark);

        using var paper = new PrintedPaper(job.Document);
        using var printed = paper.Draw(1);
        using var expected = PrintedPaper.Expected(seen, 1, choice, printing.Margin);
        using var scope = new AssertionScope();
        PrintedPaper.Difference(expected, printed).Should().BeLessThan(Alike, "only what is seen is printed");
        CheckText(paper, readable: route == PrintRoute.Cups);
        if (printing.HandedOver is { } file)
        {
            using var handedOver = new PrintedPaper(file);
            CheckText(handedOver, readable: true);
        }

        static void CheckText(PrintedPaper paper, bool readable)
        {
            if (readable)
                paper.Text.Should().Contain("Plain words", "the check can read this file");
            paper.Text?.Should().NotContain("secret");
            paper.Unpacked?.Should().NotContainEquivalentOf("secret").And.NotContain("JavaScript").And.NotContain("EmbeddedFile");
        }
    }

    /// <summary>The comparison above is worth something only if it sees what can go wrong. Needs no printer.</summary>
    [Fact]
    public void TheComparison_SeesAWrongPageShiftSizeAndTurn()
    {
        using var document = PdfDocument.Open(Rulers((612, 792), (612, 792), (595, 842)));
        var letter = new PrintChoice(PrintPaper.Letter);
        using var page = PrintedPaper.Expected(document, 1, letter);
        using var other = PrintedPaper.Expected(document, 2, letter);
        using var smaller = PrintedPaper.Expected(document, 1, letter with { Scaling = PrintScalingMode.FitToPage });
        using var otherPaper = PrintedPaper.Expected(document, 1, new PrintChoice(PrintPaper.A4));
        using var shifted = Redraw(page, canvas => canvas.Translate(PrintedPaper.Dpi / 24f, 0));
        using var upsideDown = Redraw(page, canvas => canvas.RotateDegrees(180, page.Width / 2f, page.Height / 2f));

        using var scope = new AssertionScope();
        PrintedPaper.Difference(page, page).Should().Be(0);
        PrintedPaper.Difference(page, other).Should().BeGreaterThan(Alike, "the number on the page differs");
        PrintedPaper.Difference(page, smaller).Should().BeGreaterThan(Alike);
        PrintedPaper.Difference(page, shifted).Should().BeGreaterThan(Alike, "a millimetre is visible");
        PrintedPaper.Difference(page, upsideDown).Should().BeGreaterThan(Alike);
        PrintedPaper.Difference(page, otherPaper).Should().Be(1);

        static SKBitmap Redraw(SKBitmap picture, Action<SKCanvas> move)
        {
            var moved = new SKBitmap(picture.Info);
            using var canvas = new SKCanvas(moved);
            canvas.Clear(SKColors.White);
            move(canvas);
            canvas.DrawBitmap(picture, 0, 0);
            return moved;
        }
    }

    // ── printing ──

    private async Task PrintAndCompareAsync(IUnattendedPrinting printing, PdfDocument document, PrintChoice choice, params int[] pages)
    {
        var job = await PrintAsync(printing, document, choice);

        using var paper = new PrintedPaper(job.Document);
        using var scope = new AssertionScope();
        job.Copies.Should().Be(1);
        paper.SheetCount.Should().Be(pages.Length);
        for (var sheet = 1; sheet <= Math.Min(paper.SheetCount, pages.Length); sheet++)
        {
            using var printed = paper.Draw(sheet);
            using var expected = PrintedPaper.Expected(document, pages[sheet - 1], choice, printing.Margin);
            var difference = PrintedPaper.Difference(expected, printed);
            TestContext.Current.TestOutputHelper?.WriteLine($"sheet {sheet}: {difference:P2} differs");
            if (difference >= Alike)
                Keep(sheet, expected, printed);
            difference.Should().BeLessThan(Alike, $"sheet {sheet} is page {pages[sheet - 1]} as Excise draws it");
        }
    }

    private async Task<ReceivedJob> PrintAsync(
        IUnattendedPrinting printing, PdfDocument document, PrintChoice choice, params PendingRedaction[] marks)
    {
        var workflow = new DocumentPrintWorkflowService(
            new RedactionWorkflowService(
                new RedactionService(NullLogger<RedactionService>.Instance, NullLoggerFactory.Instance),
                NullLogger<RedactionWorkflowService>.Instance),
            printing.Answering(choice),
            NullLogger<DocumentPrintWorkflowService>.Instance,
            () => _folder);
        var result = await workflow.PrintAsync(
            new DocumentPrintJob(document, marks, [], RedactionOptions.Default, "Excise print test", choice.Scaling, Owner: null));
        result.Print.Outcome.Should().Be(DocumentPrintOutcome.Printed, result.Print.Error);
        return await printing.ReceiveAsync();
    }

    /// <summary>For looking at a failure: <c>EXCISE_PRINT_TESTS_KEEP</c> names a folder for the pictures.</summary>
    private static void Keep(int sheet, SKBitmap expected, SKBitmap printed)
    {
        if (Environment.GetEnvironmentVariable("EXCISE_PRINT_TESTS_KEEP") is not { Length: > 0 } folder)
            return;
        Directory.CreateDirectory(folder);
        var test = string.Concat((TestContext.Current.TestMethod?.MethodName ?? "print").Take(60));
        foreach (var (name, picture) in new[] { ("expected", expected), ("printed", printed) })
        {
            using var image = File.Create(Path.Combine(folder, $"{test}-{Guid.NewGuid().ToString("N")[..4]}-{sheet}-{name}.png"));
            picture.Encode(image, SKEncodedImageFormat.Png, 100);
        }
    }

    // ── documents ──

    private static string Sample(string name)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            var path = Path.Combine(folder.FullName, "test-pdfs", "sample-pdfs", name);
            if (File.Exists(path))
                return path;
        }
        throw new FileNotFoundException($"test-pdfs/sample-pdfs/{name} is missing.");
    }

    /// <summary>
    /// Pages that show a shift, a turn, a mirror image, a wrong size and a wrong page: a frame half an inch from the
    /// edges, a different mark in each corner, the page's number in large type, colors, grays and thin lines.
    /// </summary>
    private static byte[] Rulers(params (int Width, int Height)[] sizes) => Pdf(
        "",
        [.. sizes.Select((size, index) => (string.Create(CultureInfo.InvariantCulture, $"""
            1 w 36 36 {size.Width - 72} {size.Height - 72} re S
            0 g 36 {size.Height - 66} 30 30 re f
            1 0 0 rg {size.Width - 56} {size.Height - 56} 20 20 re f
            0 0 1 rg 36 36 20 20 re f
            0 0.6 0 RG 6 w {size.Width - 66} 39 m {size.Width - 39} 66 l S 0 G
            0.25 g 80 100 30 30 re f 0.5 g 110 100 30 30 re f 0.75 g 140 100 30 30 re f
            0 g 0.25 w 80 150 m 200 150 l S 0.5 w 80 156 m 200 156 l S 2 w 80 162 m 200 162 l S
            BT /F1 120 Tf 80 200 Td ({index + 1}) Tj ET
            BT /F1 12 Tf 80 180 Td (Page {index + 1} of {sizes.Length}) Tj ET
            """), size))]);

    private static byte[] Pdf(string catalog, string content, (int Width, int Height) size) => Pdf(catalog, (content, size));

    private static byte[] Pdf(string catalog, params (string Content, (int Width, int Height) Size)[] pages)
    {
        const int firstPage = 5;
        List<string> objects =
        [
            $"<< /Type /Catalog /Pages 2 0 R {catalog} >>",
            $"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(' ', pages.Select((_, i) => $"{firstPage + 2 * i} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /EmbeddedFile /Length 14 >>\nstream\nplanted secret\nendstream",
        ];
        foreach (var (content, size) in pages)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {size.Width} {size.Height}] " +
                $"/Resources << /Font << /F1 3 0 R >> >> /Contents {objects.Count + 2} 0 R >>");
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }

        var file = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var (item, index) in objects.Select((item, index) => (item, index)))
        {
            offsets.Add(file.Length);
            file.Append(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{item}\nendobj\n");
        }
        var table = file.Length;
        file.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            file.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        file.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF");
        return Encoding.Latin1.GetBytes(file.ToString());
    }
}
