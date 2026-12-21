using AwesomeAssertions;
using Avalonia.Input;
using Excise.App.Services.Input;
using Excise.Core.Automation;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#2403: menu items show the platform's zoom chords, not a hard-coded Ctrl one.</summary>
public class CommandShortcutGestureTests
{
    private static KeyGesture? Gesture(string id, bool mac) =>
        CommandShortcutPolicy.GetGesture(PdfCommandRegistry.Get(id), mac);

    [Fact]
    public void ZoomPresets_UsePreviewsKeys_OnMacOS()
    {
        Gesture(PdfCommandIds.ZoomFitWidth, mac: true).Should().Be(new KeyGesture(Key.D1, KeyModifiers.Meta));
        Gesture(PdfCommandIds.ZoomFitPage, mac: true).Should().Be(new KeyGesture(Key.D9, KeyModifiers.Meta));
        Gesture(PdfCommandIds.ZoomActualSize, mac: true).Should().Be(new KeyGesture(Key.D0, KeyModifiers.Meta));
    }

    [Fact]
    public void ZoomPresets_UseAcrobatsKeys_Elsewhere()
    {
        Gesture(PdfCommandIds.ZoomFitWidth, mac: false).Should().Be(new KeyGesture(Key.D2, KeyModifiers.Control));
        Gesture(PdfCommandIds.ZoomFitPage, mac: false).Should().Be(new KeyGesture(Key.D0, KeyModifiers.Control));
        Gesture(PdfCommandIds.ZoomActualSize, mac: false).Should().Be(new KeyGesture(Key.D1, KeyModifiers.Control));
    }
}
