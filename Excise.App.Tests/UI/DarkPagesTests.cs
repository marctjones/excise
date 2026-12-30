using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>View ▸ Dark Pages (#2316), judged on the pixels the window shows.</summary>
[Collection("AvaloniaTests")]
public sealed class DarkPagesTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-darkpages-").FullName;

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<(MainWindow, MainWindowViewModel)> ShowAsync(bool continuous)
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1100, Height = 800 });
        vm.PageLayout.ViewMode = continuous ? PdfViewMode.Continuous : PdfViewMode.SinglePage;
        var path = Path.Combine(_tempDir, "text.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, 3);
        await vm.LoadDocumentAsync(path);
        (await UiWait.UntilAsync(() => PageShades(window) is (0xFF, < 0x60), window)).Should().BeTrue("a white page with dark text");
        return (window, vm);
    }

    /// <summary>The shade of the paper (the commonest) and of the ink (the farthest from it) on the page shown.</summary>
    private static (byte Paper, byte Ink) PageShades(Window window)
    {
        var page = window.GetVisualDescendants().OfType<Image>()
            .FirstOrDefault(i => i.IsEffectivelyVisible && i.Source != null && i.Bounds.Width > 200
                && i.FindAncestorOfType<PdfViewerControl>() != null);
        if (page?.TranslatePoint(default, window) is not { } corner)
            return default;
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        var top = viewer.TranslatePoint(default, window)!.Value.Y;

        using var frame = window.CaptureRenderedFrame()!;
        using var bitmap = AnnotationPlacementAccuracyTests.Decode(frame);
        // The left half of the page: clear of the scrollbar.
        var shades = (from y in Enumerable.Range((int)Math.Max(top, corner.Y) + 5, 300)
                      from x in Enumerable.Range((int)corner.X + 5, 300)
                      select bitmap.GetPixel(x, y).Green).ToList();
        var paper = shades.GroupBy(s => s).MaxBy(g => g.Count())!.Key;
        return (paper, shades.MaxBy(s => Math.Abs(s - paper)));
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DarkPages_ShowLightTextOnADarkPage_AndTheOwnColoursInRedactionMode(bool continuous)
    {
        var (window, vm) = await ShowAsync(continuous);
        // A thumbnail may still be loading; only a picture already there must stay the same one.
        var images = window.GetVisualDescendants().OfType<Image>()
            .Where(i => i.Source != null).Select(i => (Image: i, i.Source)).ToList();

        await vm.PageDisplay.ToggleDarkPagesCommand.Execute();

        var (paper, ink) = PageShades(window);
        paper.Should().BeInRange(0x0E, 0x16);
        ink.Should().BeGreaterThan(0xB0);
        images.Should().OnlyContain(i => ReferenceEquals(i.Image.Source, i.Source), "no page is rendered again");

        vm.IsRedactionMode = true;
        (await UiWait.UntilAsync(() => PageShades(window).Paper == 0xFF, window)).Should().BeTrue();
        vm.IsRedactionMode = false;
        (await UiWait.UntilAsync(() => PageShades(window).Paper is > 0x0D and < 0x17, window)).Should().BeTrue();

        await vm.PageDisplay.ToggleDarkPagesCommand.Execute();
        (await UiWait.UntilAsync(() => PageShades(window).Paper == 0xFF, window)).Should().BeTrue();
    }

    /// <summary>#2615: a photo keeps its colours; the paper round it and a picture on paper turn dark.</summary>
    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DarkPages_LeavePhotosInTheirOwnColours(bool continuous)
    {
        var path = Path.Combine(_tempDir, "photo.pdf");
        File.WriteAllBytes(path, PhotoPageFixtures.Build(
            PhotoPageFixtures.Draw(PhotoPageFixtures.Picture.Photo, 40, 592, 160, 160)
            + PhotoPageFixtures.Draw(PhotoPageFixtures.Picture.OnPaper, 240, 592, 160, 160)));
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1100, Height = 800 });
        vm.PageLayout.ViewMode = continuous ? PdfViewMode.Continuous : PdfViewMode.SinglePage;
        await vm.LoadDocumentAsync(path);
        const double photoX = 120, paperX = 220, onPaperX = 330, y = 120; // points from the page's top left
        // The middle of the photo is a mid red with a little green and blue.
        (await UiWait.UntilAsync(() => ColourAt(window, photoX, y) is { Red: > 0x60, Green: < 0x40 }, window)).Should().BeTrue();
        var before = ColourAt(window, photoX, y);

        await vm.PageDisplay.ToggleDarkPagesCommand.Execute();

        (await UiWait.UntilAsync(() => ColourAt(window, paperX, y).Green is > 0x0D and < 0x17, window)).Should().BeTrue();
        ColourAt(window, photoX, y).Should().Be(before);
        ColourAt(window, onPaperX, y).Green.Should().BeLessThan(0x20, "a white box would glare");
    }

    private static SkiaSharp.SKColor ColourAt(Window window, double xPoints, double yPoints)
    {
        var layer = window.GetVisualDescendants().OfType<PageInversionLayer>()
            .FirstOrDefault(l => l.GetVisualParent() is { IsEffectivelyVisible: true, Bounds.Width: > 200 });
        if (layer?.GetVisualParent() is not { } page)
            return default;
        var at = new Point(xPoints / 612 * page.Bounds.Width, yPoints / 792 * page.Bounds.Height);
        if (page.TranslatePoint(at, window) is not { } inWindow)
            return default;
        using var frame = window.CaptureRenderedFrame()!;
        using var bitmap = AnnotationPlacementAccuracyTests.Decode(frame);
        return bitmap.GetPixel((int)inWindow.X, (int)inWindow.Y);
    }

    [FixedAvaloniaFact]
    public async Task TheChoice_IsRemembered_AndFollowsTheReaderToAnotherTab()
    {
        var (window, vm) = await ShowAsync(continuous: true);
        await vm.PageDisplay.ToggleDarkPagesCommand.Execute();
        var settings = new WindowSettings();
        vm.PerformancePrefs.WriteWindowStateTo(settings);
        settings.DarkPages.Should().BeTrue();

        var next = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        window.DataContext = next;
        next.PageDisplay.IsDarkPages.Should().BeTrue();

        await next.PageDisplay.ToggleDarkPagesCommand.Execute();
        window.DataContext = vm;
        vm.PageDisplay.IsDarkPages.Should().BeFalse();

        var relaunched = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        relaunched.PerformancePrefs.ApplyPersistedPreferences(settings);
        relaunched.PageDisplay.IsDarkPages.Should().BeTrue();
    }
}
