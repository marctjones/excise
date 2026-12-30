using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1789/#2410 — the optional, OFF-by-default toolbar rows the View ▸ Toolbars submenu
/// turns on: the annotation toolbar (<c>AnnotationToolbarBorder</c>, every annotation
/// tool the Annotate menu has) and the forms toolbar (<c>FormsToolbarBorder</c>, Form
/// Authoring and Auto-detect Fields). The floating palette they replaced is gone (#2410).
/// </summary>
[Collection("AvaloniaTests")]
public class OptionalToolbarTests
{
    [FixedAvaloniaFact]
    public async Task BothToolbars_AreOffByDefault()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow(new InMemorySettingsStore()) { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        try
        {
            await KeyboardTestHelpers.FlushDispatcherAsync();

            vm.AnnotationTools.IsAnnotationToolbarVisible.Should().BeFalse("opt-in convenience, not a default surface");
            vm.FormFields.IsFormsToolbarVisible.Should().BeFalse("opt-in convenience, not a default surface");
            window.FindControl<Control>("AnnotationToolbarBorder")!.IsVisible.Should().BeFalse();
            window.FindControl<Control>("FormsToolbarBorder")!.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task EachToolbarToggle_FlipsOnlyItsOwnRow()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow(new InMemorySettingsStore()) { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        try
        {
            await KeyboardTestHelpers.FlushDispatcherAsync();
            var annotations = window.FindControl<Control>("AnnotationToolbarBorder")!;
            var forms = window.FindControl<Control>("FormsToolbarBorder")!;

            vm.AnnotationTools.ToggleAnnotationToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            annotations.IsVisible.Should().BeTrue();
            forms.IsVisible.Should().BeFalse("the annotation toggle leaves the forms row alone");

            vm.FormFields.ToggleFormsToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            annotations.IsVisible.Should().BeTrue("both may be on at once");
            forms.IsVisible.Should().BeTrue();

            vm.AnnotationTools.ToggleAnnotationToolbarCommand.Execute().Subscribe();
            vm.FormFields.ToggleFormsToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            annotations.IsVisible.Should().BeFalse();
            forms.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// #2410: Form Authoring and Auto-detect Fields left the main toolbar for the forms row,
    /// where a real click still reaches them.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task FormsToolbar_RealClick_TogglesFormAuthoring()
    {
        var (vm, window, pdf) = await OpenWithDocumentAsync();
        try
        {
            window.FindControl<Control>("ToolbarActionsPanel")!.GetLogicalDescendants().OfType<Button>()
                .Should().NotContain(b => b.Command == vm.ToggleFormAuthoringModeCommand || b.Command == vm.FormFields.AutoDetectFieldsCommand,
                    "the form tools live on the Forms toolbar now, not the main toolbar");

            vm.FormFields.ToggleFormsToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            window.UpdateLayout();

            await ClickAsync(window.FindControl<Button>("FormsToolbarAuthoringButton")!, window);
            vm.IsFormAuthoringMode.Should().BeTrue("a real click on the forms toolbar's Form Authoring button enters the mode");
            window.FindControl<Button>("FormsToolbarAutoDetectButton")!.Command.Should().Be(vm.FormFields.AutoDetectFieldsCommand);
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    [FixedAvaloniaFact]
    public async Task ArmedTool_ShowsActive_AndOnlyOnThatTool()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow(new InMemorySettingsStore()) { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        try
        {
            vm.AnnotationTools.ToggleAnnotationToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            var square = window.FindControl<Button>("AnnotationToolbarSquareButton")!;
            var arrow = window.FindControl<Button>("AnnotationToolbarArrowButton")!;
            square.Classes.Should().NotContain("active", "no tool is armed yet");
            arrow.Classes.Should().NotContain("active", "no tool is armed yet");

            vm.AnnotationTools.ToggleSquareModeCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            square.Classes.Should().Contain("active");
            arrow.Classes.Should().NotContain("active");

            vm.AnnotationTools.ToggleArrowModeCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            square.Classes.Should().NotContain("active", "arming another tool disarms Square");
            arrow.Classes.Should().Contain("active");

            vm.AnnotationTools.ToggleArrowModeCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            arrow.Classes.Should().NotContain("active", "toggling the armed tool off disarms it");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// #1797: every tool button must light up for its own tool and no other, so a mistyped
    /// key in one binding (or a tool arming a different kind than its button names) shows
    /// here rather than as a silent unlit button.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task EveryTool_LightsExactlyItsOwnButton()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        // #2494: Image Stamp asks for its image before it arms.
        var png = Path.Combine(Path.GetTempPath(), $"excise-2494-{Guid.NewGuid():N}.png");
        WritePng(png);
        vm.Annotations.SetImageStampPathProviderForTests(() => Task.FromResult<string?>(png));
        var window = new MainWindow(new InMemorySettingsStore()) { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        try
        {
            vm.AnnotationTools.ToggleAnnotationToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();

            var tools = new (string Tool, string Key, Action Arm)[]
            {
                ("Highlight", "Markup.Highlight", () => vm.AnnotationGestures.ToggleHighlightModeCommand.Execute().Subscribe()),
                ("Underline", "Markup.Underline", () => vm.AnnotationGestures.ToggleUnderlineModeCommand.Execute().Subscribe()),
                ("StrikeOut", "Markup.StrikeOut", () => vm.AnnotationGestures.ToggleStrikeOutModeCommand.Execute().Subscribe()),
                ("Squiggly", "Markup.Squiggly", () => vm.AnnotationGestures.ToggleSquigglyModeCommand.Execute().Subscribe()),
                ("Square", "Shape.Square", () => vm.AnnotationTools.ToggleSquareModeCommand.Execute().Subscribe()),
                ("Circle", "Shape.Circle", () => vm.AnnotationTools.ToggleCircleModeCommand.Execute().Subscribe()),
                ("FreeText", "Shape.FreeText", () => vm.AnnotationTools.ToggleFreeTextModeCommand.Execute().Subscribe()),
                ("Stamp", "Shape.Stamp", () => vm.AnnotationTools.ToggleStampModeCommand.Execute("Confidential").Subscribe()),
                ("ImageStamp", "Shape.ImageStamp", () => vm.AnnotationGestures.ToggleImageStampModeCommand.Execute().Subscribe()),
                ("Ink", "Path.Ink", () => vm.AnnotationTools.ToggleFreehandModeCommand.Execute().Subscribe()),
                ("Line", "Path.Line", () => vm.AnnotationTools.ToggleLineModeCommand.Execute().Subscribe()),
                ("Arrow", "Path.Arrow", () => vm.AnnotationTools.ToggleArrowModeCommand.Execute().Subscribe()),
                ("Polygon", "Path.Polygon", () => vm.AnnotationTools.TogglePolygonModeCommand.Execute().Subscribe()),
                ("PolyLine", "Path.PolyLine", () => vm.AnnotationTools.TogglePolyLineModeCommand.Execute().Subscribe()),
                ("StickyNote", "StickyNote", () => vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute().Subscribe()),
            };
            var toolbar = tools.ToDictionary(t => t.Tool, t => window.FindControl<Button>($"AnnotationToolbar{t.Tool}Button")!);

            foreach (var (tool, key, arm) in tools)
            {
                arm();
                await KeyboardTestHelpers.FlushDispatcherAsync();
                vm.ArmedAnnotationTool.Should().Be(key);
                foreach (var other in tools)
                {
                    var expected = other.Tool == tool;
                    toolbar[other.Tool].Classes.Contains("active").Should().Be(expected, $"toolbar {other.Tool} while {tool} is armed");
                }
                arm(); // toggle off so the next tool starts from a clean state
                await KeyboardTestHelpers.FlushDispatcherAsync();
                vm.ArmedAnnotationTool.Should().BeNull($"toggling {tool} again disarms it");
            }
        }
        finally
        {
            File.Delete(png);
            window.Close();
        }
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task Preferences_PersistBothToolbarToggles_AcrossSessions()
    {
        var store = new InMemorySettingsStore();
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false, settingsStore: store);
        var window = new MainWindow(store) { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        vm.AnnotationTools.ToggleAnnotationToolbarCommand.Execute().Subscribe();
        vm.FormFields.ToggleFormsToolbarCommand.Execute().Subscribe();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        window.Close();

        store.Current.AnnotationToolbarVisible.Should().BeTrue("closing the window writes the current choice");
        store.Current.FormsToolbarVisible.Should().BeTrue("closing the window writes the current choice");

        var reopened = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false, settingsStore: store);
        var second = new MainWindow(store) { DataContext = reopened, Width = 1200, Height = 900 };
        second.Show();
        try
        {
            await KeyboardTestHelpers.FlushDispatcherAsync();

            reopened.AnnotationTools.IsAnnotationToolbarVisible.Should().BeTrue("restored from window.json");
            reopened.FormFields.IsFormsToolbarVisible.Should().BeTrue("restored from window.json");
        }
        finally
        {
            second.Close();
        }
    }

    [FixedAvaloniaFact]
    public void NewWindowSettings_LeaveBothToolbarsOff()
    {
        var settings = new WindowSettings();
        settings.AnnotationToolbarVisible.Should().BeFalse();
        settings.FormsToolbarVisible.Should().BeFalse();
    }

    // ── Real-input coverage ──────────────────────────────────────────────────
    //
    // A real click is HIT-TESTED input through the window (window.MouseDown /
    // MouseUp at a window-relative point translated from the target), the same
    // technique RedactionPreferenceControlTests.ClickAsync documents: raising
    // PointerPressed directly on the target leaves IsPointerOver false, and
    // Button/ToggleButton's own release handler then ignores the "click"
    // because its hit test at the release point never finds itself. Driving
    // every plain button on the toolbar row with this REAL synthetic input
    // (not Command.Execute) is what scripts/check-gui-interaction-coverage.sh
    // counts, and it is what the task asked for: at least one command firing
    // correctly from each surface. The five path-mode toggles are used for the
    // precise assertions because they need only IsDocumentLoaded=true — no
    // text selection or pending drag rect to stage.

    [FixedAvaloniaTheory]
    [InlineData("AnnotationToolbarInkButton", PathAnnotationKind.Ink)]
    [InlineData("AnnotationToolbarLineButton", PathAnnotationKind.Line)]
    [InlineData("AnnotationToolbarArrowButton", PathAnnotationKind.Arrow)]
    [InlineData("AnnotationToolbarPolygonButton", PathAnnotationKind.Polygon)]
    [InlineData("AnnotationToolbarPolyLineButton", PathAnnotationKind.PolyLine)]
    internal async Task RealPointerClick_OnToolbarRowButton_TogglesThePathAnnotationMode(
        string buttonName, PathAnnotationKind kind)
    {
        var (vm, window, pdf) = await OpenWithDocumentAsync();
        try
        {
            vm.AnnotationTools.ToggleAnnotationToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            window.UpdateLayout();

            var button = window.GetLogicalDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Name == buttonName);
            button.Should().NotBeNull($"MainWindow.axaml must declare {buttonName} on the annotation toolbar row");

            await ClickAsync(button!, window);

            vm.AnnotationTools.IsPathAnnotationMode.Should().BeTrue($"a real click on {buttonName} must enter path-annotation mode");
            vm.AnnotationTools.PathAnnotationKind.Should().Be(kind);
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    /// <summary>
    /// The remaining plain buttons on each surface (selection- and drag-rect-
    /// gated commands) — a real click must not throw, matching
    /// GuiClickSafetySweepTests' "clicks don't crash" contract for the main
    /// toolbar and Annotate menu. Each of these commands already guards its
    /// own missing precondition (e.g. "Select text before adding a
    /// highlight"), so a click with no selection/drag-rect staged is expected
    /// to no-op safely, not throw.
    /// </summary>
    [FixedAvaloniaTheory]
    [InlineData("AnnotationToolbarHighlightButton")]
    [InlineData("AnnotationToolbarUnderlineButton")]
    [InlineData("AnnotationToolbarStrikeOutButton")]
    [InlineData("AnnotationToolbarSquigglyButton")]
    [InlineData("AnnotationToolbarSquareButton")]
    [InlineData("AnnotationToolbarCircleButton")]
    [InlineData("AnnotationToolbarFreeTextButton")]
    [InlineData("AnnotationToolbarImageStampButton")]
    [InlineData("AnnotationToolbarStickyNoteButton")]
    public async Task RealPointerClick_OnRemainingToolbarButtons_DoesNotThrow(string buttonName)
    {
        var (vm, window, pdf) = await OpenWithDocumentAsync();
        try
        {
            vm.AnnotationTools.ToggleAnnotationToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            window.UpdateLayout();

            var button = window.GetLogicalDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Name == buttonName);
            button.Should().NotBeNull();

            var act = async () => await ClickAsync(button!, window);
            await act.Should().NotThrowAsync();
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    /// <summary>
    /// The toolbar row's Stamp button carries no Command of its own (a
    /// <c>Button.Flyout</c> host, like the main toolbar's typewriter-style
    /// button) — <see cref="RealPointerClick_OnRemainingToolbarButtons_DoesNotThrow"/>
    /// deliberately excludes it, so without a real-input test of its own it
    /// would be an undeclared gap at scripts/check-gui-interaction-coverage.sh's
    /// FORWARD check (never relaxed). A real click must open the flyout, then a
    /// second real click on one of its 15 stamp choices must reach
    /// <see cref="AnnotationToolModes.ToggleStampModeCommand"/> and ARM stamp
    /// mode with that name staged (#1792 — clicking a stamp choice used to
    /// call AddStampAnnotationFromDragCommand directly, which always hit its
    /// own "Drag a box..." guard dialog here since no drag rect could ever be
    /// staged from a plain click; now it arms the mode a real drag completes).
    /// </summary>
    [FixedAvaloniaFact]
    public async Task RealPointerClick_OnToolbarStampButton_OpensTheFlyoutAndClicksAChoice()
    {
        var (vm, window, pdf) = await OpenWithDocumentAsync();
        try
        {
            vm.AnnotationTools.ToggleAnnotationToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            window.UpdateLayout();

            var stampButton = window.GetLogicalDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Name == "AnnotationToolbarStampButton");
            stampButton.Should().NotBeNull("MainWindow.axaml must declare AnnotationToolbarStampButton");
            stampButton!.Flyout.Should().NotBeNull("the stamp choices live in a Flyout, not a direct Command");

            await ClickAsync(stampButton, window);

            stampButton.Flyout!.IsOpen.Should().BeTrue("a real click on the Stamp button must open its flyout");

            var content = ((Flyout)stampButton.Flyout).Content as Control;
            content.Should().NotBeNull();
            var confidential = content!.GetLogicalDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Content as string == "Confidential");
            confidential.Should().NotBeNull("the flyout must offer the same 15 stamps the Annotate menu does");
            confidential!.Command.Should().Be(vm.AnnotationTools.ToggleStampModeCommand);
            confidential.CommandParameter.Should().Be("Confidential");

            await ClickAsync(confidential, window);

            vm.AnnotationTools.IsShapeAnnotationMode.Should().BeTrue("a real click on a stamp choice must arm shape-annotation mode");
            vm.AnnotationTools.ShapeAnnotationKind.Should().Be(ShapeAnnotationKind.Stamp);
            vm.AnnotationTools.StagedStampName.Should().Be("Confidential");
            stampButton.Flyout.IsOpen.Should().BeFalse("the list closes, so the next click reaches the page");

            // #2588: the marks in the same list are placed by a click.
            await ClickAsync(stampButton, window);
            await ClickAsync(content.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Check"), window);
            stampButton.Flyout.IsOpen.Should().BeFalse();
            vm.Placing.Placement.Should().NotBeNull("the check mark follows the pointer");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    /// <summary>
    /// #1792 follow-up: the four markup buttons (Highlight/Underline/
    /// StrikeOut/Squiggly) no longer apply directly to a pre-staged
    /// selection — they ARM markup mode (<see cref="AnnotationGestureActions.ToggleHighlightModeCommand"/>
    /// etc.), matching Square/Circle's arm-then-gesture pattern. A real click
    /// must arm the right <see cref="MarkupAnnotationKind"/> with no
    /// precondition at all (unlike the old direct-apply buttons, these are
    /// always enabled once a document is loaded — arming doesn't need a
    /// selection to already exist). The end-to-end "select while armed ->
    /// annotation appears" proof is <see cref="RealToolbarClick_ArmsHighlightMode_AndARealTextSelection_AppliesIt"/>.
    /// </summary>
    [FixedAvaloniaTheory]
    [InlineData("AnnotationToolbarHighlightButton", MarkupAnnotationKind.Highlight)]
    [InlineData("AnnotationToolbarUnderlineButton", MarkupAnnotationKind.Underline)]
    [InlineData("AnnotationToolbarStrikeOutButton", MarkupAnnotationKind.StrikeOut)]
    [InlineData("AnnotationToolbarSquigglyButton", MarkupAnnotationKind.Squiggly)]
    internal async Task RealPointerClick_OnMarkupButtons_ArmsMarkupModeWithNoSelectionNeeded(
        string buttonName, MarkupAnnotationKind expectedKind)
    {
        var (vm, window, pdf) = await OpenWithDocumentAsync();
        try
        {
            vm.AnnotationTools.ToggleAnnotationToolbarCommand.Execute().Subscribe();
            await KeyboardTestHelpers.FlushDispatcherAsync();
            window.UpdateLayout();
            Window host = window;

            var button = host.GetLogicalDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Name == buttonName);
            button.Should().NotBeNull($"MainWindow.axaml must declare {buttonName}");
            button!.Command!.CanExecute(null).Should().BeTrue(
                $"{buttonName} must be enabled with a document loaded and NO selection — arming needs no precondition");

            await ClickAsync(button, host);

            vm.AnnotationTools.IsMarkupAnnotationMode.Should().BeTrue($"a real click on {buttonName} must arm markup mode");
            vm.AnnotationTools.MarkupAnnotationKind.Should().Be(expectedKind);
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    private static async Task<(MainWindowViewModel Vm, MainWindow Window, string Pdf)> OpenWithDocumentAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-annotation-surfaces-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path);

        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow(new InMemorySettingsStore()) { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        await KeyboardTestHelpers.FlushDispatcherAsync();
        await vm.LoadDocumentAsync(path);
        await KeyboardTestHelpers.FlushDispatcherAsync();
        return (vm, window, path);
    }

    /// <summary>
    /// A real, hit-tested click: translate the target's centre into the
    /// window's coordinate space and drive <c>window.MouseDown</c>/<c>MouseUp</c>
    /// there, exactly as <c>RedactionPreferenceControlTests.ClickAsync</c> does
    /// — see the remark on the "Real-input coverage" section above for why a
    /// PointerPressed/Released pair raised directly on the target does not
    /// reliably fire Button.Click.
    /// </summary>
    private static async Task ClickAsync(Control target, Window window)
    {
        window.UpdateLayout();
        target.BringIntoView();
        window.UpdateLayout();

        var centre = new Point(target.Bounds.Width / 2, target.Bounds.Height / 2);
        var inWindow = target.TranslatePoint(centre, window) ?? default;
        window.MouseDown(inWindow, MouseButton.Left);
        window.MouseUp(inWindow, MouseButton.Left);
        await KeyboardTestHelpers.FlushDispatcherAsync();
        await KeyboardTestHelpers.FlushDispatcherAsync();
    }

    private static void WritePng(string path)
    {
        using var bmp = new SkiaSharp.SKBitmap(8, 8);
        bmp.Erase(new SkiaSharp.SKColor(30, 120, 220));
        using var data = bmp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }
}
