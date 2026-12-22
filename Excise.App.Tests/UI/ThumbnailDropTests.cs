using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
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
/// Files dropped on the thumbnail strip are inserted where they land (#2462); the saved file is
/// judged with qpdf and mutool.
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
}
