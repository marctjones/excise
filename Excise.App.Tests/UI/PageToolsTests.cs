using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.App.Models;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Insert Blank Page, Crop Pages, and images as pages (#2375), judged on the saved file with qpdf
/// and mutool.
/// </summary>
[Collection("AvaloniaTests")]
public class PageToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-pagetools-{Guid.NewGuid():N}");
    public PageToolsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    private async Task<(MainWindowViewModel Vm, MainWindow Window)> OpenAsync(Action<PdfDocument>? change = null)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var path = Path.Combine(_dir, "base.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        if (change != null)
        {
            using var document = PdfDocument.Open(File.ReadAllBytes(path));
            change(document);
            document.Save(path);
        }
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 900 };
        window.Show();
        await vm.LoadDocumentAsync(path);
        return (vm, window);
    }

    private async Task<string> SaveAsync(MainWindowViewModel vm, string name = "saved.pdf")
    {
        var path = Path.Combine(_dir, name);
        await vm.SaveFileAsAsync(path);
        QpdfReferenceTool.Check(path)!.Value.Success.Should().BeTrue();
        return path;
    }

    private static string Text(string path, int page) =>
        new((MutoolTextExtractor.ExtractPage(path, page) ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());

    /// <summary>The page's size in points as mutool draws it.</summary>
    private static (int Width, int Height) Size(string path, int page)
    {
        using var bitmap = MutoolReferenceRenderer.RenderPage(path, page, 72)!;
        return (bitmap.Width, bitmap.Height);
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task InsertBlankPage_BeforeAndAfter_UndoAndRedo()
    {
        var (vm, window) = await OpenAsync();
        vm.CurrentPageIndex = 0;

        await vm.PageOrganization.InsertBlankPageBeforeCommand.Execute();
        vm.TotalPages.Should().Be(4);
        vm.CurrentPageIndex.Should().Be(0, "the new page is the current one");
        await vm.PageOrganization.InsertBlankPageAfterCommand.Execute();
        vm.CurrentPageIndex.Should().Be(1);

        var both = await SaveAsync(vm, "both.pdf");
        QpdfReferenceTool.PageCount(both).Should().Be(5);
        Text(both, 1).Should().BeEmpty();
        Text(both, 2).Should().BeEmpty();
        Text(both, 3).Should().Contain("Page1Content");
        Size(both, 1).Should().Be(Size(both, 3), "a blank page is the size of its neighbour");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task InsertBlankPage_UndoThenRedo()
    {
        var (vm, window) = await OpenAsync();
        await vm.PageOrganization.InsertBlankPageAfterCommand.Execute();
        vm.History.UndoMenuHeader.Should().Be("_Undo Insert blank page");

        await vm.History.UndoCommand.Execute();
        vm.TotalPages.Should().Be(3);
        vm.FileState.HasUnsavedChanges.Should().BeFalse("undo leaves nothing to save");
        await vm.History.RedoCommand.Execute();

        var saved = await SaveAsync(vm);
        QpdfReferenceTool.PageCount(saved).Should().Be(4);
        Text(saved, 2).Should().BeEmpty();
        Text(saved, 3).Should().Contain("Page2Content");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task InsertBlankPage_BesideARotatedCroppedPage_HasTheSizeItIsShownAt()
    {
        var (vm, window) = await OpenAsync(document =>
        {
            document.GetPage(1).Rotation = 90;
            document.GetPage(1).CropBox = new PdfRectangle(50, 100, 350, 600);
        });
        await vm.PageOrganization.InsertBlankPageAfterCommand.Execute();
        var saved = await SaveAsync(vm);
        Size(saved, 1).Should().Be((500, 300));
        Size(saved, 2).Should().Be((500, 300));
        window.Close();
    }

    /// <summary>Arm the tool from its command and drag a real box over the page, as fractions of it.</summary>
    private static async Task DragCropAsync(
        MainWindowViewModel vm, MainWindow window, double left, double top, double right, double bottom)
    {
        await vm.AreaTools.ToggleCropModeCommand.Execute();
        vm.IsCropMode.Should().BeTrue();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        await ViewerPages.WaitForPageShownAsync(window, viewer);

        var overlay = viewer.PageCanvas();
        var page = vm.PdfCoreDocument!.GetPage(viewer.CurrentPage);
        Point At(double x, double y) => overlay.TranslatePoint(
            new Point(page.VisualWidth * 120 / 72 * x, page.VisualHeight * 120 / 72 * y), window)!.Value;

        window.MouseDown(At(left, top), MouseButton.Left);
        window.MouseMove(At(right, bottom));

        var shade = viewer.PageLayerCanvas(PageLayer.Tool).Children
            .OfType<global::Avalonia.Controls.Shapes.Path>().Single(p => p.IsVisible).Data!;
        shade.FillContains(new Point(page.VisualWidth * 120 / 72 * (right + 1) / 2, 5))
            .Should().BeTrue("the part that goes is dimmed");
        shade.FillContains(new Point(
                page.VisualWidth * 120 / 72 * (left + right) / 2, page.VisualHeight * 120 / 72 * (top + bottom) / 2))
            .Should().BeFalse("the part that stays is not");

        window.MouseUp(At(right, bottom), MouseButton.Left);
        for (var i = 0; i < 5; i++) { await Task.Delay(50); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void AnswerCrop(MainWindowViewModel vm, CropPagesTarget? target) =>
        vm.AnswerDialog<CropPagesDialogViewModel>(async dialog =>
        {
            if (target is not { } chosen)
            {
                await dialog.CancelCommand.Execute();
                return;
            }
            dialog.Target = chosen;
            await dialog.ConfirmCommand.Execute();
        });

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Crop_ByDrag_AllPages_ThenUndoAndRedo()
    {
        var (vm, window) = await OpenAsync();
        AnswerCrop(vm, CropPagesTarget.AllPages);

        // The top third of the page, where the generator puts its text, less the outer edges.
        await DragCropAsync(vm, window, 0.05, 0.02, 0.6, 0.4);

        vm.IsCropMode.Should().BeFalse("the tool is put down once pages are cropped");
        vm.History.UndoMenuHeader.Should().Be("_Undo Crop pages");
        var page = vm.PdfCoreDocument!.GetPage(1);
        page.VisualWidth.Should().BeApproximately(page.MediaBox.Width * 0.55, 3);
        page.VisualHeight.Should().BeApproximately(page.MediaBox.Height * 0.38, 3);

        var cropped = await SaveAsync(vm, "cropped.pdf");
        for (var p = 1; p <= 3; p++)
        {
            var (width, height) = Size(cropped, p);
            ((double)width).Should().BeApproximately(page.VisualWidth, 2);
            ((double)height).Should().BeApproximately(page.VisualHeight, 2);
        }
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Crop_ThisPage_UndoRestoresTheFileAsItWas_AndRedoCropsAgain()
    {
        var (vm, window) = await OpenAsync();
        var full = vm.PdfCoreDocument!.GetPage(1).MediaBox;
        AnswerCrop(vm, CropPagesTarget.ThisPage);
        await DragCropAsync(vm, window, 0.1, 0.1, 0.9, 0.9);
        vm.PdfCoreDocument!.GetPage(1).CropBox.Width.Should().BeLessThan(full.Width);
        vm.PdfCoreDocument!.GetPage(2).Dictionary.ContainsKey("CropBox").Should().BeFalse("only this page was cropped");

        await vm.History.UndoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).Dictionary.ContainsKey("CropBox").Should().BeFalse("the page had no /CropBox before");
        vm.FileState.HasUnsavedChanges.Should().BeFalse();

        await vm.History.RedoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).CropBox.Width.Should().BeApproximately(full.Width * 0.8, 3);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Crop_Cancelled_ChangesNothing_AndKeepsTheTool_UntilEscape()
    {
        var (vm, window) = await OpenAsync();
        AnswerCrop(vm, target: null);
        await DragCropAsync(vm, window, 0.1, 0.1, 0.9, 0.9);

        vm.History.CanUndo.Should().BeFalse();
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
        vm.IsCropMode.Should().BeTrue("another area can be dragged");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        vm.IsCropMode.Should().BeFalse();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Crop_LeavesTheHiddenTextInTheFile_AndTheDialogSaysSo()
    {
        var (vm, window) = await OpenAsync();
        AnswerCrop(vm, CropPagesTarget.AllPages);
        await DragCropAsync(vm, window, 0.1, 0.6, 0.9, 0.95);
        var saved = await SaveAsync(vm);
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(saved), "Page 1 Content").Should().NotBeEmpty(
            "cropping is not removal; this pins the warning in the dialog as true");

        var dialog = new CropPagesDialog { DataContext = new CropPagesDialogViewModel(1, [], 3) };
        dialog.FindControl<TextBlock>("CropPagesHiddenNote")!.Text
            .Should().Contain("stays in the file").And.Contain("Redact");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Crop_AfterAPendingMark_KeepsTheMarkOnItsText()
    {
        var (vm, window) = await OpenAsync();
        var page = vm.PdfCoreDocument!.GetPage(1);
        var before = PdfCoordinateMapper.ToContentPoints(page,
            PdfPageRect.ViewerDips(1, 100, 100, 200, 40, renderDpi: 144));
        vm.RedactionWorkflow.MarkArea(PdfPageRect.ViewerDips(1, 100, 100, 200, 40, renderDpi: 144), "x");
        AnswerCrop(vm, CropPagesTarget.ThisPage);
        await vm.AreaTools.OnCropRectDrawnAsync(new PdfRectangle(40, 300, 500, 760), 1);

        var mark = vm.RedactionWorkflow.PendingRedactions.Single();
        PdfCoordinateMapper.ToContentPoints(vm.PdfCoreDocument!.GetPage(1), mark.PageArea).Should().Be(before);
        window.Close();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void CropMargins_TrimTheSameShownEdges_WhateverTheRotation(int rotation)
    {
        using var document = PdfDocument.CreateNew();
        var drawnOn = document.Pages.AddBlank(600, 800);
        var margins = PageCropMargins.FromKeptArea(drawnOn, new PdfRectangle(10, 40, 570, 780));
        margins.Should().Be(new PageCropMargins(Left: 10, Top: 20, Right: 30, Bottom: 40));

        var other = document.Pages.AddBlank(500, 700);
        other.Rotation = rotation;
        var kept = margins.KeptArea(other)!.Value;
        PageCropMargins.FromKeptArea(other, kept).Should().Be(margins);
        // ISO 32000-2 Table 31: /Rotate turns the page clockwise, so at 90 the content's left edge is on top.
        kept.Should().Be(rotation switch
        {
            90 => new PdfRectangle(20, 10, 460, 670),
            180 => new PdfRectangle(30, 20, 490, 660),
            270 => new PdfRectangle(40, 30, 480, 690),
            _ => new PdfRectangle(10, 40, 470, 680),
        });

        margins.KeptArea(document.Pages.AddBlank(45, 700)).Should().BeNull("nothing useful would be left");
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task InsertPages_TakesPdfsAndImagesTogether_AsOneUndoStep()
    {
        var (vm, window) = await OpenAsync();
        var pdf = Path.Combine(_dir, "source.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(pdf, "INSERTEDMARKER");
        var image = WriteImage("photo.jpg");
        vm.PickPdfFilesOverride = _ => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>([image, pdf]);
        vm.AnswerInsertPages(InsertPagesPosition.AfterCurrent, shown: dialog =>
        {
            dialog.SourceSummary.Should().Be("2 files with 2 pages.");
            dialog.CanChoosePages.Should().BeFalse();
        });

        await vm.PageOrganization.InsertPagesCommand.Execute();

        var saved = await SaveAsync(vm);
        QpdfReferenceTool.PageCount(saved).Should().Be(5);
        Text(saved, 2).Should().BeEmpty();
        using (var bitmap = MutoolReferenceRenderer.RenderPage(saved, 2, 72)!)
            bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2).Red.Should().BeGreaterThan(200);
        Text(saved, 3).Should().Contain("INSERTEDMARKER");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task InsertPages_WithOneUnreadableFile_InsertsNothing()
    {
        var (vm, window) = await OpenAsync();
        var broken = Path.Combine(_dir, "broken.png");
        File.WriteAllText(broken, "not an image");
        await vm.PageOrganization.InsertPagesFromFilesAsync([WriteImage("photo.jpg"), broken], 1);
        vm.TotalPages.Should().Be(3);
        vm.History.CanUndo.Should().BeFalse();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Combine_OneImage_MakesAPdf()
    {
        var (vm, window) = await OpenAsync();
        var image = WriteImage("receipt.jpg");
        var output = Path.Combine(_dir, "receipt.pdf");
        vm.PickPdfFilesOverride = _ => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>([image]);
        vm.PickSavePdfPathOverride = () => Task.FromResult<string?>(output);
        vm.AnswerDialog<CombineDocumentsDialogViewModel>(async dialog =>
        {
            dialog.CanCombine.Should().BeTrue();
            await dialog.ConfirmCommand.Execute();
        });

        await vm.PageOrganization.CombineDocumentsCommand.Execute();

        QpdfReferenceTool.Check(output)!.Value.Success.Should().BeTrue();
        QpdfReferenceTool.PageCount(output).Should().Be(1);
        window.Close();
    }

    private string WriteImage(string name)
    {
        var path = Path.Combine(_dir, name);
        using var bitmap = new SKBitmap(300, 200);
        bitmap.Erase(new SKColor(230, 40, 40));
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }
}
