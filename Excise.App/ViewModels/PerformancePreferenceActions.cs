using System;
using Excise.App.Models;
using Microsoft.Extensions.Logging;
using Excise.Content.Text;

namespace Excise.App.ViewModels;

/// <summary>Preferences → Performance, and writing or restoring window.json preferences.</summary>
internal sealed class PerformancePreferenceActions
{
    private readonly MainWindowViewModel _vm;
    private PerformanceSettings _settings = PerformanceSettings.Balanced;

    internal PerformancePreferenceActions(MainWindowViewModel vm) => _vm = vm;

    /// <summary>
    /// Raised on the UI thread after <see cref="ApplyPerformanceSettings"/>, so
    /// the window can push the values into the viewer and the trim coordinator.
    /// </summary>
    internal event EventHandler<PerformanceSettings>? SettingsApplied;

    /// <summary>The session is ending: nobody hears about later changes.</summary>
    internal void Release() => SettingsApplied = null;

    internal PerformanceSettings Settings => _settings;

    internal void ApplyPerformanceSettings(PerformanceSettings settings, bool fromPersistedStartup = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings = settings.Clamped();
        _settings = settings;

        _vm._thumbnailSession.KeepMarginPages = settings.ThumbnailKeepMargin;
        _vm._thumbnailSession.PrewarmIdleDelay = TimeSpan.FromSeconds(settings.IdleTrimSeconds);
        if (!fromPersistedStartup || !settings.ThumbnailPrewarm)
            _vm._thumbnailSession.PrewarmEnabled = settings.ThumbnailPrewarm;

        SettingsApplied?.Invoke(_vm, settings);
    }

    internal void ApplySavedPreferences(PreferencesViewModel preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        preferences.SaveToMainViewModel(_vm);
        _vm.Session.SessionHost?.ApplyPreferencesToOtherSessions(preferences);
        _vm._settingsStore.Update(WritePreferencesTo);
        _vm._logger.LogInformation("Preferences saved: performance preset {Preset}", _settings.DetectPreset());
    }

    internal void ApplyPersistedPreferences(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _vm.PageLayout.ApplyContinuousScrollPreference(settings.ContinuousScrollEnabled);
        _vm.PageLayout.ApplyPageSpreadPreference(settings.TwoPageView, settings.CoverPageAlone);
        _vm.PageDisplay.IsDarkPages = settings.DarkPages;
        _vm.Sidebar.ApplySidebarPreference(settings.SidebarOpen, settings.SidebarPane);
        if (Enum.TryParse<Excise.Content.Text.ReadingOrderStrategy>(
                settings.ReadingOrderStrategy, out var strategy))
            _vm.ApplyReadingOrderStrategyPreference(strategy);
        if (Enum.TryParse<Excise.Content.Text.WhitespaceMode>(
                settings.WhitespaceMode, out var whitespaceMode))
            _vm.ApplyWhitespaceModePreference(whitespaceMode);
        _vm.RedactionPreferences = settings.Redaction;
        _vm.Printing.ApplyPrintScalingPreference(settings.PrintScaling);
        _vm.Printing.PrintAsImage = settings.PrintAsImage;
        _vm.Session.ApplyDocumentOpenModePreference(settings.DocumentOpenMode);
        _vm.Session.ApplyAppearancePreference(settings.Appearance);
        _vm.Session.Language = Enum.TryParse<InterfaceLanguage>(settings.Language, out var language) ? language : default;
        _vm.Session.RunFormCalc = settings.RunFormCalc;
        _vm.RecoveryActions.KeepUnsavedWork = settings.KeepUnsavedWork;
        _vm.StickyNotes.OpenOnHover = settings.OpenNotesOnHover;
        _vm.Session.ReduceMotion = settings.ReduceMotion;
        _vm.Session.TranslucentSidebar = settings.TranslucentSidebar;
        _vm.CommentAuthorName = settings.CommentAuthorName;
        _vm.Permissions.EnforceDocumentRestrictionsPreference = settings.EnforceDocumentRestrictions;
        _vm.Session.FasterPageTurns = settings.FasterPageTurns;
        _vm.AnnotationTools.ApplyAnnotationToolbarPreference(settings.AnnotationToolbarVisible);
        _vm.FormFields.IsFormsToolbarVisible = settings.FormsToolbarVisible;
    }

    internal void ApplyPersistedPerformanceSettings(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ApplyPerformanceSettings(PerformanceSettings.FromWindowSettings(settings), fromPersistedStartup: true);
        _vm.Session.WindowPreferencesApplied = true;
    }

    internal void WriteWindowStateTo(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.ContinuousScrollEnabled = _vm.PageLayout.ContinuousScrollPreference;
        settings.TwoPageView = _vm.PageLayout.IsTwoPageView;
        settings.CoverPageAlone = _vm.PageLayout.ShowCoverPageAlone;
        settings.DarkPages = _vm.PageDisplay.IsDarkPages;
        settings.SidebarOpen = _vm.Sidebar.IsSidebarOpen;
        settings.SidebarPane = _vm.Sidebar.ChosenSidebarPaneName;
        settings.AnnotationToolbarVisible = _vm.AnnotationTools.IsAnnotationToolbarVisible;
        settings.FormsToolbarVisible = _vm.FormFields.IsFormsToolbarVisible;
        WritePreferencesTo(settings);
    }

    internal void WritePreferencesTo(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.ReadingOrderStrategy = _vm.ReadingOrderStrategy.ToString();
        settings.WhitespaceMode = _vm.WhitespaceMode.ToString();
        settings.Redaction = _vm.RedactionPreferences;
        settings.PrintScaling = _vm.Printing.PrintScaling.ToString();
        settings.PrintAsImage = _vm.Printing.PrintAsImage;
        settings.DocumentOpenMode = _vm.Session.DocumentOpenMode.ToString();
        settings.Appearance = _vm.Session.Appearance.ToString();
        settings.Language = _vm.Session.Language.ToString();
        settings.RunFormCalc = _vm.Session.RunFormCalc;
        settings.KeepUnsavedWork = _vm.RecoveryActions.KeepUnsavedWork;
        settings.OpenNotesOnHover = _vm.StickyNotes.OpenOnHover;
        settings.ReduceMotion = _vm.Session.ReduceMotion;
        settings.TranslucentSidebar = _vm.Session.TranslucentSidebar;
        settings.CommentAuthorName = _vm.CommentAuthorName;
        settings.EnforceDocumentRestrictions = _vm.Permissions.EnforceDocumentRestrictionsPreference;
        settings.FasterPageTurns = _vm.Session.FasterPageTurns;
        _settings.WriteTo(settings);
    }
}
