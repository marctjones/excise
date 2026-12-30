using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// Preferences → Performance: the preset table, Custom detection, clamping, and
/// persistence. The live effect on a real viewer is in
/// <c>UI/PerformancePreferencesLiveApplyTests</c>.
/// </summary>
public class PerformancePreferencesTests
{

    [Fact]
    public void PresetTable_IsTheDecidedTable()
    {
        int cpu = Environment.ProcessorCount;

        PerformanceSettings.Lean.Should().Be(new PerformanceSettings(
            TileCacheBudgetMb: 64, ThumbnailPrewarm: false, ThumbnailKeepMargin: 16,
            SoftCacheTrims: true, IdleTrimSeconds: 15, RenderThreads: 2));
        // #1565: ThumbnailPrewarm went false in Balanced (Marc, 2026-09-17) —
        // ~110 MB peak, ~80 MB permanent and 5 s of CPU for a disk cache that
        // mainly helps re-opens. Fast keeps it: that preset IS that trade.
        PerformanceSettings.Balanced.Should().Be(new PerformanceSettings(
            TileCacheBudgetMb: 200, ThumbnailPrewarm: false, ThumbnailKeepMargin: 48,
            SoftCacheTrims: true, IdleTrimSeconds: 30, RenderThreads: Math.Clamp(cpu - 1, 2, 6)));
        PerformanceSettings.Responsive.Should().Be(new PerformanceSettings(
            TileCacheBudgetMb: 400, ThumbnailPrewarm: true, ThumbnailKeepMargin: 48,
            SoftCacheTrims: false, IdleTrimSeconds: 30, RenderThreads: Math.Max(1, Math.Min(cpu - 1, 8))));
    }

