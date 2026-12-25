using System;
using Excise.App.Models;
using Excise.Core.Document;
using ReactiveUI;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Preferences → Performance: the memory/CPU trade-offs the user chose, applied
/// to the running app at once. The thumbnail sidebar is owned here; the viewer
/// and the cache-trim coordinator belong to the window and App, which listen to
/// <see cref="PerformanceSettingsApplied"/>.
/// </summary>
internal partial class MainWindowViewModel
{
    private PerformanceSettings _performanceSettings = PerformanceSettings.Balanced;

    /// <summary>The performance settings in force.</summary>
    internal PerformanceSettings PerformanceSettings => _performanceSettings;

    /// <summary>
    /// Raised on the UI thread after <see cref="ApplyPerformanceSettings"/>, so
    /// the window can push the values into the viewer and the trim coordinator.
    /// </summary>
    internal event EventHandler<PerformanceSettings>? PerformanceSettingsApplied;

    /// <summary>
    /// #1650: the page a "current page" COMMAND acts on — the page with the
    /// greatest visible area in the viewport, supplied by the viewer.
    /// </summary>
    /// <remarks>
    /// <para><see cref="CurrentPageIndex"/> tracks the viewer's scroll anchor,
    /// which is the page owning the TOP EDGE of the viewport. That is right for
    /// anchoring and wrong for commands: two pixels of the previous page
    /// peeking in at the top made it "current" while the reader was looking at
    /// the next one, and Remove Current Page removed the page they were not
    /// looking at. Reported live.</para>
    /// <para>Null when no viewer is bound (headless view-model tests, a window
    /// mid-teardown), in which case <see cref="CommandTargetPageIndex"/> falls
    /// back to the anchor — the old behaviour, which is still the best answer
    /// available without a viewport.</para>
    /// </remarks>
    internal Func<int?>? ViewerMostVisiblePageProvider { get; set; }

    /// <summary>
    /// 1-based page the document context menu was opened on, 0 when none. Bound one-way-to-source
    /// from <c>PdfViewerControl.ContextMenuPageNumber</c> (#1817).
    /// </summary>
    public int ContextMenuPageNumber { get; set; }

    private PdfAnnotation? _contextMenuAnnotation;

