using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services.Printing;
using Excise.App.Tests.Utilities.Fakes;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Tmds.DBus.Protocol;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #2374: pages laid out on sheets of paper by Excise, for the Linux portal and CUPS and for the Windows
/// dialog, and what the Linux portal's answers mean.
/// </summary>
public sealed class PrintSheetTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-2374-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Pages of the given sizes, each with its number as text and a black square in its top left corner.</summary>
    private static byte[] Pages(params (double Width, double Height)[] sizes)
    {
        using var document = PdfDocument.CreateNew();
        foreach (var (width, height) in sizes)
        {
            var page = document.Pages.AddBlank(width, height);
            using var graphics = page.GetGraphics();
            graphics.DrawString($"SHEET{document.PageCount}", PdfFont.Helvetica(18), PdfBrush.Black, 100, 100);
            graphics.DrawRectangle(0, height - 72, 72, 72, PdfBrush.Black);
            graphics.Flush();
        }
        using var file = new MemoryStream();
        document.Save(file);
        return file.ToArray();
    }

    private static PdfDocument LayOut(byte[] pages, int[] chosen, PrintScalingMode scaling = PrintScalingMode.ActualSize, double zoom = 1)
    {
        using var file = new MemoryStream();
        PrintSheetPdf.Write(pages, chosen, PrintPaper.Letter.Area, scaling, zoom, file, CancellationToken.None);
        return PdfDocument.Open(file.ToArray());
    }

    [Theory]
    [InlineData(new[] { 0, 1, 2, 3 })]
    [InlineData(new[] { 1, 3 })]
    [InlineData(new[] { 3, 0, 2 })]
    public void Sheets_AreTheChosenPagesInOrder(int[] chosen)
    {
        using var sheets = LayOut(Pages((612, 792), (612, 792), (612, 792), (612, 792)), chosen);

        Enumerable.Range(1, sheets.PageCount).Select(n => sheets.GetPage(n).Text.Trim())
            .Should().Equal(chosen.Select(page => $"SHEET{page + 1}"));
    }

    [Fact]
    public void AWidePage_GetsATurnedSheet()
    {
        using var sheets = LayOut(Pages((612, 792), (792, 612)), [0, 1]);

        (sheets.GetPage(1).VisualWidth, sheets.GetPage(1).VisualHeight).Should().Be((612, 792));
        (sheets.GetPage(2).VisualWidth, sheets.GetPage(2).VisualHeight).Should().Be((792, 612));
    }

    [Fact]
    public void AtHalfScale_ThePageIsHalfAsLargeInTheMiddleOfTheSheet()
    {
        using var sheets = LayOut(Pages((612, 792)), [0], zoom: 0.5);
        using var picture = new Excise.Rendering.SkiaRenderer().RenderPage(
            sheets.GetPage(1), new Excise.Rendering.RenderOptions { Dpi = 72 });

        // The page's corner is a quarter in from each edge; its 72-point square is now 36 points.
        IsBlack(picture, 153 + 18, 198 + 18).Should().BeTrue();
        IsBlack(picture, 153 + 45, 198 + 18).Should().BeFalse();
        IsBlack(picture, 20, 20).Should().BeFalse();
    }

    // ── the Linux portal's answers ─────────────────────────────────────

    [Fact]
    public void PortalAnswer_GivesPaperPagesAndScale()
    {
        var setup = LinuxPrintPortal.ReadSetup(new()
        {
            ["token"] = 7u,
            ["settings"] = Strings(("print-pages", "ranges"), ("page-ranges", "0-2,4"), ("scale", "50")),
            ["page-setup"] = new Dict<string, VariantValue>(new Dictionary<string, VariantValue>
            {
                ["Width"] = 210.0, ["Height"] = 297.0, ["MarginLeft"] = 25.4,
            }),
        });

        setup.Token.Should().Be(7u);
        setup.Ranges.Should().Equal(new PrintPageRange(1, 3), new PrintPageRange(5, 5));
        setup.Zoom.Should().Be(0.5);
        setup.Paper!.Value.Width.Should().BeApproximately(PrintPaper.A4.Width, 1e-9);
        setup.Paper.Value.Left.Should().BeApproximately(1, 1e-9);
    }

    [Fact]
    public void PortalAnswer_WithoutChoices_PrintsEverythingUnchanged()
    {
        // A range typed and then not used stays in the answer.
        var setup = LinuxPrintPortal.ReadSetup(new()
        {
            ["token"] = 1u,
            ["settings"] = Strings(("print-pages", "all"), ("page-ranges", "0-2")),
        });

        setup.Ranges.Should().BeEmpty();
        setup.Zoom.Should().Be(1);
        setup.Paper.Should().BeNull();
    }

    private static VariantValue Strings(params (string Key, string Value)[] values) =>
        new Dict<string, VariantValue>(values.ToDictionary(v => v.Key, v => (VariantValue)v.Value));

    [Fact]
    public async Task ThePortal_GetsTheChosenPages_AndTheFileIsGoneAfterwards()
    {
        var portal = new ScriptedPortal(new PortalPrintSetup(9, PrintPaper.A4.Area, [new PrintPageRange(2, 2)]));
        var runner = FakeCupsProcessRunner.WithQueues("Q");
        var dialog = new ScriptedLinuxPrintDialog(LinuxPrintTicket.Print(string.Empty));

        var result = await PrintAsync(portal, runner, dialog);

        result.Outcome.Should().Be(DocumentPrintOutcome.Printed, result.Error);
        portal.Token.Should().Be(9u);
        portal.Text.Should().Equal("SHEET2");
        File.Exists(portal.Path).Should().BeFalse("the sheets hold the document's content");
        dialog.SystemDialogs.Should().Equal(true);
        runner.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task CancellingThePortalsDialog_PrintsNothing()
    {
        var portal = new ScriptedPortal(null);
        var runner = FakeCupsProcessRunner.WithQueues("Q");

        var result = await PrintAsync(portal, runner, new ScriptedLinuxPrintDialog(LinuxPrintTicket.Print(string.Empty)));

        result.Outcome.Should().Be(DocumentPrintOutcome.Cancelled);
        portal.Path.Should().BeNull();
        runner.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutAPortal_LpPrints()
    {
        var runner = FakeCupsProcessRunner.WithQueues("Q");
        var dialog = new ScriptedLinuxPrintDialog(LinuxPrintTicket.Print("Q"));

        var result = await PrintAsync(null, runner, dialog);

        result.Outcome.Should().Be(DocumentPrintOutcome.Printed, result.Error);
        dialog.SystemDialogs.Should().Equal(false);
        runner.Invocations[^1].FileName.Should().Be("lp");
    }

    private async Task<DocumentPrintResult> PrintAsync(ScriptedPortal? portal, FakeCupsProcessRunner runner, ILinuxPrintDialog dialog)
    {
        var path = Path.Combine(_folder, "copy.pdf");
        File.WriteAllBytes(path, Pages((612, 792), (612, 792), (612, 792)));
        var printer = new LinuxDocumentPrinter(
            new Desktop(portal), dialog, new LinuxCupsDocumentPrinter(runner, dialog, NullLogger.Instance), NullLogger.Instance);
        return await printer.PrintAsync(new DocumentPrintRequest(path, "job", PrintScalingMode.ActualSize, Owner: null, CancellationToken.None));
    }

    private sealed class Desktop(ScriptedPortal? portal) : ILinuxPrintPortal
    {
        public Task<ILinuxPrintPortalSession?> OpenAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ILinuxPrintPortalSession?>(portal);
    }

    private sealed class ScriptedPortal(PortalPrintSetup? setup) : ILinuxPrintPortalSession
    {
        internal string? Path { get; private set; }

        internal uint Token { get; private set; }

        internal IReadOnlyList<string> Text { get; private set; } = [];

        public Task<PortalPrintSetup?> PrepareAsync(string window, string title, PrintPaper paper, CancellationToken cancellationToken) =>
            Task.FromResult(setup);

        public Task<bool> PrintAsync(string window, string title, string path, uint token, CancellationToken cancellationToken)
        {
            (Path, Token) = (path, token);
            using var sheets = PdfDocument.Open(File.ReadAllBytes(path));
            Text = Enumerable.Range(1, sheets.PageCount).Select(n => sheets.GetPage(n).Text.Trim()).ToArray();
            return Task.FromResult(true);
        }

        public void Dispose()
        {
        }
    }

    // ── the Windows dialog ─────────────────────────────────────────────

    /// <summary>Letter, with 1 inch that cannot be printed on at the left.</summary>
    private static readonly PrintDeviceGeometry WindowsPaper = new(8.5, 11, 1, 0, 7.5, 11, 100, 100);

    [Fact]
    public void WindowsPages_FollowTheDialogsRanges()
    {
        using var document = PdfDocument.Open(Pages((612, 792), (612, 792), (612, 792)));
        var pages = new WindowsPrintPages(document, PrintScalingMode.ActualSize);

        pages.Choose(WindowsPaper, []).Should().Be(3);
        pages.Choose(WindowsPaper, [new PrintPageRange(2, 3)]).Should().Be(2);
        using (var sheet = pages.Render(1, CancellationToken.None))
            sheet.PageIndex.Should().Be(1);
        pages.Choose(WindowsPaper, [new PrintPageRange(8, 9)]).Should().Be(0);
    }

    [Fact]
    public void WindowsPreview_IsTheSizeOfThePaper_WithThePageUpright()
    {
        using var document = PdfDocument.Open(Pages((612, 792)));
        var pages = new WindowsPrintPages(document, PrintScalingMode.ActualSize);
        pages.Choose(WindowsPaper, []);

        using var preview = pages.Preview(1, 850, CancellationToken.None);

        (preview.Width, preview.Height).Should().Be((850, 1100));
        IsBlack(preview, 50, 50).Should().BeTrue();
        IsBlack(preview, 800, 50).Should().BeFalse();
    }

    /// <summary>
    /// The page's top left corner is at the paper's top right, in the preview and, by the transform used
    /// there, in what is sent to the printer.
    /// </summary>
    [Fact]
    public void AWidePageAmongUprightOnes_IsTurnedAQuarterRight()
    {
        using var document = PdfDocument.Open(Pages((612, 792), (792, 612)));
        var pages = new WindowsPrintPages(document, PrintScalingMode.ActualSize);
        pages.StartsWide.Should().BeFalse();
        pages.Choose(WindowsPaper, []);

        using var preview = pages.Preview(2, 850, CancellationToken.None);
        using var sheet = pages.Render(2, CancellationToken.None);

        (preview.Width, preview.Height).Should().Be((850, 1100));
        IsBlack(preview, 800, 50).Should().BeTrue();
        IsBlack(preview, 50, 50).Should().BeFalse();
        sheet.Turned.Should().BeTrue();
        (sheet.Placement.Width, sheet.Placement.Height).Should().Be((11, 8.5));
    }

    private static bool IsBlack(SKBitmap picture, int x, int y) => picture.GetPixel(x, y).Red < 60;
}
