using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The click-to-place frame (#2586) in the real window, with real pointer and key input: it lands
/// where the click was in every view and on a turned page, stays at its place on the page when the
/// zoom changes, and can be placed with the keyboard alone.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class ClickToPlaceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-2586ui-{Guid.NewGuid():N}");
    private readonly ShownWindowTracker _windows = new();
    private static readonly PdfRectangle Target = new(200, 560, 300, 600);

    public ClickToPlaceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<(MainWindowViewModel Vm, MainWindow Window, PdfViewerControl Viewer)> OpenAsync(string view, int rotation)
    {
        var source = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "A page to sign");
        using (var document = Excise.Core.Document.PdfDocument.Open(File.ReadAllBytes(source)))
        {
            document.GetPage(1).Rotation = rotation;
            File.WriteAllBytes(source, document.SaveToBytes());
        }
        var vm = MainWindowViewModelTestFactory.Create();
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        await vm.LoadDocumentAsync(source);
        vm.PageLayout.ApplyContinuousScrollPreference(view != "single");
        if (view == "two-page")
            vm.PageLayout.ToggleTwoPageViewCommand.Execute().Subscribe();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        for (var i = 0; i < 100 && viewer.GetViewerPositionForPageRect(1, Target) is not { Width: > 0 }; i++)
            await SettleAsync(window);
        await SettleAsync(window);
        return (vm, window, viewer);
    }

    private static async Task SettleAsync(Window window)
    {
        for (var i = 0; i < 6; i++) { await Task.Delay(50); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static Point CenterInWindow(Window window, PdfViewerControl viewer, PdfRectangle rect)
    {
        var dips = viewer.GetViewerPositionForPageRect(1, rect)!.Value;
        return viewer.TranslatePoint(dips.Center, window)!.Value;
    }

    private static PlacementRequest Request(List<PdfRectangle> written) =>
        new("signature", null, 100, 40, (_, rect) => written.Add(rect));

    private static Rect FrameInWindow(MainWindow window)
    {
        var frame = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PlacementFrame");
        return new Rect(frame.TranslatePoint(default, window)!.Value, frame.Bounds.Size);
    }

    [FixedAvaloniaTheory(Timeout = 120000)]
    [InlineData("single", 0)]
    [InlineData("single", 90)]
    [InlineData("continuous", 0)]
    [InlineData("continuous", 270)]
    [InlineData("two-page", 0)]
    public async Task AClick_PutsItWhereThePointerIs_AndADragMovesIt(string view, int rotation)
    {
        var (vm, window, viewer) = await OpenAsync(view, rotation);
        var written = new List<PdfRectangle>();
        await vm.Comments.BeginPlacementAsync(Request(written));
        await SettleAsync(window);
        var target = CenterInWindow(window, viewer, Target);

        window.MouseMove(target);
        window.MouseDown(target, MouseButton.Left);
        window.MouseUp(target, MouseButton.Left);
        await SettleAsync(window);
        vm.Placing.Placement!.IsPlaced.Should().BeTrue();
        FrameInWindow(window).Center.X.Should().BeApproximately(target.X, 1.5);
        FrameInWindow(window).Center.Y.Should().BeApproximately(target.Y, 1.5);

        var moved = target + new Vector(30, 20);
        window.MouseDown(target, MouseButton.Left);
        window.MouseMove(moved);
        window.MouseUp(moved, MouseButton.Left);
        await SettleAsync(window);
        FrameInWindow(window).Center.X.Should().BeApproximately(moved.X, 1.5);
        FrameInWindow(window).Center.Y.Should().BeApproximately(moved.Y, 1.5);

        written.Should().BeEmpty();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await SettleAsync(window);

        var rect = written.Should().ContainSingle().Subject;
        var back = CenterInWindow(window, viewer, rect);
        back.X.Should().BeApproximately(moved.X, 1.5);
        back.Y.Should().BeApproximately(moved.Y, 1.5);
    }

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task ZoomingKeepsItAtItsPlaceOnThePage()
    {
        var (vm, window, viewer) = await OpenAsync("continuous", 0);
        var written = new List<PdfRectangle>();
        await vm.Comments.BeginPlacementAsync(Request(written) with { StartAt = (1, Target) });
        await SettleAsync(window);

        vm.Navigation.ZoomInCommand.Execute().Subscribe();
        await SettleAsync(window);

        var expected = viewer.GetViewerPositionForPageRect(1, Target)!.Value;
        var frame = FrameInWindow(window);
        frame.Width.Should().BeApproximately(expected.Width, 1);
        frame.Center.X.Should().BeApproximately(viewer.TranslatePoint(expected.Center, window)!.Value.X, 1.5);
        frame.Center.Y.Should().BeApproximately(viewer.TranslatePoint(expected.Center, window)!.Value.Y, 1.5);
        vm.Placing.Cancel();
    }

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task TheKeyboardAlonePlacesIt_AndEscapeDropsIt()
    {
        var (vm, window, _) = await OpenAsync("single", 0);
        var written = new List<PdfRectangle>();
        await vm.Comments.BeginPlacementAsync(Request(written));
        await SettleAsync(window);

        var before = vm.Placing.Placement!.ContentRect!.Value;
        window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await SettleAsync(window);
        written.Should().ContainSingle().Which.Left.Should().BeApproximately(before.Left + 10, 0.01);

        await vm.Comments.BeginPlacementAsync(Request(written));
        await SettleAsync(window);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await SettleAsync(window);
        vm.Placing.Placement.Should().BeNull();
        written.Should().HaveCount(1);
    }
}