    [Fact]
    public void Balanced_IsWhatANewWindowJsonAndTheThumbnailSidebarAlreadyDo()
    {
        var fresh = new WindowSettings();
        PerformanceSettings.FromWindowSettings(fresh).Should().Be(PerformanceSettings.Balanced);
        fresh.CacheTrimSoftTriggers.Should().Be(PerformanceSettings.Balanced.SoftCacheTrims);
        fresh.CacheTrimIdleSeconds.Should().Be(PerformanceSettings.Balanced.IdleTrimSeconds);
        ThumbnailSidebarSession.KeepMargin.Should().Be(PerformanceSettings.Balanced.ThumbnailKeepMargin);
        MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false).PerformancePrefs.Settings
            .Should().Be(PerformanceSettings.Balanced, "a view model with no window.json applied runs Balanced");
    }

    [Fact]
    public void WindowJsonWithoutTheFields_LoadsAsBalanced()
    {
        File.WriteAllText(AppPaths.WindowSettingsPath, """{ "Width": 1000, "Height": 700 }""");

        var loaded = WindowSettings.Load();

        loaded.Width.Should().Be(1000, "fixture: the file was read");
        var settings = PerformanceSettings.FromWindowSettings(loaded);
        settings.Should().Be(PerformanceSettings.Balanced);
        settings.DetectPreset().Should().Be(PerformancePreset.Balanced);
    }

    [Fact]
    public void ASavedSoftTriggersFalse_WithNoPresetName_MigratesToTheNearestPreset()
    {
        File.WriteAllText(AppPaths.WindowSettingsPath, """{ "CacheTrimSoftTriggers": false }""");

        var settings = PerformanceSettings.FromWindowSettings(WindowSettings.Load());

        settings.Should().Be(PerformanceSettings.Balanced,
            "#2412: values tuned before the one-choice setting migrate to the nearest preset");
    }

    [Fact]
    public void ASettingFromAnOlderVersion_IsIgnored()
    {
        File.WriteAllText(AppPaths.WindowSettingsPath,
            """{ "PerformancePreset": "Lean", "SinglePageCachedPages": 12, "ThumbnailKeepMargin": 16 }""");

        PerformanceSettings.FromWindowSettings(WindowSettings.Load()).Should().Be(PerformanceSettings.Lean);
    }

    [Fact]
    public void ANamedPreset_IsRederivedForThisMachine_NotReadFromStaleValues()
    {
        var file = new WindowSettings { PerformancePreset = "Fast", RenderThreads = 999, TileCacheBudgetMb = 1 };

        PerformanceSettings.FromWindowSettings(file).Should().Be(PerformanceSettings.Responsive);
    }

    [Fact]
    public void ManualValues_AreClampedToTheirRanges()
    {
        var low = new WindowSettings
        {
            PerformancePreset = PerformanceSettings.ManualPresetName,
            TileCacheBudgetMb = 5,
            ThumbnailKeepMargin = 0,
            CacheTrimIdleSeconds = 1,
            RenderThreads = 0,
        };
        var high = new WindowSettings
        {
            PerformancePreset = PerformanceSettings.ManualPresetName,
            TileCacheBudgetMb = 99_999,
            ThumbnailKeepMargin = 99_999,
            CacheTrimIdleSeconds = 99_999,
            RenderThreads = 99_999,
        };

        var l = PerformanceSettings.FromWindowSettings(low);
        l.TileCacheBudgetMb.Should().Be(32);
        l.ThumbnailKeepMargin.Should().Be(12);
        l.IdleTrimSeconds.Should().Be(10);
        l.RenderThreads.Should().Be(1);

        var h = PerformanceSettings.FromWindowSettings(high);
        h.TileCacheBudgetMb.Should().Be(1024);
        h.ThumbnailKeepMargin.Should().Be(500);
        h.IdleTrimSeconds.Should().Be(600);
        h.RenderThreads.Should().Be(Math.Max(2, Environment.ProcessorCount));
    }

    [Fact]
    public void DetectPreset_NamesEachPreset_CustomOtherwise_AndIgnoresTheIdleDelayWhileTrimsAreOff()
    {
        PerformanceSettings.Lean.DetectPreset().Should().Be(PerformancePreset.Lean);
        PerformanceSettings.Balanced.DetectPreset().Should().Be(PerformancePreset.Balanced);
        PerformanceSettings.Responsive.DetectPreset().Should().Be(PerformancePreset.Responsive);

        (PerformanceSettings.Balanced with { ThumbnailKeepMargin = 49 }).DetectPreset().Should().Be(PerformancePreset.Custom);
        (PerformanceSettings.Lean with { ThumbnailPrewarm = true }).DetectPreset().Should().Be(PerformancePreset.Custom);
        (PerformanceSettings.Balanced with { IdleTrimSeconds = 31 }).DetectPreset().Should().Be(PerformancePreset.Custom,
            "with soft trims on the idle delay is a real difference");
        (PerformanceSettings.Responsive with { IdleTrimSeconds = 99 }).DetectPreset().Should().Be(PerformancePreset.Responsive,
            "with soft trims off the idle delay does nothing");
    }

    [Fact]
    public void Dialog_OffersExactlyLeanBalancedResponsive_EachWithASentence()
    {
        var prefs = new PreferencesViewModel();
        prefs.PerformancePresetOptions.Should().Equal(
            PerformancePreset.Lean, PerformancePreset.Balanced, PerformancePreset.Responsive);
        prefs.SelectedPerformancePreset.Should().Be(PerformancePreset.Balanced);
        prefs.BuildPerformanceSettings().Should().Be(PerformanceSettings.Balanced,
            "#2412: Balanced is today's behaviour");

        var sentences = prefs.PerformancePresetOptions.Select(PreferencesViewModel.DescribePreset).ToList();
        sentences.Should().OnlyHaveUniqueItems();
        sentences.Should().OnlyContain(t => !t.Contains("MB") && !t.Contains("thread"),
            "each choice says what the user notices, not cache sizes");

        prefs.SelectedPerformancePreset = PerformancePreset.Lean;
        prefs.BuildPerformanceSettings().Should().Be(PerformanceSettings.Lean);
        prefs.PerformancePresetDescription.Should().Be(PreferencesViewModel.DescribePreset(PerformancePreset.Lean));

        prefs.SelectedPerformancePreset = PerformancePreset.Custom;
        prefs.SelectedPerformancePreset.Should().Be(PerformancePreset.Lean, "Custom is never a choice");

        prefs.ResetToDefaultsCommand.Execute().Subscribe();
        prefs.SelectedPerformancePreset.Should().Be(PerformancePreset.Balanced);
        prefs.BuildPerformanceSettings().Should().Be(PerformanceSettings.Balanced);
    }

    [Fact]
    public void Dialog_HandSetValues_ShowAsTheNearestChoice_AndAreKeptUntilAnotherIsPicked()
    {
        var manual = PerformanceSettings.Lean with { TileCacheBudgetMb = 72 };
        var main = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        main.PerformancePrefs.ApplyPerformanceSettings(manual);

        var prefs = new PreferencesViewModel();
        prefs.LoadFromMainViewModel(main);
        prefs.SelectedPerformancePreset.Should().Be(PerformancePreset.Lean);
        prefs.BuildPerformanceSettings().Should().Be(manual, "opening Preferences must not undo a benchmark's values");

        prefs.SelectedPerformancePreset = PerformancePreset.Responsive;
        prefs.BuildPerformanceSettings().Should().Be(PerformanceSettings.Responsive);
    }

    [Theory]
    [InlineData("LowMemory", "Lean")]
    [InlineData("Fast", "Responsive")]
    [InlineData("Lean", "Lean")]
    [InlineData("Responsive", "Responsive")]
    [InlineData("Balanced", "Balanced")]
    public void Load_ReadsTheOldAndNewPresetNames(string stored, string expected)
    {
        var settings = new WindowSettings { PerformancePreset = stored, TileCacheBudgetMb = 999 };
        PerformanceSettings.FromWindowSettings(settings).Should().Be(
            PerformanceSettings.For(Enum.Parse<PerformancePreset>(expected)));
    }

    [Fact]
    public void Load_OldCustomValues_MigrateToTheNearestPreset_ManualValuesAreKept()
    {
        var nearLean = new WindowSettings();
        (PerformanceSettings.Lean with { TileCacheBudgetMb = 80 }).WriteTo(nearLean);
        nearLean.PerformancePreset = "Custom";
        PerformanceSettings.FromWindowSettings(nearLean).Should().Be(PerformanceSettings.Lean);

        var nearResponsive = new WindowSettings();
        (PerformanceSettings.Responsive with { TileCacheBudgetMb = 600 }).WriteTo(nearResponsive);
        nearResponsive.PerformancePreset = "Custom";
        PerformanceSettings.FromWindowSettings(nearResponsive).Should().Be(PerformanceSettings.Responsive);

        var manual = PerformanceSettings.Balanced with { TileCacheBudgetMb = 96 };
        var file = new WindowSettings();
        manual.WriteTo(file);
        file.PerformancePreset.Should().Be(PerformanceSettings.ManualPresetName);
        PerformanceSettings.FromWindowSettings(file).Should().Be(manual,
            "tests and benchmarks set exact values in the settings file (#2412)");
    }

    [Fact]
    public void Dialog_RoundTripsThroughTheMainViewModel()
    {
        var main = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        main.PerformancePrefs.ApplyPerformanceSettings(PerformanceSettings.Responsive);

        var prefs = new PreferencesViewModel();
        prefs.LoadFromMainViewModel(main);
        prefs.SelectedPerformancePreset.Should().Be(PerformancePreset.Responsive);

        prefs.SelectedPerformancePreset = PerformancePreset.Lean;
        prefs.SaveToMainViewModel(main);

        main.PerformancePrefs.Settings.Should().Be(PerformanceSettings.Lean);
        main.ThumbnailSession.PrewarmEnabled.Should().BeFalse();
    }

    [Fact]
    public void Save_WritesWindowJsonImmediately_NotWhenTheMainWindowCloses()
    {
        File.Exists(AppPaths.WindowSettingsPath).Should().BeFalse("fixture: each test starts with no window.json");
        var main = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var prefs = new PreferencesViewModel();
        prefs.LoadFromMainViewModel(main);
        prefs.SelectedPerformancePreset = PerformancePreset.Lean;

        main.PerformancePrefs.ApplySavedPreferences(prefs);

        var onDisk = WindowSettings.Load();
        onDisk.PerformancePreset.Should().Be("Lean");
        onDisk.TileCacheBudgetMb.Should().Be(64);
        onDisk.ThumbnailPrewarm.Should().BeFalse();
        onDisk.ThumbnailKeepMargin.Should().Be(16);
        onDisk.CacheTrimSoftTriggers.Should().BeTrue();
        onDisk.CacheTrimIdleSeconds.Should().Be(15);
        PerformanceSettings.FromWindowSettings(onDisk).Should().Be(PerformanceSettings.Lean);
    }

    [Fact]
    public void TheDocumentStateWriter_AndAPreferencesSave_DoNotRevertEachOther()
    {
        var doc = Path.Combine(Path.GetTempPath(), $"excise-perf-docstate-{Guid.NewGuid():N}.pdf");
        File.WriteAllText(doc, "placeholder");
        try
        {
            // A stale snapshot, taken before either write: saving it wholesale is
            // what the old window-close writer did.
            var staleSnapshot = WindowSettings.Load();

            var main = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
            var prefs = new PreferencesViewModel();
            prefs.LoadFromMainViewModel(main);
            prefs.SelectedPerformancePreset = PerformancePreset.Responsive;
            main.PerformancePrefs.ApplySavedPreferences(prefs);

            WindowSettings.Update(s => s.UpdateDocumentState(doc, zoomLevel: 1.5, pageIndex: 3));

            var afterBoth = WindowSettings.Load();
            afterBoth.PerformancePreset.Should().Be("Responsive", "the document-state write must keep the Preferences save");
            afterBoth.DocumentStates.Should().ContainSingle(d => d.LastPageIndex == 3);

            main.PerformancePrefs.ApplySavedPreferences(prefs);
            WindowSettings.Load().DocumentStates.Should().ContainSingle(d => d.LastPageIndex == 3,
                "a Preferences save must keep document states written after startup");

            staleSnapshot.PerformancePreset.Should().BeNull("fixture: the snapshot predates both writes");
        }
        finally
        {
            File.Delete(doc);
        }
    }
}
