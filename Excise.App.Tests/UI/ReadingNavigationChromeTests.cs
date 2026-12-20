using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The window's reading chrome: the page box with Go to Page (#2315), the zoom presets
/// (#2322) and Go Back after a link (#2314), driven through the real window.
/// </summary>
public sealed class ReadingNavigationChromeTests
{
    private static async Task<(Excise.App.ViewModels.MainWindowViewModel Vm, MainWindow Window, string Pdf)> OpenAsync()
    {
        var pdf = Path.Combine(Path.GetTempPath(), $"excise-reading-chrome-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(pdf, pageCount: 8);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await UiWait.WindowReadyAsync(window);
        await vm.LoadDocumentAsync(pdf);
        await UiWait.UntilAsync(() => vm.TotalPages == 8, window);
        return (vm, window, pdf);
    }

    [FixedAvaloniaFact]
    public async Task CtrlG_FocusesThePageBox_AndEnterGoesToTheTypedPage_WhichBackReturnsFrom()
    {
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            var box = window.FindControl<TextBox>("PageNumberBox")!;
            box.Text.Should().Be("1");
            vm.Navigation.PageCountText.Should().Be("of 8");

            window.KeyPress(Key.G, RawInputModifiers.Control, PhysicalKey.G, "g");
            await UiWait.UntilAsync(() => box.IsFocused, window);
            box.IsFocused.Should().BeTrue("Ctrl+G is Go to Page");

            box.Text = "6";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            await UiWait.UntilAsync(() => vm.CurrentPageIndex == 5, window);
            vm.CurrentPageIndex.Should().Be(5);
            box.Text.Should().Be("6");

            vm.GoBackCommand.Execute().Subscribe();
            vm.CurrentPageIndex.Should().Be(0, "Go Back returns from a typed page");
            box.Text.Should().Be("1");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    [FixedAvaloniaFact]
    public async Task TwoPages_FromSinglePage_TurnsOnContinuous_LaysOutRows_AndIsRemembered()
    {
        // #2313: View > Two Pages and Show Cover Page Alone, through the window's viewer.
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            vm.ApplyContinuousScrollPreference(false);
            var viewer = window.FindControl<Excise.Avalonia.Controls.PdfViewerControl>("PdfViewerControl")!;

            vm.ToggleTwoPageViewCommand.Execute().Subscribe();
            vm.IsContinuousView.Should().BeTrue("two pages is a continuous-view layout");
            viewer.PageSpread.Should().Be(Excise.Avalonia.Controls.PdfPageSpread.TwoPages);
            await UiWait.UntilAsync(() => viewer.ContinuousPart.ContinuousItems.ItemsSource is System.Collections.Generic.IReadOnlyList<Excise.Avalonia.Controls.PdfSpreadRow>, window);
            var rows = (System.Collections.Generic.IReadOnlyList<Excise.Avalonia.Controls.PdfSpreadRow>)viewer.ContinuousPart.ContinuousItems.ItemsSource!;
            rows.Should().HaveCount(4);
            rows[0].Left!.PageNumber.Should().Be(1);

            vm.ToggleCoverPageCommand.Execute().Subscribe();
            viewer.PageSpread.Should().Be(Excise.Avalonia.Controls.PdfPageSpread.TwoPagesWithCover);

            var settings = new Excise.App.Models.WindowSettings();
            vm.WriteWindowStateTo(settings, annotationPaletteWasVisible: false);
            settings.TwoPageView.Should().BeTrue();
            settings.CoverPageAlone.Should().BeTrue();

            vm.ToggleTwoPageViewCommand.Execute().Subscribe();
            viewer.PageSpread.Should().Be(Excise.Avalonia.Controls.PdfPageSpread.Single);
            vm.ShowCoverPageAlone.Should().BeTrue("the cover choice is kept for the next time two pages is on");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    [FixedAvaloniaFact]
    public async Task ZoomPresets_OfferFitAndLevels_AndALevelSetsTheZoom()
    {
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            var button = window.FindControl<Button>("ZoomPresetsButton")!;
            var flyout = (MenuFlyout)button.Flyout!;
            var items = flyout.Items.OfType<MenuItem>().ToList();
            items.Select(i => i.Header?.ToString()?.Replace("_", ""))
                .Should().StartWith(new[] { "Fit Width", "Fit Page", "Actual Size" });

            flyout.ShowAt(button);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var twoHundred = items.Single(i => (string?)i.Header == "200%");
            twoHundred.Command!.Execute(twoHundred.CommandParameter);
            flyout.Hide();

            vm.ZoomLevel.Should().Be(2.0);
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }
}
