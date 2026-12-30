using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Moq;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// A picture dropped on a page (#2462): the menu it opens, and what each choice writes, on a page
/// turned by /Rotate. The saved files are judged with mutool.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class PictureDropTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-picdrop-{Guid.NewGuid():N}");
    private readonly ShownWindowTracker _windows = new();

    public PictureDropTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    /// <summary>Red on the left and blue on the right, 60 by 30 points.</summary>
    private string Picture()
    {
        var path = Path.Combine(_dir, "picture.png");
        using var bitmap = new SKBitmap(80, 40);
        using (var canvas = new SKCanvas(bitmap))
        using (var blue = new SKPaint { Color = SKColors.Blue })
        {
            canvas.Clear(SKColors.Red);
            canvas.DrawRect(40, 0, 40, 40, blue);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private async Task<(MainWindowViewModel Vm, MainWindow Window)> DropAsync(string picture, bool singlePage = false)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var source = Path.Combine(_dir, "base.pdf");
        TestPdfGenerator.CreateMultiPagePdf(source, 2);
        using (var document = PdfDocument.Open(File.ReadAllBytes(source)))
        {
            document.GetPage(1).Rotation = 90;
            File.WriteAllBytes(source, document.SaveToBytes());
        }
        var vm = MainWindowViewModelTestFactory.Create();
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        await vm.LoadDocumentAsync(source);
        vm.PageLayout.ApplyContinuousScrollPreference(!singlePage);
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        // Large, because the single-page view gives a small rectangle a least size.
        var target = new PdfRectangle(155, 355, 255, 455);
        await UntilAsync(window, () => viewer.GetViewerPositionForPageRect(1, target) is { Width: > 0 } r
            && viewer.TryGetPagePoint(r.Center, out var p, out var x, out _) && p == 1 && Math.Abs(x - 205) < 1);

        var item = new Mock<IStorageItem>();
        item.Setup(f => f.Path).Returns(new Uri(picture));
        item.Setup(f => f.Name).Returns(Path.GetFileName(picture));
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.CreateFile(item.Object));
        var at = viewer.TranslatePoint(viewer.GetViewerPositionForPageRect(1, target)!.Value.Center, window)!.Value;
        window.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, transfer, window, at, KeyModifiers.None));
        window.PictureDropMenu.Should().NotBeNull("a picture dropped on a page asks what to do with it");
        return (vm, window);
    }

    private static void Choose(MainWindow window, string header) =>
        window.PictureDropMenu!.Items.OfType<MenuItem>().Single(i => (string)i.Header! == header)
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static async Task UntilAsync(Window window, Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        done().Should().BeTrue();
    }

    private async Task<SKBitmap> SavedPageAsync(MainWindowViewModel vm, int page)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        await vm.SaveFileAsAsync(path);
        return MutoolReferenceRenderer.RenderPage(path, page, 72)!;
    }

    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddPictureHere_PutsItUprightWhereItWasDropped(bool singlePage)
    {
        var (vm, window) = await DropAsync(Picture(), singlePage);

        Choose(window, "Add _Picture Here");
        await UntilAsync(window, () => vm.Placing.Placement != null);
        vm.Placing.Placement!.IsPlaced.Should().BeTrue("the drop said where");
        vm.Placing.Finish();

        using var page = await SavedPageAsync(vm, 1);
        page.Width.Should().Be(792);
        // Content (205, 405) on a page turned 90 degrees clockwise is seen at (405, 205).
        page.GetPixel(405 - 20, 205).Should().Be(SKColors.Red);
        page.GetPixel(405 + 20, 205).Should().Be(SKColors.Blue);
        page.GetPixel(405 - 20, 205 + 25).Should().Be(SKColors.White);
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task PlaceAsSignature_OpensTheSignatureFrameWhereItWasDropped()
    {
        var (vm, window) = await DropAsync(Picture());

        Choose(window, "Place as _Signature");
        await UntilAsync(window, () => vm.Placing.Placement != null);

        vm.Placing.Placement!.Request.IsSignature.Should().BeTrue();
        var rect = vm.Placing.Placement.ContentRect!.Value;
        ((rect.Left + rect.Right) / 2).Should().BeApproximately(205, 1);
        ((rect.Bottom + rect.Top) / 2).Should().BeApproximately(405, 1);
        vm.Placing.Cancel();
    }

    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddAsWatermark_MarksEveryPage_AndUndoTakesThePictureOutOfTheFile(bool behind)
    {
        var (vm, window) = await DropAsync(Picture());
        vm.ShowDialogOverride = async dialog =>
        {
            var watermark = (PictureWatermarkDialogViewModel)dialog;
            (watermark.IsBehind, watermark.IsOnTop) = (behind, !behind);
            watermark.Opacity = 50;
            await watermark.ConfirmCommand.Execute();
            return true;
        };

        Choose(window, "Add as _Watermark...");
        await UntilAsync(window, () => vm.History.UndoCommand.CanExecute.FirstAsync().Wait());

        // Undone before any save, which starts the history again.
        HasImage(vm).Should().BeTrue();
        await vm.History.UndoCommand.Execute();
        HasImage(vm).Should().BeFalse("an undone picture must not stay in the file");
        await vm.History.RedoCommand.Execute();

        foreach (var number in new[] { 1, 2 })
        {
            using var page = await SavedPageAsync(vm, number);
            var left = page.GetPixel(page.Width / 2 - 60, page.Height / 2 + 40);
            var right = page.GetPixel(page.Width / 2 + 60, page.Height / 2 + 40);
            left.Red.Should().Be(255);
            ((int)left.Blue).Should().BeInRange(120, 135, "half of the paper shows through");
            right.Blue.Should().Be(255);
            ((int)right.Red).Should().BeInRange(120, 135);
        }
    }

    /// <summary>A stream's dictionary is never compressed, so the bytes show whether there is an image.</summary>
    private static bool HasImage(MainWindowViewModel vm) =>
        System.Text.RegularExpressions.Regex.IsMatch(
            System.Text.Encoding.Latin1.GetString(vm.PdfCoreDocument!.SaveToBytes()), @"/Subtype\s*/Image");
}
