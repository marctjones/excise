using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Edit ▸ Copy Page as Image and Copy Area as Image (#2327), judged on the pixels handed to the clipboard.</summary>
[Collection("AvaloniaTests")]
public sealed class CopyPageImageTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-copyimage-").FullName;
    private readonly FakeImageClipboard _clipboard = new();
    private readonly List<ToastService.ToastEventArgs> _toasts = new();

    public void Dispose()
    {
        _windows.Dispose();
        _clipboard.Image?.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<(MainWindow, MainWindowViewModel, PdfViewerControl)> ShowAsync(PdfEncryptionOptions? encryption = null)
    {
        var path = Path.Combine(_tempDir, "text.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, 2);
        if (encryption != null)
        {
            using var document = PdfDocument.Open(File.ReadAllBytes(path));
            path = Path.Combine(_tempDir, "locked.pdf");
            document.Save(path, encryption);
        }
        var toastService = new ToastService();
        toastService.ToastRequested += (_, e) => _toasts.Add(e);
        var vm = MainWindowViewModelTestFactory.Create(
            toastService: toastService, thumbnailPrewarmEnabled: false, imageClipboard: _clipboard);
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1100, Height = 900 });
        await vm.LoadDocumentAsync(path);
        return (window, vm, window.FindControl<PdfViewerControl>("PdfViewerControl")!);
    }

    [FixedAvaloniaFact]
    public async Task CopyPage_PutsThePageOnTheClipboard_TheWayUpItIsSeen()
    {
        var (_, vm, _) = await ShowAsync();
        var page = vm.PdfCoreDocument!.GetPage(1);

        await vm.PageImageCopy.CopyPageImageCommand.Execute();
        _clipboard.Image!.Width.Should().BeCloseTo((int)(page.VisualWidth * PageImageCopyActions.Dpi / 72), 1);
        _clipboard.Image.Height.Should().BeCloseTo((int)(page.VisualHeight * PageImageCopyActions.Dpi / 72), 1);
        DarkPixels(_clipboard.Image).Should().BeGreaterThan(0, "the page's text is in the picture");

        await vm.ViewTurn.RotateViewRightCommand.Execute();
        await vm.PageImageCopy.CopyPageImageCommand.Execute();
        _clipboard.Image!.Width.Should().BeGreaterThan(_clipboard.Image.Height);
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task AMarkedArea_IsBlackInThePicture()
    {
        var (_, vm, _) = await ShowAsync();
        var box = vm.PdfCoreDocument!.GetPage(1).EffectiveCropBox;
        vm.RedactionWorkflow.MarkArea(
            PdfPageRect.FromContentPoints(1, new PdfRectangle(box.Left + 72, box.Top - 144, box.Left + 144, box.Top - 72)), "secret");

        await vm.PageImageCopy.CopyPageImageCommand.Execute();

        // One inch in from the top-left corner, one inch square.
        var dpi = PageImageCopyActions.Dpi;
        foreach (var (x, y) in new[] { (1.05, 1.05), (1.5, 1.5), (1.95, 1.95) })
            _clipboard.Image!.GetPixel((int)(x * dpi), (int)(y * dpi)).Should().Be(SKColors.Black);
        _toasts.Should().Contain(t => t.Details != null && t.Details.Contains("black", StringComparison.Ordinal));
        vm.RedactionWorkflow.PendingCount.Should().Be(1);
    }

    [FixedAvaloniaFact]
    public async Task CopyArea_CopiesWhatWasDraggedOver_AndPutsTheToolDown()
    {
        var (window, vm, viewer) = await ShowAsync();
        await vm.AreaTools.ToggleCopyAreaModeCommand.Execute();
        vm.IsCopyAreaMode.Should().BeTrue();
        vm.ToolContextHint.Should().StartWith("Copy Area");
        await ViewerPages.WaitForPageShownAsync(window, viewer);

        var page = vm.PdfCoreDocument!.GetPage(1);
        var box = page.EffectiveCropBox;
        var area = new PdfRectangle(box.Left + 50, box.Top - 250, box.Left + 250, box.Top - 50);
        var shown = viewer.GetViewerPositionForPageRect(1, area)!.Value;
        Point At(Point p) => viewer.TranslatePoint(p, window)!.Value;
        window.MouseDown(At(shown.TopLeft), MouseButton.Left);
        window.MouseMove(At(shown.BottomRight));
        window.MouseUp(At(shown.BottomRight), MouseButton.Left);
        (await UiWait.UntilAsync(() => _clipboard.Image != null, window)).Should().BeTrue();

        _clipboard.Image!.Width.Should().BeCloseTo(200 * PageImageCopyActions.Dpi / 72, 6);
        _clipboard.Image.Height.Should().BeCloseTo(200 * PageImageCopyActions.Dpi / 72, 6);
        vm.IsCopyAreaMode.Should().BeFalse();
        page.Dictionary.ContainsKey("CropBox").Should().BeFalse("the page was copied, not cropped");
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task Escape_PutsTheCopyAreaToolDown()
    {
        var (window, vm, _) = await ShowAsync();
        await vm.AreaTools.ToggleCopyAreaModeCommand.Execute();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        vm.IsCopyAreaMode.Should().BeFalse();
        _clipboard.Image.Should().BeNull();
    }

    [FixedAvaloniaFact]
    public async Task ADocumentThatForbidsCopying_IsNotCopied()
    {
        var (_, vm, _) = await ShowAsync(new PdfEncryptionOptions
        {
            UserPassword = "", OwnerPassword = "owner-2327", Permissions = -4 & ~16L,
        });
        vm.Permissions.EnforceDocumentRestrictions = true; // #2409: off by default

        await vm.PageImageCopy.CopyPageImageCommand.Execute();
        await vm.AreaTools.ToggleCopyAreaModeCommand.Execute();

        vm.IsCopyAreaMode.Should().BeFalse();
        _clipboard.Image.Should().BeNull();
        _toasts.Should().NotBeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task NoClipboard_IsReported()
    {
        var (_, vm, _) = await ShowAsync();
        _clipboard.IsAvailable = false;
        await vm.PageImageCopy.CopyPageImageCommand.Execute();
        _toasts.Should().Contain(t => t.Message == "The image was not copied");
    }

    private static int DarkPixels(SKBitmap image) => image.Pixels.Count(p => p.Red < 100 && p.Green < 100 && p.Blue < 100);

    private sealed class FakeImageClipboard : IImageClipboard
    {
        internal bool IsAvailable { get; set; } = true;
        internal SKBitmap? Image { get; private set; }

        public Task<bool> SetImageAsync(SKBitmap image)
        {
            if (!IsAvailable)
                return Task.FromResult(false);
            Image?.Dispose();
            Image = image.Copy();
            return Task.FromResult(true);
        }
    }
}
