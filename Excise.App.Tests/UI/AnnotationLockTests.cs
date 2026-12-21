using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.ReferenceTools;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2508: an annotation's lock, in the window. Hovering an annotation shows a lock badge on its
/// corner, open when the annotation is unlocked and closed when it is Locked or LockedContents
/// (§12.5.3); clicking it toggles both flags as one undo step, the right-click menu offers the
/// opposite action, and a locked annotation is not deleted. qpdf reads the saved /F.
/// </summary>
[Collection("AvaloniaTests")]
public class AnnotationLockTests : IDisposable
{
    private const int LockBits = (int)(PdfAnnotationFlags.Locked | PdfAnnotationFlags.LockedContents);
    private static readonly PdfRectangle HighlightRect = new(100, 688, 260, 704);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-annlock-{Guid.NewGuid():N}");
    public AnnotationLockTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task TheLockBadge_LocksAndUnlocks_AndALockedAnnotationIsNotDeleted()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var (vm, window, viewer) = await OpenAsync();
        var point = await WindowPointOfAsync(window, viewer, vm, HighlightRect);
        var badge = viewer.FindControl<Button>("LockBadge")!;

        await HoverAsync(window, point);
        viewer.LockBadgeAnnotation.Should().NotBeNull("hovering an annotation shows its lock badge");
        viewer.LockBadgeShowsLocked.Should().BeFalse("an unlocked annotation shows the open lock");
        Shot(window, "01-hover-unlocked.png");

        await ClickAsync(badge);
        viewer.LockBadgeShowsLocked.Should().BeTrue("the click locked it");
        Shot(window, "02-hover-locked.png");
        SavedFlags(vm, "locked.pdf").Should().Be((int)PdfAnnotationFlags.Print | LockBits,
            "locking sets Locked and LockedContents and keeps Print");

        await RightClickAsync(window, point);
        Item(viewer, "_Unlock Annotation").IsVisible.Should().BeTrue();
        Item(viewer, "_Lock Annotation").IsVisible.Should().BeFalse();
        Shot(window, "03-context-menu-locked.png");
        Item(viewer, "_Delete Annotation").Command!.Execute(null);
        await Task.Delay(300);
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Should().ContainSingle("a locked annotation is not deleted");
        viewer.ContextMenu!.Close();

        Item(viewer, "_Unlock Annotation").Command!.Execute(null);
        await Task.Delay(300);
        vm.UndoMenuHeader.Should().Be("_Undo Unlock annotation");
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single().IsLocked.Should().BeFalse();

        // Saving ends the undo history (#782), so undo comes before the save.
        await vm.UndoCommand.Execute();
        SavedFlags(vm, "undone.pdf").Should().Be((int)PdfAnnotationFlags.Print | LockBits, "undo locks it again");

        await RightClickAsync(window, point);
        Item(viewer, "_Unlock Annotation").Command!.Execute(null);
        await Task.Delay(300);
        SavedFlags(vm, "unlocked.pdf").Should().Be((int)PdfAnnotationFlags.Print, "unlocking clears both bits");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task TheBadgeHides_WhenThePointerLeavesTheAnnotation()
    {
        var (vm, window, viewer) = await OpenAsync();
        await HoverAsync(window, await WindowPointOfAsync(window, viewer, vm, HighlightRect));
        viewer.LockBadgeAnnotation.Should().NotBeNull();

        await HoverAsync(window, await WindowPointOfAsync(window, viewer, vm, new PdfRectangle(300, 300, 320, 320)));
        viewer.LockBadgeAnnotation.Should().BeNull("off the annotation there is nothing to lock");
        window.Close();
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private async Task<(MainWindowViewModel Vm, MainWindow Window, PdfViewerControl Viewer)> OpenAsync()
    {
        var path = Path.Combine(_dir, "doc.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "A page with a highlight to lock");
        using (var doc = PdfDocument.Open(File.ReadAllBytes(path)))
        {
            doc.AddHighlightAnnotation(1, HighlightRect, "LOCKME", "tester");
            doc.Save(path);
        }

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 800 };
        window.Show();
        await Task.Delay(200);
        await vm.LoadDocumentAsync(path);
        vm.ViewMode = PdfViewMode.Continuous;
        vm.ZoomLevel = 1.0;
        await Task.Delay(600);
        window.UpdateLayout();
        return (vm, window, window.FindControl<PdfViewerControl>("PdfViewerControl")!);
    }

    private static async Task<Point> WindowPointOfAsync(MainWindow window, PdfViewerControl viewer, MainWindowViewModel vm, PdfRectangle rect)
    {
        var items = viewer.ContinuousPart.ContinuousItems!;
        Border? border = null;
        for (var i = 0; i < 60 && border == null; i++)
        {
            window.UpdateLayout();
            var container = items.ContainerFromIndex(0) as Control;
            border = (container as global::Avalonia.Controls.Presenters.ContentPresenter)?.Child as Border ?? container as Border;
            if (border == null || border.Bounds.Height <= 0) { border = null; await Task.Delay(50); }
        }
        border.Should().NotBeNull("page 1 must be realized to translate a page point to the window");

        var cx = (rect.Left + rect.Right) / 2;
        var cy = (rect.Bottom + rect.Top) / 2;
        var dips = PdfCoordinateMapper.ToContinuousDips(
            vm.PdfCoreDocument!.GetPage(1),
            PdfPageRect.FromContentPoints(1, new PdfRectangle(cx, cy, cx, cy)),
            PdfViewerControl.PointsToDip * viewer.ZoomLevel);
        return border!.TranslatePoint(new Point(dips.X, dips.Y), window)!.Value;
    }

    private static async Task HoverAsync(MainWindow window, Point point)
    {
        await Dispatcher.UIThread.InvokeAsync(() => window.MouseMove(point));
        await Task.Delay(100);
        window.UpdateLayout();
    }

    private static async Task ClickAsync(Button badge)
    {
        // What a click runs: the badge's command (a raised Click event alone does not run it).
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            badge.Command.Should().NotBeNull("the badge acts through its command");
            badge.Command!.Execute(badge.CommandParameter);
        });
        await Task.Delay(300);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task RightClickAsync(MainWindow window, Point point)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
        });
        await Task.Delay(200);
    }

    private static MenuItem Item(PdfViewerControl viewer, string header) =>
        viewer.ContextMenu!.Items.OfType<MenuItem>()
            .Single(i => i.Header is string h && h.Contains(header, StringComparison.Ordinal));

    /// <summary>The highlight's /F as qpdf reads it from a fresh save.</summary>
    private int SavedFlags(MainWindowViewModel vm, string name)
    {
        var path = Path.Combine(_dir, name);
        vm.SaveFileAsAsync(path).GetAwaiter().GetResult();
        var objects = QpdfReferenceTool.JsonKey(path, "qpdf")!.Value[1];
        foreach (var entry in objects.EnumerateObject())
        {
            if (!entry.Value.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object) continue;
            if (value.TryGetProperty("/Subtype", out var subtype) && subtype.GetString() == "/Highlight")
                return value.GetProperty("/F").GetInt32();
        }
        throw new InvalidOperationException("qpdf found no Highlight in the saved file");
    }

    /// <summary>Screenshots for review, only when EXCISE_LOCK_SHOTS_DIR names a folder.</summary>
    private static void Shot(MainWindow window, string name)
    {
        var dir = Environment.GetEnvironmentVariable("EXCISE_LOCK_SHOTS_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        if (frame == null) return;
        using var png = File.Create(Path.Combine(dir, name));
        frame.Save(png, PngBitmapEncoderOptions.Default);
    }
}
