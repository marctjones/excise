using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using AwesomeAssertions;
using Excise.App.Automation;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1988: the toolbar's Tools group behaves as one radio group (exactly one tool shown
/// and announced as selected), the context strip appears only for a tool with settings
/// of its own, and the toolbar's Undo and Redo name the operation they would undo.
/// </summary>
[Collection("AvaloniaTests")]
public class ToolbarToolGroupTests
{
    private static readonly string[] ToolButtons =
    [
        "ToolbarSelectTextButton", "ToolbarTypeButton", "ToolbarHighlightButton",
        "ToolbarNoteButton", "ToolbarRedactButton",
    ];

    [FixedAvaloniaFact]
    public async Task TheToolsGroup_SelectsExactlyOneTool_AndAnnouncesIt()
    {
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            AssertSelected(window, "ToolbarSelectTextButton", "with no other tool active, Select is the resting tool: a press on text selects it");

            await vm.ClipboardEdit.ToggleTextSelectionModeCommand.Execute();
            AssertSelected(window, "ToolbarSelectTextButton", "choosing Select keeps Select selected");

            await vm.ToggleTypewriterModeCommand.Execute();
            AssertSelected(window, "ToolbarTypeButton", "the Type tool was chosen");

            await vm.AnnotationGestures.ToggleHighlightModeCommand.Execute();
            AssertSelected(window, "ToolbarHighlightButton", "choosing Highlight replaces Type");

            await vm.AnnotationGestures.ToggleStickyNoteToolCommand.Execute();
            AssertSelected(window, "ToolbarNoteButton", "the Note button arms the click-to-place tool");

            await vm.ToggleRedactionModeCommand.Execute();
            AssertSelected(window, "ToolbarRedactButton", "choosing Redact replaces Note");

            await vm.ToggleRedactionModeCommand.Execute();
            AssertSelected(window, "ToolbarSelectTextButton", "leaving a tool returns to the resting Select tool");
        }
        finally
        {
            Close(window, pdf);
        }
    }

    [FixedAvaloniaFact]
    public async Task WithNoDocument_NeitherTheSidebarNorATool_LooksSwitchedOn()
    {
        // The Mac pass: with no document the sidebar is hidden, yet its button looked on.
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1600, Height = 900 };
        window.Show();
        try
        {
            await Flush(window);
            vm.Sidebar.IsSidebarOpen.Should().BeTrue("the preference to show the sidebar is kept for the next document");
            var sidebar = window.FindControl<ToggleButton>("ToolbarSidebarButton")!;
            sidebar.IsChecked.Should().BeFalse("no sidebar is on screen");
            sidebar.IsEnabled.Should().BeFalse();
            AssertSelected(window, null, "with no document the tools group is disabled");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task TheContextStrip_ShowsOnlyForAToolWithSettings()
    {
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            var strip = window.FindControl<Border>("ToolContextStrip")!;
            var apply = window.FindControl<Button>("ToolContextApplyButton")!;
            var hint = window.FindControl<TextBlock>("ToolContextHintText")!;

            await Flush(window);
            strip.IsVisible.Should().BeFalse("Select Text has no settings, so the strip stays out of the way");

            await vm.ToggleRedactionModeCommand.Execute();
            await Flush(window);
            strip.IsVisible.Should().BeTrue();
            apply.IsVisible.Should().BeTrue("Redact's strip carries Apply Redactions");
            apply.IsEnabled.Should().BeFalse("nothing is marked yet (#2459)");
            ToolTip.GetTip(apply).Should().Be("Apply Redactions\nNo areas are marked for redaction.");
            ToolTip.GetShowOnDisabled(apply).Should().BeTrue("the reason has to show while the button is disabled");

            vm.Redaction.OnRedactionAreaDrawn(PdfPageRect.FromContentPoints(1, new PdfRectangle(40, 660, 500, 740)));
            await Flush(window);
            apply.IsEnabled.Should().BeTrue("an area is marked");
            ToolTip.GetTip(apply).Should().Be("Apply Redactions");

            await vm.ClearAllRedactionsCommand.Execute();
            await Flush(window);
            apply.IsEnabled.Should().BeFalse("the marks were cleared");
            hint.Text.Should().Contain("removed only when you apply");

            await vm.ToggleTypewriterModeCommand.Execute();
            await Flush(window);
            strip.IsVisible.Should().BeTrue();
            apply.IsVisible.Should().BeFalse("Apply belongs to Redact, not to Add Text");
            hint.Text.Should().StartWith("Add Text:");

            await vm.AnnotationGestures.ToggleHighlightModeCommand.Execute();
            await Flush(window);
            strip.IsVisible.Should().BeFalse("Highlight has no settings in the strip");
        }
        finally
        {
            Close(window, pdf);
        }
    }

    [FixedAvaloniaFact]
    public async Task TheToolbarUndoAndRedo_NameTheOperation()
    {
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            var undo = window.FindControl<Button>("ToolbarUndoButton")!;
            var redo = window.FindControl<Button>("ToolbarRedoButton")!;

            await Flush(window);
            undo.IsEnabled.Should().BeFalse("nothing to undo yet");

            await vm.PageOrganization.RotatePageLeftCommand.Execute();
            await Flush(window);
            undo.IsEnabled.Should().BeTrue();
            AutomationProperties.GetName(undo).Should().Be(vm.History.UndoLabel);
            vm.History.UndoLabel.Should().StartWith("Undo ").And.NotBe("Undo");
            ToolTip.GetTip(undo)?.ToString().Should().Contain(vm.History.UndoLabel);

            await vm.History.UndoCommand.Execute();
            await Flush(window);
            redo.IsEnabled.Should().BeTrue();
            AutomationProperties.GetName(redo).Should().Be(vm.History.RedoLabel);
            vm.History.RedoLabel.Should().StartWith("Redo ").And.NotBe("Redo");
        }
        finally
        {
            Close(window, pdf);
        }
    }

    private static void AssertSelected(Window window, string? expected, string because)
    {
        window.UpdateLayout();
        var selected = ToolButtons
            .Where(name => CommandAccessibility.GetIsSelected(window.FindControl<Control>(name)!))
            .ToList();
        selected.Should().Equal(expected is null ? [] : [expected], because);

        foreach (var name in ToolButtons)
        {
            var button = window.FindControl<Control>(name)!;
            var isExpected = name == expected;
            button.Classes.Contains("active").Should().Be(isExpected,
                $"{name} is drawn filled and outlined only while selected ({because})");
            (AutomationProperties.GetItemStatus(button) == "selected").Should().Be(isExpected,
                $"{name} is announced \"selected\" only while selected ({because})");
        }
    }

    private static async Task Flush(Window window)
    {
        await KeyboardTestHelpers.FlushDispatcherAsync();
        window.UpdateLayout();
    }

    private static async Task<(MainWindowViewModel Vm, MainWindow Window, string Pdf)> OpenAsync()
    {
        var pdf = Path.Combine(Path.GetTempPath(), $"excise-1988-tools-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(pdf, "Toolbar tools group");

        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1600, Height = 900 };
        window.Show();
        await vm.LoadDocumentAsync(pdf);
        await Flush(window);
        return (vm, window, pdf);
    }

    private static void Close(Window window, string pdf)
    {
        window.Close();
        TestPdfGenerator.CleanupTestFile(pdf);
    }
}
