using Avalonia.Input;
using Excise.App.Services.Input;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #2150 moved the tab-switch key matching out of <c>MainWindow.OnTabSwitchKeyDown</c>; this pins
/// every key and modifier combination against the code it replaced, on both platforms.
/// </summary>
public class TabSwitchGestureTests
{
    [Fact]
    public void EveryKeyAndModifierCombination_MatchesTheWindowHandlerItReplaced()
    {
        var checkedCases = 0;
        foreach (var key in Enum.GetValues<Key>().Distinct())
            for (var modifiers = 0; modifiers < 16; modifiers++)
                foreach (var isMacOS in new[] { false, true })
                {
                    Assert.Equal(Legacy(key, (KeyModifiers)modifiers, isMacOS),
                        TabSwitchGesture.Step(key, (KeyModifiers)modifiers, isMacOS));
                    checkedCases++;
                }

        Assert.True(checkedCases > 5000);
        Assert.Equal(+1, TabSwitchGesture.Step(Key.Tab, KeyModifiers.Control, isMacOS: false));
        Assert.Equal(-1, TabSwitchGesture.Step(Key.Tab, KeyModifiers.Control | KeyModifiers.Shift, isMacOS: false));
        Assert.Equal(0, TabSwitchGesture.Step(Key.OemCloseBrackets, KeyModifiers.Meta | KeyModifiers.Shift, isMacOS: false));
        Assert.Equal(+1, TabSwitchGesture.Step(Key.OemCloseBrackets, KeyModifiers.Meta | KeyModifiers.Shift, isMacOS: true));
    }

    /// <summary>The body of <c>MainWindow.OnTabSwitchKeyDown</c> before #2150, verbatim.</summary>
    private static int Legacy(Key key, KeyModifiers modifiers, bool isMacOS)
    {
        var control = modifiers.HasFlag(KeyModifiers.Control);
        var shift = modifiers.HasFlag(KeyModifiers.Shift);
        var meta = modifiers.HasFlag(KeyModifiers.Meta);
        int step = 0;

        if (control && key == Key.Tab)
            step = shift ? -1 : +1;
        else if (control && key == Key.PageDown)
            step = +1;
        else if (control && key == Key.PageUp)
            step = -1;
        else if (isMacOS && meta && shift && key == Key.OemCloseBrackets)
            step = +1;
        else if (isMacOS && meta && shift && key == Key.OemOpenBrackets)
            step = -1;
        return step;
    }
}