    /// <summary>
    /// The annotation that was right-clicked, or null (#1815). Bound one-way-to-source from
    /// <c>PdfViewerControl.ContextMenuAnnotation</c>; reactive so the menu's Edit/Delete items show and hide with it.
    /// </summary>
    public PdfAnnotation? ContextMenuAnnotation
    {
        get => _contextMenuAnnotation;
        set
        {
            if (ReferenceEquals(_contextMenuAnnotation, value)) return;
            this.RaiseAndSetIfChanged(ref _contextMenuAnnotation, value);
            this.RaisePropertyChanged(nameof(HasContextMenuAnnotation));
            this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsSelected));
            this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsStickyNote));
            this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsSignature));
            this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsLocked));
            this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsUnlocked));
        }
    }

    /// <summary>Whether the right-clicked annotation is locked (Locked or LockedContents, #2508): the menu offers Unlock.</summary>
    public bool ContextMenuAnnotationIsLocked => _contextMenuAnnotation is { } a && (a.IsLocked || a.IsContentsLocked);

    /// <summary>Whether the right-clicked annotation is unlocked: the menu offers Lock.</summary>
    public bool ContextMenuAnnotationIsUnlocked => _contextMenuAnnotation != null && !ContextMenuAnnotationIsLocked;

    public bool HasContextMenuAnnotation => _contextMenuAnnotation != null;
    public bool ContextMenuAnnotationIsStickyNote => _contextMenuAnnotation?.Subtype == PdfAnnotationSubtype.Text;

    /// <summary>
    /// The 0-based page every "current page" command must operate on (#1650).
    /// </summary>
    internal int CommandTargetPageIndex
    {
        get
        {
            // #1817: a command run from the right-click menu acts on the page that was right-clicked.
            if (ContextMenuPageNumber >= 1 && ContextMenuPageNumber <= Math.Max(1, TotalPages))
                return ContextMenuPageNumber - 1;

            var page = ViewerMostVisiblePageProvider?.Invoke();
            if (page is not int oneBased || oneBased < 1 || oneBased > Math.Max(1, TotalPages))
                return CurrentPageIndex;
            return oneBased - 1;
        }
    }

    /// <summary>
    /// Apply <paramref name="settings"/> (clamped) now. UI thread.
    /// <paramref name="fromPersistedStartup"/> is the window restoring
    /// window.json: then thumbnail pre-render is only ever turned OFF, because
    /// on is already the session default and a restore must not re-enable
    /// work that the host (or a test) disabled before the window existed.
    /// </summary>
    internal void ApplyPerformanceSettings(PerformanceSettings settings, bool fromPersistedStartup = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings = settings.Clamped();
        _performanceSettings = settings;

        _thumbnailSession.KeepMarginPages = settings.ThumbnailKeepMargin;
        // #1565: the idle delay is the app's ONE definition of idle. It gates
        // the background thumbnail pre-render as well as the cache trim, so
        // lowering it makes thumbnails warm sooner. Applied whether or not soft
        // trims are on: it is a duration, not a trim trigger.
        _thumbnailSession.PrewarmIdleDelay = TimeSpan.FromSeconds(settings.IdleTrimSeconds);
        if (!fromPersistedStartup || !settings.ThumbnailPrewarm)
            _thumbnailSession.PrewarmEnabled = settings.ThumbnailPrewarm;

        PerformanceSettingsApplied?.Invoke(this, settings);
    }

    /// <summary>
    /// The Preferences dialog's Save: copy its values here, apply them, and
    /// write window.json immediately rather than when the main window closes.
    /// Runs on the UI thread (called from the dialog's Save command).
    /// </summary>
    internal void ApplySavedPreferences(PreferencesViewModel preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        preferences.SaveToMainViewModel(this);
        // #1551: preferences are app-wide; every other open document gets them.
        SessionHost?.ApplyPreferencesToOtherSessions(preferences);
        _settingsStore.Update(WritePreferencesTo);
        _logger.LogInformation("Preferences saved: performance preset {Preset}", _performanceSettings.DetectPreset());
    }

    /// <summary>
    /// The first window to show this session restores window.json's preferences into it: view
    /// modes, panes, text and redaction options, printing, document opening, appearance and
    /// FormCalc. The window then subscribes, restores the annotation palette, and calls
    /// <see cref="ApplyPersistedPerformanceSettings"/>; that order is what lets the performance
    /// restore reach the viewer through the path a Preferences save takes.
    /// </summary>
    internal void ApplyPersistedPreferences(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ApplyContinuousScrollPreference(settings.ContinuousScrollEnabled);
        ApplyPageSpreadPreference(settings.TwoPageView, settings.CoverPageAlone);
        IsDarkPages = settings.DarkPages; // #2316
        ApplySidebarPreference(settings.SidebarOpen, settings.SidebarPane);
        if (Enum.TryParse<Excise.Core.Text.ReadingOrderStrategy>(
                settings.ReadingOrderStrategy, out var strategy))
            ApplyReadingOrderStrategyPreference(strategy);
        if (Enum.TryParse<Excise.Core.Text.WhitespaceMode>(
                settings.WhitespaceMode, out var whitespaceMode))
            ApplyWhitespaceModePreference(whitespaceMode);
        RedactionPreferences = settings.Redaction;
        ApplyPrintScalingPreference(settings.PrintScaling);
        ApplyDocumentOpenModePreference(settings.DocumentOpenMode);
        ApplyAppearancePreference(settings.Appearance); // #2002
        RunFormCalc = settings.RunFormCalc;
        KeepUnsavedWork = settings.KeepUnsavedWork; // #2664
        OpenNotesOnHover = settings.OpenNotesOnHover; // #2455
        ReduceMotion = settings.ReduceMotion; // #2546
        TranslucentSidebar = settings.TranslucentSidebar; // #2545
        CommentAuthorName = settings.CommentAuthorName; // #2509
        EnforceDocumentRestrictionsPreference = settings.EnforceDocumentRestrictions; // #2409
        FasterPageTurns = settings.FasterPageTurns; // #2526
        ApplyAnnotationToolbarPreference(settings.AnnotationToolbarVisible);
        IsFormsToolbarVisible = settings.FormsToolbarVisible;
    }

    /// <summary>
    /// The last step of restoring window.json: the performance settings, then
    /// <see cref="WindowPreferencesApplied"/>.
    /// </summary>
    internal void ApplyPersistedPerformanceSettings(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ApplyPerformanceSettings(PerformanceSettings.FromWindowSettings(settings), fromPersistedStartup: true);
        WindowPreferencesApplied = true;
    }

    /// <summary>
    /// What a closing window writes for the session it shows: the view modes and panes it
    /// restores next launch, and every preference.
    /// </summary>
    internal void WriteWindowStateTo(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.ContinuousScrollEnabled = ContinuousScrollPreference;
        settings.TwoPageView = IsTwoPageView;
        settings.CoverPageAlone = ShowCoverPageAlone;
        settings.DarkPages = IsDarkPages; // #2316
        settings.SidebarOpen = IsSidebarOpen;
        settings.SidebarPane = ChosenSidebarPaneName;
        settings.AnnotationToolbarVisible = IsAnnotationToolbarVisible;
        settings.FormsToolbarVisible = IsFormsToolbarVisible;
        WritePreferencesTo(settings);
    }

    /// <summary>
    /// Copy every Preferences-owned value into <paramref name="settings"/>.
    /// Window geometry and document state are not touched; their writers own them.
    /// </summary>
    internal void WritePreferencesTo(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.ReadingOrderStrategy = ReadingOrderStrategy.ToString();
        settings.WhitespaceMode = WhitespaceMode.ToString();
        // #1052/#1169/#1189: redaction policy is a preference like any
        // other. A security choice that silently resets to the less-safe
        // default on every launch is worse than no choice at all.
        settings.Redaction = RedactionPreferences;
        settings.PrintScaling = PrintScaling.ToString();
        settings.DocumentOpenMode = DocumentOpenMode.ToString(); // #1463
        settings.Appearance = Appearance.ToString(); // #2002
        settings.RunFormCalc = RunFormCalc; // #1570
        settings.KeepUnsavedWork = KeepUnsavedWork; // #2664
        settings.OpenNotesOnHover = OpenNotesOnHover; // #2455
        settings.ReduceMotion = ReduceMotion; // #2546
        settings.TranslucentSidebar = TranslucentSidebar; // #2545
        settings.CommentAuthorName = CommentAuthorName; // #2509
        settings.EnforceDocumentRestrictions = EnforceDocumentRestrictionsPreference; // #2409
        settings.FasterPageTurns = FasterPageTurns; // #2526
        _performanceSettings.WriteTo(settings);
    }
}
