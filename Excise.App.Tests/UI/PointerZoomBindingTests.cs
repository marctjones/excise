using System;
using System.IO;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Xunit;
using Excise.App.ViewModels;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2390: a zoom the viewer makes itself (Ctrl/⌘ + wheel, pinch) reaches the window's
/// zoom state, so the toolbar's zoom label follows it and the fit mode ends, and the
/// toolbar keeps driving the viewer afterwards.
/// </summary>
[Collection("AvaloniaTests")]
public class PointerZoomBindingTests
{
    [FixedAvaloniaFact]
    public async Task CtrlWheelZoom_ReachesTheViewModel_AndTheToolbarStillDrivesTheViewer()
    {
        var src = Path.Combine(Path.GetTempPath(), $"excise-wheelzoom-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(src, pageCount: 3);

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(src);
            await vm.Navigation.ZoomFitWidthCommand.Execute();
            Dispatcher.UIThread.RunJobs();
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var fitZoom = vm.ZoomLevel;
            viewer.ZoomLevel.Should().BeApproximately(fitZoom, 1e-9, "fixture: the viewer shows the fitted zoom");

            var centre = viewer.TranslatePoint(new Point(viewer.Bounds.Width / 2, viewer.Bounds.Height / 2), window)!.Value;
            window.MouseWheel(centre, new Vector(0, 1), RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            var wheelZoom = fitZoom * PdfViewerControl.WheelZoomStep;
            viewer.ZoomLevel.Should().BeApproximately(wheelZoom, 1e-6);
            vm.ZoomLevel.Should().BeApproximately(wheelZoom, 1e-6, "the window's zoom state follows the viewer's own zoom");
            vm.Navigation.FitMode.Should().Be(Excise.App.ViewModels.ZoomFitMode.Manual, "zooming by hand ends fit width");

            await vm.Navigation.ZoomInCommand.Execute();
            Dispatcher.UIThread.RunJobs();
            viewer.ZoomLevel.Should().BeApproximately(vm.ZoomLevel, 1e-9, "the toolbar still drives the viewer after a wheel zoom");
            vm.ZoomLevel.Should().BeGreaterThan(wheelZoom);
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(src);
        }
    }
}
