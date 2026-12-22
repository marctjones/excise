using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using Moq;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Files dropped on the thumbnail strip are inserted where they land, and pages dragged out of it
/// become a PDF (#2462); the files are judged with qpdf and mutool.
/// </summary>
[Collection("AvaloniaTests")]
public class ThumbnailDropTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-thumbdrop-{Guid.NewGuid():N}");
    public ThumbnailDropTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    private async Task<(MainWindowViewModel Vm, MainWindow Window, ListBox Strip)> OpenAsync()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var path = Path.Combine(_dir, "base.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 1000 };
        window.Show();
        await vm.LoadDocumentAsync(path);
        var strip = window.FindControl<ListBox>("ThumbnailsItemsControl")!;
        await SettleAsync(window, () => strip.ContainerFromIndex(1) is { Bounds.Height: > 0 });
        return (vm, window, strip);
    }

    private static async Task SettleAsync(Window window, Func<bool> until)
    {
        for (var i = 0; i < 100 && !until(); i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        until().Should().BeTrue();
    }

    private string Pdf(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        TestPdfGenerator.CreateSimpleTextPdf(path, text);
        return path;
    }

    private static DataTransfer Files(params string[] paths)
    {
        var transfer = new DataTransfer();
        foreach (var path in paths)
        {
            var item = new Mock<IStorageItem>();
            item.Setup(f => f.Path).Returns(new Uri(path));
            item.Setup(f => f.Name).Returns(Path.GetFileName(path));
            transfer.Add(DataTransferItem.CreateFile(item.Object));
        }
        return transfer;
    }

    /// <summary>A point in the window that far down (0 to 1) the thumbnail of a page.</summary>
    private static Point At(MainWindow window, ListBox strip, int pageIndex, double fraction)
    {
        var item = strip.ContainerFromIndex(pageIndex)!;
        return item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height * fraction), window)!.Value;
    }

    private static void Raise(MainWindow window, global::Avalonia.Interactivity.RoutedEvent<DragEventArgs> e, DataTransfer files, Point at)
        => window.RaiseEvent(new DragEventArgs(e, files, window, at, KeyModifiers.None));

    private async Task<string[]> SavedPagesAsync(MainWindowViewModel vm)
    {
        var path = Path.Combine(_dir, $"saved-{Guid.NewGuid():N}.pdf");
        await vm.SaveFileAsAsync(path);
        QpdfReferenceTool.Check(path)!.Value.Success.Should().BeTrue();
        return [.. Enumerable.Range(1, vm.TotalPages).Select(p => (MutoolTextExtractor.ExtractPage(path, p) ?? "").Trim())];
    }

    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(1, 0.2, 1)]
    [InlineData(1, 0.8, 2)]
    [InlineData(0, 0.1, 0)]
    public async Task APdf_GoesBeforeOrAfterThePageItIsDroppedOn_AndUndoTakesItOut(int page, double fraction, int expected)
    {
        var (vm, window, strip) = await OpenAsync();
        var files = Files(Pdf("dropped.pdf", "DROPPED"));
        var line = window.FindControl<Border>("ThumbnailDropLine")!;

        Raise(window, DragDrop.DragOverEvent, files, At(window, strip, page, fraction));
        line.IsVisible.Should().BeTrue("the line shows where the pages will go");
        Raise(window, DragDrop.DropEvent, files, At(window, strip, page, fraction));
        line.IsVisible.Should().BeFalse();
        await SettleAsync(window, () => vm.TotalPages == 4);

        vm.FileState.CurrentFilePath.Should().EndWith("base.pdf", "the open document stays open");
        await vm.UndoCommand.Execute();
        vm.TotalPages.Should().Be(3);
        await vm.RedoCommand.Execute();
        (await SavedPagesAsync(vm))[expected].Should().Contain("DROPPED");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task SeveralFiles_GoInTheirOrder_PicturesIncluded_AndOtherFilesAreSkipped()
    {
        var (vm, window, strip) = await OpenAsync();
        var picture = Path.Combine(_dir, "photo.png");
        using (var bitmap = new SKBitmap(40, 20))
        using (var stream = File.Create(picture))
            bitmap.Encode(stream, SKEncodedImageFormat.Png, 100);
        var note = Path.Combine(_dir, "note.txt");
        File.WriteAllText(note, "not a page");

        Raise(window, DragDrop.DropEvent, Files(Pdf("a.pdf", "ALPHA"), note, picture, Pdf("b.pdf", "BRAVO")), At(window, strip, 0, 0.9));
        await SettleAsync(window, () => vm.TotalPages == 6);

        var pages = await SavedPagesAsync(vm);
        pages[1].Should().Contain("ALPHA");
        pages[2].Should().BeEmpty("a picture has no text");
        pages[3].Should().Contain("BRAVO");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task AFileThatCannotBePages_ChangesNothing_AndSaysSo()
    {
        var (vm, window, strip) = await OpenAsync();
        var note = Path.Combine(_dir, "note.txt");
        File.WriteAllText(note, "not a page");

        Raise(window, DragDrop.DropEvent, Files(note), At(window, strip, 1, 0.5));
        await SettleAsync(window, () => vm.OperationStatus.Contains("Only PDFs and pictures"));

        vm.TotalPages.Should().Be(3);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task LeavingTheStrip_HidesTheLine()
    {
        var (_, window, strip) = await OpenAsync();
        var files = Files(Pdf("dropped.pdf", "DROPPED"));
        var line = window.FindControl<Border>("ThumbnailDropLine")!;

        Raise(window, DragDrop.DragOverEvent, files, At(window, strip, 0, 0.5));
        line.IsVisible.Should().BeTrue();
        Raise(window, DragDrop.DragOverEvent, files, new Point(window.Bounds.Width - 50, 400));
        line.IsVisible.Should().BeFalse("a drop on the page opens the file");
        window.Close();
    }

    /// <summary>
    /// Press a thumbnail and take it out of the strip with the button held. The system drag is
    /// replaced by <paramref name="drop"/>, which gets what the drag carries; no headless window has one.
    /// </summary>
    private static async Task DragOutAsync(
        MainWindow window, ListBox strip, int pageIndex, Func<DataTransfer, DragDropEffects> drop)
    {
        var done = false;
        window.PagesDrag.RunAsync = (_, transfer, allowed) =>
        {
            allowed.Should().Be(DragDropEffects.Copy, "a folder or the Trash must not seem to take the pages");
            var effect = drop((DataTransfer)transfer);
            done = true;
            return Task.FromResult(effect);
        };
        var from = At(window, strip, pageIndex, 0.5);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + new Point(0, 5), RawInputModifiers.LeftMouseButton);
        done.Should().BeFalse("inside the strip the drag only reorders");
        var outside = new Point(window.Bounds.Width - 100, 400);
        window.MouseMove(outside, RawInputModifiers.LeftMouseButton);
        await SettleAsync(window, () => done);
        window.MouseUp(outside, MouseButton.Left);
    }

    private static string PathOf(DataTransfer transfer) => transfer.TryGetFiles()!.Single().TryGetLocalPath()!;

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task APageDraggedOut_IsAPdfOfThatPage_KeptOnlyWhenSomethingTakesIt()
    {
        var (vm, window, strip) = await OpenAsync();
        string path = "";

        await DragOutAsync(window, strip, 1, t =>
        {
            path = PathOf(t);
            return DragDropEffects.None;
        });
        await SettleAsync(window, () => !Directory.Exists(Path.GetDirectoryName(path)));

        await DragOutAsync(window, strip, 1, t =>
        {
            path = PathOf(t);
            return DragDropEffects.Copy;
        });
        Path.GetFileName(path).Should().Be("base_page2.pdf");
        QpdfReferenceTool.Check(path)!.Value.Success.Should().BeTrue();
        QpdfReferenceTool.PageCount(path).Should().Be(1);
        MutoolTextExtractor.ExtractPage(path, 1).Should().Contain("Page 2 Content");
        vm.TotalPages.Should().Be(3, "the pages are copied out");
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task SelectedPagesDraggedOut_GoTogether_IntoAnotherWindow()
    {
        var (vm, window, strip) = await OpenAsync();
        var (other, otherWindow, otherStrip) = await OpenAsync();
        vm.SelectThumbnail(0, toggle: false, extend: false);
        vm.SelectThumbnail(2, toggle: true, extend: false);

        await DragOutAsync(window, strip, 0, t =>
        {
            // Over the other window's page there is nothing to open; over its thumbnails they go in.
            var page = new DragEventArgs(DragDrop.DragOverEvent, t, otherWindow, new Point(900, 400), KeyModifiers.None);
            otherWindow.RaiseEvent(page);
            page.DragEffects.Should().Be(DragDropEffects.None);
            Raise(otherWindow, DragDrop.DropEvent, t, At(otherWindow, otherStrip, 0, 0.9));
            return DragDropEffects.Copy;
        });
        await SettleAsync(otherWindow, () => other.TotalPages == 5);

        vm.TotalPages.Should().Be(3);
        vm.SelectedPageCount.Should().Be(2, "pressing a selected page to drag it keeps the selection");
        var pages = await SavedPagesAsync(other);
        pages.Select(p => p.Split('\n')[0].Trim()).Should().Equal(
            "Page 1 Content", "Page 1 Content", "Page 3 Content", "Page 2 Content", "Page 3 Content");
        window.Close();
        otherWindow.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task PagesDraggedOutAndBack_Move_AndUndoPutsThemBack()
    {
        var (vm, window, strip) = await OpenAsync();
        vm.SelectThumbnail(0, toggle: false, extend: false);
        vm.SelectThumbnail(1, toggle: true, extend: false);

        await DragOutAsync(window, strip, 1, t =>
        {
            Raise(window, DragDrop.DropEvent, t, At(window, strip, 2, 0.9));
            return DragDropEffects.Copy;
        });
        await SettleAsync(window, () => vm.UndoCommand.CanExecute.FirstAsync().Wait());

        vm.TotalPages.Should().Be(3, "they move, they are not copied");
        vm.PageSelection.Indices.Should().Equal(1, 2);
        vm.CurrentPageIndex.Should().Be(1, "the page on screen went with them");
        await vm.UndoCommand.Execute();
        vm.PageSelection.Indices.Should().Equal(0, 1);
        await vm.RedoCommand.Execute();
        (await SavedPagesAsync(vm)).Select(p => p.Split('\n')[0].Trim()).Should().Equal(
            "Page 3 Content", "Page 1 Content", "Page 2 Content");
        window.Close();
    }

    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(new[] { 0, 2 }, 5, "BDEAC")]
    [InlineData(new[] { 1, 4 }, 0, "BEACD")]
    [InlineData(new[] { 0, 4 }, 2, "BAECD")]
    [InlineData(new[] { 3 }, 1, "ADBCE")]
    [InlineData(new[] { 1, 2 }, 2, "ABCDE")]
    public async Task SeveralPages_MoveToAGap_InTheirOrder(int[] pages, int gap, string expected)
    {
        var path = Path.Combine(_dir, "five.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 5);
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(path);
        string Order() => string.Concat(Enumerable.Range(1, 5).Select(p =>
            (char)('A' - '1' + new Excise.Core.Text.TextExtractor(vm.PdfCoreDocument!.GetPage(p)).ExtractText()["Page ".Length])));

        await vm.PageOrganization.MovePagesToAsync(pages, gap);

        Order().Should().Be(expected);
        vm.FileState.HasUnsavedChanges.Should().Be(expected != "ABCDE");
        if (expected == "ABCDE")
            return;
        await vm.UndoCommand.Execute();
        Order().Should().Be("ABCDE");
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task ClickingOneOfSeveralSelectedPages_StillGoesToIt_AndClearsTheSelection()
    {
        var (vm, window, strip) = await OpenAsync();
        vm.SelectThumbnail(0, toggle: false, extend: false);
        vm.SelectThumbnail(1, toggle: true, extend: false);

        var at = At(window, strip, 1, 0.5);
        window.MouseDown(at, MouseButton.Left);
        vm.SelectedPageCount.Should().Be(2);
        window.MouseUp(at, MouseButton.Left);
        await SettleAsync(window, () => vm.CurrentPageIndex == 1);

        vm.SelectedPageCount.Should().Be(0);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task DraggedPagesDroppedOnThePage_AreNotOpenedAsADocument()
    {
        var (vm, window, strip) = await OpenAsync();
        await DragOutAsync(window, strip, 0, t => DragDropEffects.Copy);
        var fromAnotherExcise = Directory.CreateTempSubdirectory("excise-pages-").FullName;
        var path = Path.Combine(fromAnotherExcise, "x_page1.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "TEMPORARY");

        (await vm.OpenDroppedFilesAsync([path], 1)).Should().BeFalse();

        vm.FileState.CurrentFilePath.Should().EndWith("base.pdf");
        vm.OperationStatus.Should().Contain("thumbnails");
        Directory.Delete(fromAnotherExcise, true);
        window.Close();
    }
}
