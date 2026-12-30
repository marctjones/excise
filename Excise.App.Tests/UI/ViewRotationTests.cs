using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>View ▸ Rotate View (#2324): the pages are shown turned and the document is not changed.</summary>
[Collection("AvaloniaTests")]
public sealed class ViewRotationTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-viewrotation-").FullName;

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<(MainWindow, MainWindowViewModel, PdfViewerControl)> ShowAsync(bool continuous)
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1100, Height = 800 });
        var path = Path.Combine(_tempDir, "text.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, 3);
        await vm.LoadDocumentAsync(path);
        vm.PageLayout.ViewMode = continuous ? PdfViewMode.Continuous : PdfViewMode.SinglePage;
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        await SettledAsync(window, viewer);
        return (window, vm, viewer);
    }

    private static async Task SettledAsync(MainWindow window, PdfViewerControl viewer) =>
        (await UiWait.UntilAsync(() => !viewer.IsLoading && Shown(viewer) is { Width: > 1 }, window)).Should().BeTrue();

    /// <summary>Where the whole first page is on screen.</summary>
    private static Rect? Shown(PdfViewerControl viewer) => viewer.Document is { } document
        ? viewer.GetViewerPositionForPageRect(1, document.GetPage(1).EffectiveCropBox)
        : null;

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RotatingTheView_TurnsThePage_AndLeavesTheDocumentAlone(bool continuous)
    {
        var (window, vm, viewer) = await ShowAsync(continuous);
        var before = vm.PdfCoreDocument!.SaveToBytes();
        Shown(viewer)!.Value.Height.Should().BeGreaterThan(Shown(viewer)!.Value.Width);

        await vm.ViewTurn.RotateViewRightCommand.Execute();
        await SettledAsync(window, viewer);

        var turned = Shown(viewer)!.Value;
        turned.Width.Should().BeGreaterThan(turned.Height);
        // The page's top-left corner is now its top-right one, for drawing and for the pointer alike.
        var box = vm.PdfCoreDocument.GetPage(1).EffectiveCropBox;
        var corner = viewer.GetViewerPositionForPageRect(1, new PdfRectangle(box.Left, box.Top - 40, box.Left + 40, box.Top))!.Value;
        corner.Right.Should().BeApproximately(turned.Right, 1);
        corner.Top.Should().BeApproximately(turned.Top, 1);
        viewer.TryGetPagePoint(corner.Center, out var page, out var x, out var y).Should().BeTrue();
        page.Should().Be(1);
        x.Should().BeApproximately(box.Left + 20, 1);
        y.Should().BeApproximately(box.Top - 20, 1);

        vm.PdfCoreDocument.GetPage(1).Rotation.Should().Be(0);
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
        vm.PdfCoreDocument.SaveToBytes().Length.Should().Be(before.Length);

        await vm.ViewTurn.ResetViewRotationCommand.Execute();
        await SettledAsync(window, viewer);
        Shown(viewer)!.Value.Height.Should().BeGreaterThan(Shown(viewer)!.Value.Width);
        vm.ViewTurn.IsViewRotated.Should().BeFalse();
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASelectionOnATurnedView_IsReportedOnTheDocumentsOwnPage(bool continuous)
    {
        var (window, vm, viewer) = await ShowAsync(continuous);
        await vm.ClipboardEdit.SelectAllTextCommand.Execute();
        var page = vm.PdfCoreDocument!.GetPage(1);
        var expected = PdfCoordinateMapper.ToContentPoints(page, vm.CurrentTextSelectionPageArea!.Value);

        await vm.ViewTurn.RotateViewLeftCommand.Execute();
        await SettledAsync(window, viewer);
        vm.HasTextSelection.Should().BeFalse("the highlight went with the page it was drawn on");
        await vm.ClipboardEdit.SelectAllTextCommand.Execute();

        var area = PdfCoordinateMapper.ToContentPoints(page, vm.CurrentTextSelectionPageArea!.Value);
        area.X.Should().BeApproximately(expected.X, 0.5);
        area.Y.Should().BeApproximately(expected.Y, 0.5);
        area.Width.Should().BeApproximately(expected.Width, 0.5);
        area.Height.Should().BeApproximately(expected.Height, 0.5);
    }

    [FixedAvaloniaFact]
    public async Task RedactionMode_ShowsThePageAsSaved_AndTheViewTurnsBackAfterIt()
    {
        var (window, vm, viewer) = await ShowAsync(continuous: false);
        await vm.ViewTurn.RotateViewRightCommand.Execute();
        await SettledAsync(window, viewer);

        vm.IsRedactionMode = true;
        vm.ViewTurn.ShownViewRotation.Should().Be(0);
        viewer.ViewRotation.Should().Be(0);
        Shown(viewer)!.Value.Height.Should().BeGreaterThan(Shown(viewer)!.Value.Width);

        vm.IsRedactionMode = false;
        vm.ViewTurn.ShownViewRotation.Should().Be(90);
        viewer.ViewRotation.Should().Be(90);
    }

    [FixedAvaloniaFact]
    public async Task OpeningADocument_StartsUpright()
    {
        var (_, vm, _) = await ShowAsync(continuous: true);
        await vm.ViewTurn.RotateViewRightCommand.Execute();
        await vm.ViewTurn.RotateViewRightCommand.Execute();
        vm.ViewTurn.ViewRotation.Should().Be(180);

        var other = Path.Combine(_tempDir, "other.pdf");
        TestPdfGenerator.CreateMultiPagePdf(other, 1);
        await vm.LoadDocumentAsync(other);

        vm.ViewTurn.ViewRotation.Should().Be(0);
    }
}
