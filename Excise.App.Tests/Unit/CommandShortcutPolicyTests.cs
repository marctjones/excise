using Excise.App.Services.Input;
using Excise.App.ViewModels;
using Excise.Commands;
using global::Avalonia.Controls;
using global::Avalonia.Input;

namespace Excise.App.Tests.Unit;

public class CommandShortcutPolicyTests
{
    [FixedAvaloniaFact]
    public void NativeMacMenu_UsesTheAdoptedCommandChords()
    {
        var vm = Excise.App.Tests.Utilities.MainWindowViewModelTestFactory.Create();
        var menu = Excise.App.Tests.Utilities.MacNativeMenuTestHost.Create(vm);
        var items = Flatten(menu).ToArray();
        Assert.Equal(new KeyGesture(Key.O, KeyModifiers.Meta),
            items.Single(item => item.Header == "Open...").Gesture);
        Assert.Equal(new KeyGesture(Key.G, KeyModifiers.Meta),
            items.Single(item => item.Header == "Find Next").Gesture);
        Assert.Equal(new KeyGesture(Key.G, KeyModifiers.Meta | KeyModifiers.Shift),
            items.Single(item => item.Header == "Find Previous").Gesture);
        Assert.Null(items.Single(item => item.Header == "Redaction Mode").Gesture);
        Assert.Equal(new KeyGesture(Key.E, KeyModifiers.Meta),
            items.Single(item => item.Header == "Use Selection for Find").Gesture);
        Assert.Null(items.Single(item => item.Header == "Current Page as Image...").Gesture);
    }

    [Fact]
    public void Exit_IsCtrlQ_OnWindowsAndLinux_AndLeftToTheApplicationMenuOnMac()
    {
        // #2456: Quit Ctrl+Q (GNOME, KDE; Acrobat Reader's Exit on Windows). AppKit owns ⌘Q.
        var exit = PdfCommandRegistry.Get(PdfCommandIds.Exit);
        Assert.Equal("Ctrl+Q", CommandShortcutPolicy.GetChord(exit, false));
        Assert.Null(CommandShortcutPolicy.GetChord(exit, true));
    }

    private static IEnumerable<NativeMenuItem> Flatten(NativeMenu menu)
    {
        foreach (var item in menu.Items.OfType<NativeMenuItem>())
        {
            yield return item;
            if (item.Menu is { } child)
                foreach (var nested in Flatten(child)) yield return nested;
        }
    }

    [Theory]
    [InlineData("app.open", "Ctrl+O", "Cmd+O", "⌘O")]
    [InlineData("edit.redo", "Ctrl+Y", "Cmd+Shift+Z", "⇧⌘Z")]
    [InlineData("search.next", "F3", "Cmd+G", "⌘G")]
    [InlineData("search.previous", "Shift+F3", "Cmd+Shift+G", "⇧⌘G")]
    // #2458: Acrobat Reader's zoom keys on Windows and Linux, Preview's on macOS.
    [InlineData("view.zoomFitPage", "Ctrl+0", "Cmd+9", "⌘9")]
    [InlineData("view.zoomActualSize", "Ctrl+1", "Cmd+0", "⌘0")]
    [InlineData("view.zoomFitWidth", "Ctrl+2", "Cmd+1", "⌘1")]
    // #2456: ⌘E is Use Selection for Find; F1 is Help.
    [InlineData("search.useSelection", "Ctrl+E", "Cmd+E", "⌘E")]
    [InlineData("app.documentation", "F1", "F1", "F1")]
    [InlineData("app.keyboardShortcuts", "Ctrl+/", "Cmd+/", "⌘/")]
    public void PlatformChordsAndHelp_Agree(string id, string windows, string mac, string macHelp)
    {
        var metadata = PdfCommandRegistry.Get(id);
        Assert.Equal(windows, CommandShortcutPolicy.GetChord(metadata, false));
        Assert.Equal(windows, CommandShortcutPolicy.GetDisplayText(metadata, false));
        Assert.Equal(mac, CommandShortcutPolicy.GetChord(metadata, true));
        Assert.Equal(macHelp, CommandShortcutPolicy.GetDisplayText(metadata, true));
    }

    [Fact]
    public void ModeCommands_HaveNoAcceleratorsOnEitherPlatform()
    {
        foreach (var id in new[] { PdfCommandIds.ToggleRedactionMode, PdfCommandIds.SelectTextMode })
            foreach (var mac in new[] { false, true })
            {
                Assert.Null(CommandShortcutPolicy.GetChord(PdfCommandRegistry.Get(id), mac));
                Assert.Null(CommandShortcutPolicy.GetDisplayText(PdfCommandRegistry.Get(id), mac));
            }
    }
}
