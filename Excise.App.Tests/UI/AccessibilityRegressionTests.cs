using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Commands;
using Excise.App.Automation;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

[Collection("AvaloniaTests")]
public class AccessibilityRegressionTests
{
    [FixedAvaloniaFact]
    public async Task CommandBackedControls_UseSharedCommandMetadataForAccessibleText()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();
        window.UpdateLayout();

        var commandControls = CollectControls(window)
            .Select(control => (Control: control, CommandId: CommandAccessibility.GetCommandId(control)))
            .Where(item => !string.IsNullOrWhiteSpace(item.CommandId))
            .ToList();

        commandControls.Should().NotBeEmpty("core controls should opt into the shared command metadata registry");

        var failures = new List<string>();
        foreach (var (control, commandId) in commandControls)
        {
            if (!PdfCommandRegistry.TryGet(commandId!, out var metadata))
            {
                failures.Add($"{Describe(control)} references unknown command id '{commandId}'");
                continue;
            }

            // A control may name itself by state or platform (Undo <action>; Quit on Linux, #2456).
            var label = control.GetValue(CommandAccessibility.LabelOverrideProperty) is { Length: > 0 } labelOverride
                ? labelOverride : metadata.Label;
            var name = AutomationProperties.GetName(control);
            if (!string.Equals(name, label, StringComparison.Ordinal))
                failures.Add($"{Describe(control)} name '{name}' != registry label '{label}'");

            var helpText = AutomationProperties.GetHelpText(control) ?? string.Empty;
            if (!helpText.Contains(metadata.Description, StringComparison.Ordinal))
                failures.Add($"{Describe(control)} help text does not include registry description for {metadata.Id}");

            var shortcut = Excise.App.Services.Input.CommandShortcutPolicy.GetDisplayText(metadata, OperatingSystem.IsMacOS());
            if (!string.IsNullOrWhiteSpace(shortcut) &&
                !helpText.Contains(shortcut, StringComparison.Ordinal))
                failures.Add($"{Describe(control)} help text does not include platform shortcut {shortcut}");

            if (!control.IsEnabled)
            {
                var status = AutomationProperties.GetItemStatus(control) ?? string.Empty;
                if (!status.Contains(metadata.DisabledReason, StringComparison.Ordinal))
                    failures.Add($"{Describe(control)} disabled status does not include disabled reason for {metadata.Id}");
            }

            var tooltip = ToolTip.GetTip(control)?.ToString() ?? string.Empty;
            if (CommandAccessibility.GetShowToolTip(control))
            {
                if (!tooltip.Contains(label, StringComparison.OrdinalIgnoreCase))
                    failures.Add($"{Describe(control)} tooltip does not include registry label '{label}'");
            }
            else if (!string.IsNullOrWhiteSpace(tooltip))
            {
                failures.Add($"{Describe(control)} suppresses command tooltips but still has tooltip '{tooltip}'");
            }
        }

        failures.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task FooterPageNavigation_KeepsCommandMetadataWithoutHoverTooltips()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();
        window.UpdateLayout();

        var footerPageButtons = CollectControls(window)
            .OfType<Button>()
            .Where(button =>
            {
                var commandId = CommandAccessibility.GetCommandId(button);
                return commandId == PdfCommandIds.PreviousPage || commandId == PdfCommandIds.NextPage;
            })
            .ToList();

