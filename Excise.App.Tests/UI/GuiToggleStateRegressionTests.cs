using Excise.App.Tests.Utilities;
using System.Threading.Tasks;
using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.App.Controls;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

[Collection("AvaloniaTests")]
public class GuiToggleStateRegressionTests
{
    [FixedAvaloniaFact]
    public async Task WindowViewToggleMenus_KeepCheckIconsToolbarClassesAndPanelsInSync()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"excise-toggles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        try
        {
            window.Show();
            await PumpAsync(window);
            vm.PageLayout.ApplyContinuousScrollPreference(true);
            // The QA fixture has an outline and two attachments, so every pane is on offer.
            await vm.LoadDocumentAsync(QaFixturePdf.Write(Path.Combine(dir, "qa.pdf")));
            await PumpAsync(window);

            var continuous = Required<MenuItem>(window, "ViewContinuousMenuItem");
            var sidebar = Required<MenuItem>(window, "ViewSidebarMenuItem");
            var outline = Required<MenuItem>(window, "ViewOutlineMenuItem");
            var thumbnails = Required<MenuItem>(window, "ViewThumbnailsMenuItem");
            var attachments = Required<MenuItem>(window, "ViewAttachmentsMenuItem");
            var copyHistory = Required<MenuItem>(window, "ViewCopyHistoryMenuItem");

            var sidebarButton = Required<Button>(window, "ToolbarSidebarButton");
            var leftSidebar = Required<Border>(window, "LeftSidebarHost");
            var switcher = Required<Border>(window, "SidebarPaneSwitcher");
            var outlinePanel = Required<Control>(window, "OutlinePanel");
            var thumbnailsPanel = Required<Control>(window, "ThumbnailsPanel");
            var attachmentsPanel = Required<Control>(window, "AttachmentsPanel");
            var taskPanelHost = Required<Border>(window, "TaskPanelHost");

            foreach (var item in new[] { continuous, sidebar, outline, thumbnails, attachments, copyHistory })
            {
                item.ToggleType.Should().Be(MenuItemToggleType.CheckBox,
                    "toggle menu items must keep ToggleType so screen readers get the UIA Toggle pattern; " +
                    "a bare check glyph in the Icon slot carries no automation semantics");
                item.Command.Should().NotBeNull(
                    $"{HeaderText(item)} must mutate state via its VM command — an IsChecked binding with no " +
                    "Command is what left these menus dead-on-click and permanently checked");
            }

            // The fixture's /PageMode /UseOutlines opens the sidebar on the outline.
            sidebar.IsChecked.Should().BeTrue();
            outline.IsChecked.Should().BeTrue("/PageMode /UseOutlines");
            thumbnails.IsChecked.Should().BeFalse("one pane at a time");
            attachments.IsChecked.Should().BeFalse();
            outline.IsEnabled.Should().BeTrue();
            attachments.IsEnabled.Should().BeTrue();
            // #2454: the toolbar toggle exposes its state (IsChecked, the automation Toggle
            // pattern) as well as drawing it (the active class).
            sidebarButton.Should().BeOfType<ToolbarToggleButton>().Which.IsChecked.Should().BeTrue();
            sidebarButton.Classes.Should().Contain("active");
            leftSidebar.IsVisible.Should().BeTrue();
            switcher.IsVisible.Should().BeTrue("the document fills more than one pane");
            outlinePanel.IsVisible.Should().BeTrue();
            thumbnailsPanel.IsVisible.Should().BeFalse();
            attachmentsPanel.IsVisible.Should().BeFalse();
            taskPanelHost.IsVisible.Should().BeFalse("#2452: the right side is for task panels only");

            Click(thumbnails);
            await PumpAsync(window);
            vm.Sidebar.IsThumbnailsSidebarVisible.Should().BeTrue();
            thumbnails.IsChecked.Should().BeTrue();
            outline.IsChecked.Should().BeFalse();
            outlinePanel.IsVisible.Should().BeFalse();
            thumbnailsPanel.IsVisible.Should().BeTrue();

            Click(attachments);
            await PumpAsync(window);
            vm.Sidebar.IsAttachmentsSidebarVisible.Should().BeTrue();
            attachments.IsChecked.Should().BeTrue();
            thumbnailsPanel.IsVisible.Should().BeFalse();
            attachmentsPanel.IsVisible.Should().BeTrue();

            Click(attachments);
            await PumpAsync(window);
            vm.Sidebar.IsAttachmentsSidebarVisible.Should().BeFalse(
                "a second click must toggle back — if MenuItem also flipped IsChecked itself, the item " +
                "would double-toggle and land back where it started");
            attachments.IsChecked.Should().BeFalse();
            sidebar.IsChecked.Should().BeFalse("choosing the pane already shown hides the sidebar");
            sidebarButton.Classes.Should().NotContain("active");
            ((ToolbarToggleButton)sidebarButton).IsChecked.Should().BeFalse();
            leftSidebar.IsVisible.Should().BeFalse();

            Click(sidebar);
            await PumpAsync(window);
            leftSidebar.IsVisible.Should().BeTrue();
            attachmentsPanel.IsVisible.Should().BeTrue("the sidebar reopens on the pane last chosen");

            // #2540: Copy History is off until chosen in the menu; then the switcher offers it.
            var copyHistoryPanel = Required<Control>(window, "CopyHistoryPanel");
            var copyHistoryButton = Required<Button>(window, "SidebarCopyHistoryButton");
            copyHistoryPanel.IsVisible.Should().BeFalse();
            copyHistoryButton.IsVisible.Should().BeFalse("off by default");
            Click(copyHistory);
            await PumpAsync(window);
            copyHistory.IsChecked.Should().BeTrue();
            copyHistoryPanel.IsVisible.Should().BeTrue();
            attachmentsPanel.IsVisible.Should().BeFalse();
            copyHistoryButton.IsVisible.Should().BeTrue();
            Click(thumbnails);
            await PumpAsync(window);
            copyHistoryPanel.IsVisible.Should().BeFalse();
            copyHistoryButton.IsVisible.Should().BeTrue("the switcher leads back to it");

            Click(continuous);
            await PumpAsync(window);
            vm.PageLayout.IsContinuousView.Should().BeFalse();
            vm.PageLayout.ContinuousScrollPreference.Should().BeFalse();
            continuous.IsChecked.Should().BeFalse();
        }
        finally
        {
            window.Close();
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [FixedAvaloniaFact]
    public async Task Sidebar_WithNoDocument_IsHidden_AndOffersOnlyWhatTheDocumentCanFill()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"excise-toggles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        try
        {
            window.Show();
            await PumpAsync(window);

            Required<Border>(window, "LeftSidebarHost").IsVisible.Should().BeFalse(
                "#2452: with no document the sidebar is hidden, not three empty panes");
            Required<Border>(window, "TaskPanelHost").IsVisible.Should().BeFalse();

            var plain = Path.Combine(dir, "plain.pdf");
            TestPdfGenerator.CreateMultiPagePdf(plain, pageCount: 3);
            await vm.LoadDocumentAsync(plain);
            await PumpAsync(window);

            Required<Border>(window, "LeftSidebarHost").IsVisible.Should().BeTrue();
            Required<Control>(window, "ThumbnailsPanel").IsVisible.Should().BeTrue();
            Required<Border>(window, "SidebarPaneSwitcher").IsVisible.Should().BeFalse(
                "no outline and no attachments: nothing to switch to");
            Required<MenuItem>(window, "ViewOutlineMenuItem").IsEnabled.Should().BeFalse();
            Required<MenuItem>(window, "ViewAttachmentsMenuItem").IsEnabled.Should().BeFalse();
        }
        finally
        {
            window.Close();
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [FixedAvaloniaFact]
    public void MacNativeMenuToggleItems_TrackViewModelStateAndExecuteSharedCommands()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        vm.PageLayout.ApplyContinuousScrollPreference(true);
        var menu = MacNativeMenuTestHost.Create(vm);

        var sidebar = RequiredNative(menu, "Sidebar");
        var outline = RequiredNative(menu, "Outline");
        var thumbnails = RequiredNative(menu, "Thumbnails");
        // Document ▸ Attachments (re-read the list and focus it) has the same title; this is View's toggle.
        var attachments = NativeItems(menu, "Attachments").Single(i => i.ToggleType == MenuItemToggleType.CheckBox);
        var continuous = RequiredNative(menu, "Continuous Scroll");
        var revealHidden = RequiredNative(menu, "Reveal Hidden Text");
        // #1789/#2410: the in-window View menu is hidden on macOS (MainWindowViewModel
        // has no say in that — MainWindow.axaml.cs hides MainMenuBar outright),
        // so the View > Toolbars rows must exist here too or they are unreachable on the
        // primary platform, exactly like Attachments above (#1563).
        var annotationToolbar = RequiredNative(menu, "Annotation");
        var formsToolbar = RequiredNative(menu, "Forms");

        foreach (var item in new[]
                 {
                     sidebar, outline, thumbnails, attachments, continuous, revealHidden,
                     annotationToolbar, formsToolbar,
                 })
        {
            item.ToggleType.Should().Be(MenuItemToggleType.CheckBox);
            item.Command.Should().NotBeNull($"{item.Header} should execute a VM toggle command");
        }

        // #2452: open on Thumbnails; with no document, Outline and Attachments are not on offer.
        sidebar.IsChecked.Should().BeTrue();
        thumbnails.IsChecked.Should().BeTrue();
        outline.IsChecked.Should().BeFalse();
        attachments.IsChecked.Should().BeFalse();
        outline.IsEnabled.Should().BeFalse("no outline to show");
        attachments.IsEnabled.Should().BeFalse("no attachments to show");
        continuous.IsChecked.Should().BeTrue();
        revealHidden.IsChecked.Should().BeFalse();
        annotationToolbar.IsChecked.Should().BeFalse("#1789: opt-in, off by default");
        formsToolbar.IsChecked.Should().BeFalse("#2410: opt-in, off by default");

        thumbnails.Command!.Execute(null);
        vm.Sidebar.IsThumbnailsSidebarVisible.Should().BeFalse();
        thumbnails.IsChecked.Should().BeFalse();
        sidebar.IsChecked.Should().BeFalse("choosing the pane already shown hides the sidebar");

        sidebar.Command!.Execute(null);
        vm.Sidebar.IsSidebarOpen.Should().BeTrue();
        sidebar.IsChecked.Should().BeTrue();
        thumbnails.IsChecked.Should().BeTrue();

        annotationToolbar.Command!.Execute(null);
        vm.AnnotationTools.IsAnnotationToolbarVisible.Should().BeTrue();
        annotationToolbar.IsChecked.Should().BeTrue();

        formsToolbar.Command!.Execute(null);
        vm.FormFields.IsFormsToolbarVisible.Should().BeTrue();
        formsToolbar.IsChecked.Should().BeTrue();

        continuous.Command!.Execute(null);
        vm.PageLayout.IsContinuousView.Should().BeFalse();
        vm.PageLayout.ContinuousScrollPreference.Should().BeFalse();
        continuous.IsChecked.Should().BeFalse();

        revealHidden.Command!.Execute(null);
        vm.HiddenText.RevealHiddenText.Should().BeTrue();
        revealHidden.IsChecked.Should().BeTrue();
    }

    /// <summary>
    /// #2455 Mac pass: Annotate ▸ Text Box chosen a second time turned the tool off with no
    /// checkmark ever showing it on. The annotation tools are checkmark toggles in both menus,
    /// like the toolbar's toggle buttons; a Radio item can't show "off" after a second click.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task AnnotateToolMenus_AreCheckToggles_ThatFollowTheArmedTool()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"excise-tooltoggles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        try
        {
            window.Show();
            await PumpAsync(window);
            await vm.LoadDocumentAsync(QaFixturePdf.Write(Path.Combine(dir, "qa.pdf")));
            await PumpAsync(window);
            var native = MacNativeMenuBuilder.Create(window.FindControl<Menu>("MainMenuBar")!);
            var nativeTextBox = RequiredNative(native, "Text Box");
            var nativeNote = RequiredNative(native, "Sticky Note");
            var textBox = Required<MenuItem>(window, "AnnotateTextBoxMenuItem");

            textBox.ToggleType.Should().Be(MenuItemToggleType.CheckBox);
            nativeTextBox.ToggleType.Should().Be(MenuItemToggleType.CheckBox,
                "the macOS menu mirrors the XAML item: a CheckBox item shows a checkmark there, the Radio item showed none");

            Click(textBox);
            await PumpAsync(window);
            vm.ArmedAnnotationTool.Should().Be("Shape.FreeText");
            textBox.IsChecked.Should().BeTrue();
            nativeTextBox.IsChecked.Should().BeTrue();
            nativeNote.IsChecked.Should().BeFalse();

            Click(textBox);
            await PumpAsync(window);
            vm.ArmedAnnotationTool.Should().BeNull("choosing it again turns the tool off, as the toolbar button does");
            textBox.IsChecked.Should().BeFalse("the item must not keep a check of its own after a second click");
            nativeTextBox.IsChecked.Should().BeFalse();

            nativeTextBox.Command!.Execute(null);
            await PumpAsync(window);
            textBox.IsChecked.Should().BeTrue("both menus follow the one armed tool");
            nativeTextBox.IsChecked.Should().BeTrue();
        }
        finally
        {
            window.Close();
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [FixedAvaloniaFact]
    public async Task StatusBarVisualIndicators_TrackModeOperationAndDocumentStatus()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await PumpAsync(window);
        vm.PageLayout.ApplyContinuousScrollPreference(true);
        await PumpAsync(window);

        var modeStatus = Required<TextBlock>(window, "CurrentModeStatusText");
        var operationStatus = Required<TextBlock>(window, "OperationStatusText");
        var documentStatus = Required<TextBlock>(window, "StatusBarTextBlock");
        var continuous = Required<MenuItem>(window, "ViewContinuousMenuItem");

        modeStatus.Text.Should().Be("Continuous");
        AutomationProperties.GetItemStatus(modeStatus).Should().Be("Continuous");
        continuous.IsChecked.Should().BeTrue();
        operationStatus.IsVisible.Should().BeFalse();
        documentStatus.IsVisible.Should().BeTrue();
        documentStatus.Text.Should().Be(vm.StatusBarText);
        AutomationProperties.GetItemStatus(documentStatus).Should().Be(vm.StatusBarText);

        vm.OperationStatus = "Rendering page 1 of 10...";
        await PumpAsync(window);

        operationStatus.IsVisible.Should().BeTrue();
        operationStatus.Text.Should().Be("Rendering page 1 of 10...");
        AutomationProperties.GetItemStatus(operationStatus).Should().Be("Rendering page 1 of 10...");
        documentStatus.IsVisible.Should().BeFalse();

        vm.OperationStatus = string.Empty;
        vm.IsRedactionMode = true;
        await PumpAsync(window);

        operationStatus.IsVisible.Should().BeFalse();
        documentStatus.IsVisible.Should().BeTrue();
        modeStatus.Text.Should().Be("Redaction Mode");
        AutomationProperties.GetItemStatus(modeStatus).Should().Be("Redaction Mode");
        modeStatus.Classes.Should().Contain("redactionActive");
        continuous.IsChecked.Should().BeTrue("a tool works in the view the reader is in (#2873)");

        vm.IsRedactionMode = false;
        await PumpAsync(window);

        vm.PageLayout.IsContinuousView.Should().BeTrue("and leaves it as it was");
        continuous.IsChecked.Should().BeTrue();
    }

    private static async Task PumpAsync(Window window)
    {
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();
        window.UpdateLayout();
    }

    private static T Required<T>(Window window, string name) where T : Control
    {
        var control = window.FindControl<T>(name);
        control.Should().NotBeNull($"{name} should be present in the main window");
        return control!;
    }

    /// <summary>
    /// Raises the real Click event rather than poking Command directly. This is the
    /// whole point of the test: Avalonia's MenuItem may flip its own IsChecked on
    /// click, so driving the Command alone would hide a double-toggle. Clicking
    /// exercises both paths together, exactly as the user does.
    /// </summary>
    private static void Click(MenuItem item)
    {
        item.Command.Should().NotBeNull($"{HeaderText(item)} should be command-backed");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static string HeaderText(MenuItem item) =>
        item.Header?.ToString() ?? "<null>";

    private static NativeMenuItem RequiredNative(NativeMenu menu, string header)
    {
        var items = NativeItems(menu, header).ToList();
        items.Should().ContainSingle($"native menu item '{header}' should exist exactly once");
        return items[0];
    }

    private static IEnumerable<NativeMenuItem> NativeItems(NativeMenu menu, string header)
    {
        foreach (var itemBase in menu.Items)
        {
            if (itemBase is not NativeMenuItem item)
                continue;

            if (string.Equals(item.Header?.ToString(), header, StringComparison.Ordinal))
                yield return item;

            if (item.Menu is { } submenu)
            {
                foreach (var child in NativeItems(submenu, header))
                    yield return child;
            }
        }
    }
}
