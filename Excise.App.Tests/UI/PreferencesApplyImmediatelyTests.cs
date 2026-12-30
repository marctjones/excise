using System;
using System.Diagnostics;
using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.App.Controls;
using Excise.Redaction;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2000 — Preferences has no Save button: changes apply as they are made and
/// whatever the window shows when it closes is what applies and persists. The
/// redaction profile is the case that matters: a switch to Maximum that silently
/// failed to apply would leave every later redaction on the weaker Standard
/// profile while the user believes otherwise.
/// </summary>
[Collection("AvaloniaTests")]
public class PreferencesApplyImmediatelyTests
{
    private sealed class Harness
    {
        public required MainWindowViewModel Main { get; init; }
        public required PreferencesViewModel Prefs { get; init; }
        public required PreferencesWindow Window { get; init; }
        public int Applies { get; set; }
    }

    private static async Task<Harness> OpenAsync()
    {
        var main = MainWindowViewModelTestFactory.Create();
        var prefs = new PreferencesViewModel();
        prefs.LoadFromMainViewModel(main);
        Harness? h = null;
        prefs.ApplyRequested = () =>
        {
            h!.Applies++;
            main.PerformancePrefs.ApplySavedPreferences(prefs);
        };
        var window = new PreferencesWindow { DataContext = prefs };
        h = new Harness { Main = main, Prefs = prefs, Window = window };
        window.Show();
        await KeyboardTestHelpers.FlushDispatcherAsync();
        return h;
    }

    private static async Task ChooseNextProfileByKeyboard(PreferencesWindow window)
    {
        var combo = window.FindControl<ComboBox>("RedactionProfileComboBox")!;
        combo.Focus();
        combo.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
        await KeyboardTestHelpers.FlushDispatcherAsync();
    }

    private static async Task WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < timeout)
        {
            await Task.Delay(50);
            await KeyboardTestHelpers.FlushDispatcherAsync();
        }
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ClosingTheWindow_AppliesTheLastChange_EvenBeforeItSettles()
    {
        var h = await OpenAsync();
        h.Main.RedactionPreferences.Profile.Should().Be(RedactionProfile.Standard);

        await ChooseNextProfileByKeyboard(h.Window);
        h.Prefs.RedactionProfile.Should().Be(RedactionProfile.Maximum, "the keypress must reach the bound control");
        h.Window.HasPendingApply.Should().BeTrue("the change is still settling");

        h.Window.Close();   // no button: the window's own close
        await KeyboardTestHelpers.FlushDispatcherAsync();

        h.Main.RedactionPreferences.Profile.Should().Be(RedactionProfile.Maximum,
            "what the window showed when it closed is what applies");
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ARedactionChange_AppliesWhileTheWindowIsStillOpen()
    {
        var h = await OpenAsync();
        try
        {
            await ChooseNextProfileByKeyboard(h.Window);
            await WaitUntil(() => h.Main.RedactionPreferences.Profile == RedactionProfile.Maximum,
                PreferencesWindow.ApplyDelay * 10);

            h.Main.RedactionPreferences.Profile.Should().Be(RedactionProfile.Maximum,
                "the profile applies once the change settles, without closing the window");
            h.Applies.Should().Be(1, "one change, one apply");
        }
        finally
        {
            h.Window.Close();
        }
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task NothingApplies_AfterTheWindowCloses_OrFromTheChoiceDescription()
    {
        var h = await OpenAsync();
        PreferencesViewModel.IsReadout(nameof(PreferencesViewModel.PerformancePresetDescription)).Should().BeTrue(
            "the choice's description follows the choice; it is not a preference of its own");
        await Task.Delay(PreferencesWindow.ApplyDelay * 2);
        await KeyboardTestHelpers.FlushDispatcherAsync();
        h.Applies.Should().Be(0, "opening the window applies nothing");

        h.Window.Close();
        await KeyboardTestHelpers.FlushDispatcherAsync();
        var afterClose = h.Applies;

        h.Prefs.RedactionProfile = RedactionProfile.Maximum;
        await Task.Delay(PreferencesWindow.ApplyDelay * 2);
        await KeyboardTestHelpers.FlushDispatcherAsync();
        h.Applies.Should().Be(afterClose, "no timer outlives the window");
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ResetToDefaults_AsksFirst_AndADeclineChangesNothing()
    {
        var h = await OpenAsync();
        try
        {
            h.Prefs.RedactionProfile = RedactionProfile.Maximum;
            var answer = false;
            h.Prefs.ConfirmReset = () => Task.FromResult(answer);

            await h.Prefs.ResetToDefaultsCommand.Execute();
            h.Prefs.RedactionProfile.Should().Be(RedactionProfile.Maximum, "declining the confirmation resets nothing");

            answer = true;
            await h.Prefs.ResetToDefaultsCommand.Execute();
            h.Prefs.RedactionProfile.Should().Be(RedactionProfile.Standard);
        }
        finally
        {
            h.Window.Close();
        }
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ChoosingACategory_ScrollsItsSectionIntoView()
    {
        var h = await OpenAsync();
        try
        {
            var nav = h.Window.FindControl<ListBox>("SettingsNav")!;
            var scroller = h.Window.FindControl<ScrollViewer>("SettingsScroller")!;
            // Text, not Redaction: since #2464 moved the matching options out, Redaction is
            // short enough that the pane reaches its end before the header reaches the top.
            var header = h.Window.FindControl<TextBlock>("SectionText")!;
            scroller.Offset.Y.Should().Be(0);

            nav.SelectedIndex = 2; // Text
            await KeyboardTestHelpers.FlushDispatcherAsync();

            scroller.Offset.Y.Should().BeGreaterThan(0, "Text sits below the fold");
            var top = global::Avalonia.VisualExtensions.TranslatePoint(header, new global::Avalonia.Point(0, 0), scroller)!.Value.Y;
            top.Should().BeInRange(0, 40, "the chosen section's header lands at the top of the pane");
        }
        finally
        {
            h.Window.Close();
        }
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task TheReportOnlyLeakWarning_IsNeverBehindDetails()
    {
        var h = await OpenAsync();
        try
        {
            var warning = h.Window.GetLogicalDescendants().OfType<Excise.App.Controls.NoticeBar>()
                .Single(t => t.Message?.Contains("the redacted text stays in the document") == true);
            warning.GetLogicalAncestors().OfType<Expander>().Should().BeEmpty(
                "a data-leak warning must not hide behind a collapsed Details expander");
            warning.IsEffectivelyVisible.Should().BeTrue();
        }
        finally
        {
            h.Window.Close();
        }
    }
}