        footerPageButtons.Should().HaveCount(2);
        footerPageButtons.Should().OnlyContain(button => !CommandAccessibility.GetShowToolTip(button));
        footerPageButtons.Should().OnlyContain(button => ToolTip.GetTip(button) == null);
        footerPageButtons.Select(AutomationProperties.GetName)
            .Should().BeEquivalentTo(new[] { "Previous Page", "Next Page" });
        footerPageButtons.Select(AutomationProperties.GetHelpText)
            .Should().OnlyContain(help => help != null && help.Contains("Shortcut:", StringComparison.Ordinal));
    }

    [FixedAvaloniaFact]
    public async Task CoreWorkflows_HaveCommandMetadataBackedControls()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();
        window.UpdateLayout();

        var present = CollectControls(window)
            .Select(CommandAccessibility.GetCommandId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);

        present.Should().Contain(new[]
        {
            PdfCommandIds.Open,
            PdfCommandIds.Save,
            PdfCommandIds.SearchOpen,
            PdfCommandIds.SearchFind,
            PdfCommandIds.NextPage,
            PdfCommandIds.PreviousPage,
            PdfCommandIds.ToggleRedactionMode,
            PdfCommandIds.ApplyAllRedactions,
            PdfCommandIds.ToggleFormAuthoring,
            PdfCommandIds.SaveFlattenedFormCopy,
            PdfCommandIds.VerifySignatures,
        });
    }

    [FixedAvaloniaFact]
    public void SearchControls_StatusBarAndViewer_ExposeKeyboardAccessibleNames()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        vm.Search.IsSearchVisible = true;
        vm.OperationStatus = "Rendering page 1 of 1...";
        window.UpdateLayout();

        var searchTextBox = window.FindControl<TextBox>("SearchTextBox");
        searchTextBox.Should().NotBeNull();
        searchTextBox!.Focusable.Should().BeTrue();
        AutomationProperties.GetName(searchTextBox).Should().Be("Search Text");
        AutomationProperties.GetHelpText(searchTextBox).Should().Contain("Enter text to search");

        // #2460: the options are in the menu at the end of the search box.
        var optionsButton = window.FindControl<Button>("SearchOptionsButton")!;
        AutomationProperties.GetName(optionsButton).Should().Be("Options");
        optionsButton.Focusable.Should().BeTrue();
        var optionsMenu = (Flyout)optionsButton.Flyout!;
        optionsMenu.ShowAt(optionsButton);
        window.UpdateLayout();
        var checkboxes = ((Control)optionsMenu.Content!).GetLogicalDescendants().OfType<CheckBox>()
            .Select(AutomationProperties.GetName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
        checkboxes.Should().Contain(new[]
        {
            "Case Sensitive Search",
            "Whole Word Search",
            "Regular Expression Search",
        });

        var operationStatus = window.FindControl<TextBlock>("OperationStatusText");
        operationStatus.Should().NotBeNull();
        AutomationProperties.GetName(operationStatus).Should().Be("Operation Status");
        AutomationProperties.GetItemStatus(operationStatus).Should().Be("Rendering page 1 of 1...");

        var modeStatus = window.FindControl<TextBlock>("CurrentModeStatusText");
        modeStatus.Should().NotBeNull();
        AutomationProperties.GetName(modeStatus).Should().Be("Current Interaction Mode");
        AutomationProperties.GetItemStatus(modeStatus).Should().Be(vm.CurrentModeText);

        var viewer = window.FindControl<Excise.Avalonia.Controls.PdfViewerControl>("PdfViewerControl");
        viewer.Should().NotBeNull();
        viewer!.Focusable.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public void Dialogs_ExposeAccessibleNamesAndDefaultCancelSemantics()
    {
        var preferences = new PreferencesWindow { DataContext = new PreferencesViewModel() };
        preferences.Show();
        preferences.UpdateLayout();

        // #2000: changes apply as they are made, so Close is the only action:
        // both Enter and Esc reach it.
        var closePreferences = FindButtonByName(preferences, "Close Preferences");
        closePreferences.Should().NotBeNull();
        closePreferences!.IsDefault.Should().BeTrue();
        closePreferences.IsCancel.Should().BeTrue();
        AutomationProperties.GetHelpText(closePreferences).Should().Contain("already been applied");

        var about = new AboutWindow();
        about.Show();
        about.UpdateLayout();

        FindButtonByName(about, "Visit GitHub").Should().NotBeNull();
        var closeAbout = FindButtonByName(about, "Close About Dialog");
        closeAbout.Should().NotBeNull();
        closeAbout!.IsDefault.Should().BeTrue();
        closeAbout.IsCancel.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task KeyboardOnly_OpenSearchNavigateAndToggleModes_AreReachable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-accessibility-keyboard-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);

            await window.PressKeyAsync(global::Avalonia.Input.Key.F, global::Avalonia.Input.RawInputModifiers.Control);
            await KeyboardTestHelpers.FlushDispatcherAsync();
            vm.Search.IsSearchVisible.Should().BeTrue("Ctrl+F should reach the search workflow");

            var viewer = window.FindControl<Excise.Avalonia.Controls.PdfViewerControl>("PdfViewerControl");
            viewer.Should().NotBeNull();
            viewer!.Focus();
            await KeyboardTestHelpers.FlushDispatcherAsync();

            await window.PressKeyAsync(global::Avalonia.Input.Key.PageDown);
            await KeyboardTestHelpers.FlushDispatcherAsync();
            vm.CurrentPageIndex.Should().BeGreaterThan(0, "keyboard navigation should reach later pages");

            // Selection is on by default; focus + Space must toggle it without a bare-letter shortcut.
            var selectionBeforeT = vm.IsTextSelectionMode;
            var selectionButton = FindButtonByName(window, "Select Text Mode");
            selectionButton.Should().NotBeNull();
            selectionButton!.Focus();
            await window.PressKeyAsync(global::Avalonia.Input.Key.Space);
            await KeyboardTestHelpers.FlushDispatcherAsync();
            vm.IsTextSelectionMode.Should().Be(!selectionBeforeT,
                "the focused Select Text button should activate without a mouse");

            // Mode buttons remain keyboard-accessible without bare-letter accelerators (#1976).
            var redactionButton = FindButtonByName(window, "Redaction Mode");
            redactionButton.Should().NotBeNull();
            redactionButton!.Focus();
            await window.PressKeyAsync(global::Avalonia.Input.Key.Space);
            await KeyboardTestHelpers.FlushDispatcherAsync();
            vm.IsRedactionMode.Should().BeTrue("the focused Redact button should activate without a mouse");
        }
        finally
        {
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    private static IEnumerable<Control> CollectControls(ILogical root)
    {
        var stack = new Stack<ILogical>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is Control control)
                yield return control;

            foreach (var child in node.LogicalChildren)
                stack.Push(child);
        }
    }

    private static string Describe(Control control) =>
        $"{control.GetType().Name} '{control.Name ?? control.ToString()}'";

    private static Button? FindButtonByName(ILogical root, string automationName) =>
        CollectControls(root)
            .OfType<Button>()
            .FirstOrDefault(button => AutomationProperties.GetName(button) == automationName);
}
