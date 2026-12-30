using System;
using System.Linq;
using System.Reactive.Linq;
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
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The W-9's line 3a tax-classification boxes, clicked as a user clicks them. #2285: the seven boxes are
/// one XFA value, so checking a second unchecks the first, and Undo puts the first back. #2286: the page
/// draws each box from the form's own appearance (a check mark), not the theme's check box.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class SharedCheckBoxTests
{
    private const string Box = "topmostSubform[0].Page1[0].Boxes3a-b_ReadOrder[0].c1_1[";
    private const string Individual = Box + "0]";
    private const string CCorporation = Box + "1]";
    private const string SCorporation = Box + "2]";

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task W9_CheckingASecondTaxClassification_UnchecksTheFirst_ThePageDrawsTheMarks_AndUndoRestores(bool continuous)
    {
        var (vm, window, viewer) = await ShowW9(continuous);
        try
        {
            var form = vm.PdfCoreDocument!.GetAcroForm()!;
            string? Value(string name) => form.FindField(name)!.Value;

            await Click(window, viewer, Individual);
            await vm.FormFields.CheckBoxRedraw;
            // The redraw must not leave the page image showing a disposed bitmap: a layout pass before
            // the new render lands (the next click, a resize) measures it.
            viewer.ContinuousPart.ContinuousItems!.InvalidateMeasure();
            window.UpdateLayout();
            Value(Individual).Should().Be("1", "fixture sanity: the click checked Individual");
            await Click(window, viewer, SCorporation);
            await vm.FormFields.CheckBoxRedraw;

            Value(SCorporation).Should().Be("3");
            Value(Individual).Should().Be("Off",
                "the boxes are one XFA value (bind match=\"global\"): checking S corporation unchecks Individual");
            (await Input(window, viewer, Individual)).IsChecked.Should().BeFalse("the rebuilt input shows Individual unchecked");
            await MarksShouldBe(window, viewer, on: SCorporation, off: Individual);

            await vm.History.UndoCommand.Execute();
            Value(SCorporation).Should().Be("Off", "Undo takes back the S corporation check");
            Value(Individual).Should().Be("1", "and puts back the Individual check it removed");
            await MarksShouldBe(window, viewer, on: Individual, off: SCorporation);

            await vm.History.RedoCommand.Execute();
            Value(SCorporation).Should().Be("3", "Redo checks S corporation again");
            Value(Individual).Should().Be("Off", "and unchecks Individual again");
            await MarksShouldBe(window, viewer, on: SCorporation, off: Individual);
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task W9_SpaceTogglesTheFocusedBox_AndTheFocusStaysOnItThroughTheRedraw(bool continuous)
    {
        var (vm, window, viewer) = await ShowW9(continuous);
        try
        {
            var form = vm.PdfCoreDocument!.GetAcroForm()!;
            (await Input(window, viewer, Individual)).Focus(NavigationMethod.Tab).Should().BeTrue("fixture sanity");

            foreach (var expected in new[] { "1", "Off" })
            {
                window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                await vm.FormFields.CheckBoxRedraw;
                form.FindField(Individual)!.Value.Should().Be(expected, "Space toggles the focused box");
                CheckBox? rebuilt = null;
                for (int i = 0; i < 100; i++)
                {
                    rebuilt = await Input(window, viewer, Individual);
                    if (rebuilt.IsFocused) break;
                    await Task.Delay(50);
                    Dispatcher.UIThread.RunJobs();
                }
                rebuilt!.IsFocused.Should().BeTrue("the input built again after the redraw takes the focus back, so Space works again");
                rebuilt.IsChecked.Should().Be(expected == "1");
            }
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task W9_WithFieldWidgetsHidden_TheInputDrawsTheCheckMark()
    {
        var (vm, window, viewer) = await ShowW9(continuous: true);
        try
        {
            vm.PageDisplay.AreFieldAndLinkAnnotationsVisible = false;
            await Click(window, viewer, Individual);
            await vm.FormFields.CheckBoxRedraw;
            vm.PdfCoreDocument!.GetAcroForm()!.FindField(Individual)!.Value.Should().Be("1", "fixture sanity");

            int untouched = 0, checkedBox = 0;
            for (int i = 0; i < 60; i++)
            {
                (untouched, checkedBox) = (InkIn(window, await Input(window, viewer, CCorporation)),
                    InkIn(window, await Input(window, viewer, Individual)));
                if (checkedBox > untouched + 2) break;
                await Task.Delay(100);
                Dispatcher.UIThread.RunJobs();
            }
            checkedBox.Should().BeGreaterThan(untouched + 2,
                "the page draws no field widgets now, so the checked box's input draws the mark");

            vm.PageDisplay.AreFieldAndLinkAnnotationsVisible = true;
            Dispatcher.UIThread.RunJobs();
            (await Input(window, viewer, Individual)).GetVisualDescendants()
                .OfType<global::Avalonia.Controls.Shapes.Path>().Single().IsVisible
                .Should().BeFalse("with the widgets shown again the page draws the mark, and the input does not draw a second");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// A check box edit redraws the page. In single-page view the image keeps showing the old bitmap
    /// until the new render lands, so the redraw must not dispose it: a layout pass in between (the
    /// next click) measured a disposed bitmap and threw. Bumped synchronously so the render cannot land first.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task SinglePage_ARedraw_LeavesThePageImageMeasurable_UntilTheNewRenderLands()
    {
        var (vm, window, viewer) = await ShowW9(continuous: false);
        try
        {
            await Input(window, viewer, Individual);
            for (int i = 0; i < 200 && viewer.DrawnPart() == null; i++)
            {
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();
            }
            viewer.DrawnPart().Should().NotBeNull("fixture sanity: the page is drawn");

            viewer.RenderVersion++;
            viewer.ContinuousPart.ContinuousItems!.InvalidateMeasure();
            var measure = () => window.UpdateLayout();
            measure.Should().NotThrow("the image still shows the page as it was, and must be able to measure it");

            await Click(window, viewer, Individual);
            await vm.FormFields.CheckBoxRedraw;
            vm.PdfCoreDocument!.GetAcroForm()!.FindField(Individual)!.Value.Should().Be("1", "the page is still usable after the redraw");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task SinglePage_AClickThatStartsBeforeTheNewDrawingLands_StillChecksTheBox()
    {
        var (vm, window, viewer) = await ShowW9(continuous: false);
        try
        {
            await Input(window, viewer, Individual);
            async Task Settle()
            {
                for (int i = 0; i < 200 && viewer.IsLoading; i++)
                {
                    await Task.Delay(20);
                    Dispatcher.UIThread.RunJobs();
                }
            }
            await Settle();

            viewer.RenderVersion++;
            var box = await Input(window, viewer, Individual);
            var centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
            window.MouseMove(centre);
            window.MouseDown(centre, MouseButton.Left);
            for (int i = 0; i < 60; i++) // the button is held while the new drawing is made
            {
                await Task.Delay(20);
                Dispatcher.UIThread.RunJobs();
            }
            window.MouseUp(centre, MouseButton.Left);
            await vm.FormFields.CheckBoxRedraw;
            await Settle();

            vm.PdfCoreDocument!.GetAcroForm()!.FindField(Individual)!.Value.Should().Be("1");
            viewer.IsLoading.Should().BeFalse("the new drawing is shown once the button is up");
            (await Input(window, viewer, Individual)).Should().NotBeSameAs(box);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task<(MainWindowViewModel Vm, MainWindow Window, PdfViewerControl Viewer)> ShowW9(bool continuous)
    {
        var path = TestRepoLayout.CorpusFile("federal", "irs-w9.pdf", "download-federal-corpus.sh");
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(path);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        vm.PageLayout.ApplyContinuousScrollPreference(continuous);
        vm.ZoomLevel = 2.0;
        return (vm, window, window.FindControl<PdfViewerControl>("PdfViewerControl")!);
    }

    private static async Task<CheckBox> Input(Window window, PdfViewerControl viewer, string name)
    {
        CheckBox? Find() => viewer.GetVisualDescendants().OfType<CheckBox>()
            .FirstOrDefault(c => c.Tag is PdfField f && f.FullName == name && c.IsEffectivelyVisible && c.Bounds.Width > 0);
        for (int i = 0; i < 100 && Find() == null; i++)
        {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        return Find() ?? throw new InvalidOperationException($"fixture sanity: no input for {name} on screen");
    }

    private static async Task Click(Window window, PdfViewerControl viewer, string name)
    {
        var box = await Input(window, viewer, name);
        var centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
        window.MouseMove(centre);
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// The page's own drawing in each box, the inputs hidden: the checked box carries a mark the
    /// untouched C corporation box does not, and the unchecked one looks like the untouched one.
    /// Polled, because the page is drawn again after the edit.
    /// </summary>
    private static async Task MarksShouldBe(Window window, PdfViewerControl viewer, string on, string off)
    {
        int baseline = 0, onInk = 0, offInk = 0, markInk = 0;
        for (int i = 0; i < 60; i++)
        {
            var boxes = new[] { await Input(window, viewer, CCorporation), await Input(window, viewer, on), await Input(window, viewer, off) };
            foreach (var b in boxes) b.Opacity = 0;
            (baseline, onInk, offInk) = (InkIn(window, boxes[0]), InkIn(window, boxes[1]), InkIn(window, boxes[2]));
            foreach (var b in boxes) b.Opacity = 1;
            // The page drawn again took the place of this one while it was measured: measure that one.
            if (boxes.Any(b => TopLevel.GetTopLevel(b) == null))
                continue;
            // The views draw the box at different sizes (14 px in single-page here, 21 px in
            // continuous), so the mark is any ink the untouched box lacks.
            markInk = 2;
            if (onInk > baseline + markInk && offInk <= baseline + 1)
                return;
            await Task.Delay(100);
            Dispatcher.UIThread.RunJobs();
        }
        onInk.Should().BeGreaterThan(baseline + markInk, $"the page draws the form's check mark in {on}");
        offInk.Should().BeLessThanOrEqualTo(baseline + 1, $"the page draws {off} empty, like the untouched box");
    }

    private static int InkIn(Window window, Control box)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()!;
        using var bitmap = AnnotationPlacementAccuracyTests.Decode(frame);
        if (box.TranslatePoint(default, window) is not { } origin)
            return 0; // no longer on screen
        var scale = bitmap.Width / window.Bounds.Width;
        // Inside the box, clear of the outline the page draws around it.
        var inset = box.Bounds.Width * 0.15;
        int x0 = (int)((origin.X + inset) * scale), y0 = (int)((origin.Y + inset) * scale);
        int x1 = Math.Min(bitmap.Width, (int)((origin.X + box.Bounds.Width - inset) * scale));
        int y1 = Math.Min(bitmap.Height, (int)((origin.Y + box.Bounds.Height - inset) * scale));
        var ink = 0;
        for (var y = Math.Max(0, y0); y < y1; y++)
            for (var x = Math.Max(0, x0); x < x1; x++)
            {
                var c = bitmap.GetPixel(x, y);
                if ((0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue) / 255.0 < 0.5) ink++;
            }
        return ink;
    }
}
