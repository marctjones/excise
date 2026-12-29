using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Excise.App.Services;
using Excise.Core.IO;
using Excise.Core.Operations;
using Excise.Core.Redaction;
using Microsoft.Extensions.Logging;

namespace Excise.App.Models;

/// <summary>
/// Window settings for persistence across sessions.
/// Saves window position, size, and state.
/// Also persists per-document zoom level and last page index.
///
/// See Issue #23: Save and restore window position, size, zoom level, and last page
/// Uses AppPaths for cross-platform storage locations (Issues #265, #266, #267).
/// </summary>
internal class WindowSettings
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 1200;
    public double Height { get; set; } = 800;
    public bool IsMaximized { get; set; }
    public bool ContinuousScrollEnabled { get; set; } = true;

    /// <summary>Two pages side by side in the continuous view (#2313).</summary>
    public bool TwoPageView { get; set; }

    /// <summary>In the two-page view, the first page alone as a cover (#2313).</summary>
    public bool CoverPageAlone { get; set; }

    /// <summary>Light text on dark pages, on screen only (#2316).</summary>
    public bool DarkPages { get; set; }

    /// <summary>On a phone, page width leaves the blank margins off the screen (#2695).</summary>
    public bool CropMargins { get; set; } = true;

    /// <summary>On a tablet, whether Pages is open beside the page.</summary>
    public bool TabletPaneOpen { get; set; }

    /// <summary>On a tablet, the width given to the panel beside the page. Null until it is dragged.</summary>
    public double? TabletPaneWidth { get; set; }

    /// <summary>Whether the left sidebar is open when a document is (#2452). Open by default.</summary>
    public bool SidebarOpen { get; set; } = true;

    /// <summary>
    /// The sidebar pane last chosen (#2452), as a <c>SidebarPane</c> name. A document that
    /// cannot fill it opens on Thumbnails.
    /// </summary>
    public string SidebarPane { get; set; } = "Thumbnails";

    /// <summary>
    /// Text-selection reading-order strategy (#774). Persisted as a string so
    /// the source-generated JSON stays simple; parsed back to
    /// <see cref="Excise.Core.Text.ReadingOrderStrategy"/> on load.
    /// Defaults to the highest-quality multi-column behaviour.
    /// </summary>
    public string ReadingOrderStrategy { get; set; } = "ColumnAware";

    /// <summary>
    /// Copied-text whitespace mode. Persisted as a string; parsed back to
    /// <see cref="Excise.Core.Text.WhitespaceMode"/> on load. Defaults to
    /// paragraph/list-aware <c>Smart</c>.
    /// </summary>
    public string WhitespaceMode { get; set; } = "Smart";

    /// <summary>
    /// The redaction preferences (#1840). Nested; a window.json that predates
    /// this holds them as six flat keys, which <see cref="Load"/> still reads.
    /// </summary>
    public RedactionPreferences Redaction { get; set; } = new();

    /// <summary>
    /// The settings schema the file was last saved under (Refs #1715). 0 for a
    /// window.json written before the field existed. <see cref="Save"/> always
    /// stamps <see cref="CurrentSettingsVersion"/>; <see cref="Load"/> runs each
    /// one-time migration for the versions above this value, then saves, so a
    /// migration runs once and a choice made afterwards is never reverted.
    /// Version 1: a saved <c>FixedMarker</c> width (the old default) is reset to
    /// the engine default.
    /// </summary>
    public int SettingsVersion { get; set; }

    /// <summary>The schema version <see cref="Save"/> writes.</summary>
    internal const int CurrentSettingsVersion = 2;

    /// <summary>
    /// Print page scaling (#1545). Persisted as a string; parsed back to
    /// <see cref="Excise.App.Services.Printing.PrintScalingMode"/>.
    /// </summary>
    public string PrintScaling { get; set; } = "ShrinkOversized";

    /// <summary>Print whole pages as pictures (#2374).</summary>
    public bool PrintAsImage { get; set; }

    /// <summary>
    /// Where a document opens when the window already shows one (#1463).
    /// Persisted as a string; parsed back to
    /// <see cref="Excise.App.Models.DocumentOpenMode"/>.
    /// </summary>
    public string DocumentOpenMode { get; set; } = "Automatic";

    /// <summary>
    /// Light or dark chrome (#2002). Persisted as a string; parsed back to
    /// <see cref="Excise.App.Models.AppearanceMode"/>. System follows the OS.
    /// </summary>
    public string Appearance { get; set; } = "System";

    /// <summary>The language of the interface (#2947), an <see cref="Localization.InterfaceLanguage"/> name.</summary>
    public string Language { get; set; } = "Computer";

    /// <summary>
    /// Run a dynamic XFA form's FormCalc initialize and calculate scripts when it opens (#1570).
    /// On by default; see docs/architecture/xfa-rendering.md, "FormCalc threat model".
    /// </summary>
    public bool RunFormCalc { get; set; } = true;

    /// <summary>Keep unsaved work on disk against a crash (#2664). On by default.</summary>
    public bool KeepUnsavedWork { get; set; } = true;

    /// <summary>
    /// Open a note's card while the pointer rests on its icon, and close it when the pointer
    /// leaves (#2455). Off by default: a click opens it, as §12.5.6.4 describes.
    /// </summary>
    public bool OpenNotesOnHover { get; set; }

    /// <summary>Show panels and button states at once instead of fading them (#2546).</summary>
    public bool ReduceMotion { get; set; }

    /// <summary>
    /// Let the desktop show softly through the sidebar where the system supports it (#2545).
    /// Off by default, and the window is then fully opaque.
    /// </summary>
    public bool TranslucentSidebar { get; set; }

    /// <summary>The author written into new comments (#2509). Empty, the default, writes none.</summary>
    public string CommentAuthorName { get; set; } = string.Empty;

    /// <summary>The certificate file Sign with Certificate used last (#2557). Never its password.</summary>
    public string? SigningCertificatePath { get; set; }

    /// <summary>The fingerprint of the installed certificate used last (#2559); null when it was a file.</summary>
    public string? SigningCertificateThumbprint { get; set; }

    /// <summary>What a certificate signature shows on the page: a <c>SignatureShows</c> name.</summary>
    public string SignatureShows { get; set; } = "NameAndDate";

    /// <summary>The last text size of a certificate signature's box, in points, from which its size follows.</summary>
    public double SignatureTextSize { get; set; } = 9;

    /// <summary>
    /// Refuse what a document's /P restrictions deny (#2409). Off by default: print, copy, export,
    /// annotations, forms and page edits work on a restricted document, and the status bar says so.
    /// </summary>
    public bool EnforceDocumentRestrictions { get; set; }

    /// <summary>
    /// macOS: show a page turn without waiting for the next display refresh (#2526). On by
    /// default; scrolling and zooming stay synced either way.
    /// </summary>
    public bool FasterPageTurns { get; set; } = true;

    /// <summary>
    /// Trim the viewer's caches when the OS reports memory pressure (#1478).
    /// Only fires when the OS asks, so it is on by default. No UI: an
    /// internal switch for A/B measurement in a live session.
    /// </summary>
    public bool CacheTrimOnMemoryPressure { get; set; } = true;

    /// <summary>
    /// Trim the viewer's scroll-back caches when the window is deactivated or
    /// minimized, and after <see cref="CacheTrimIdleSeconds"/> without viewer
    /// activity (#1478). On by default since the 2026-09-14 live session
    /// (#1483 L5, IRS 1040 instructions): scroll-back after a trim rendered
    /// bands at p50 15 ms / max 32 ms with no blank tiles, and idle CPU stayed
    /// at 0.08%. What a trim saves shows in the footprint only once the
    /// allocator returns its empty regions (0 MB after one trim, 195 MB after
    /// the next), so treat it as a cheap best effort. A window.json that already
    /// holds false keeps it. No UI.
    /// </summary>
    public bool CacheTrimSoftTriggers { get; set; } = true;

    /// <summary>Idle delay for <see cref="CacheTrimSoftTriggers"/>, in seconds.</summary>
    public int CacheTrimIdleSeconds { get; set; } = 30;

    /// <summary>
    /// The optional second annotation-tools toolbar row (#1789). Off by
    /// default — the Annotate menu and main toolbar already cover access.
    /// </summary>
    public bool AnnotationToolbarVisible { get; set; }

    /// <summary>The forms toolbar row (#2410): Form Authoring and Auto-detect Fields. Off by default.</summary>
    public bool FormsToolbarVisible { get; set; }

    /// <summary>
    /// The document on screen when the system last put the app in the background, to open again if
    /// it then ended the app (#2678). Written only where the app has one screen and no windows.
    /// </summary>
    public string? OpenDocument { get; set; }

    /// <summary>Every document open then, <see cref="OpenDocument"/> among them, in the order they were opened (#2694).</summary>
    public List<string> OpenDocuments { get; set; } = [];

    /// <summary>The language model the user chose, if any. Off by default.</summary>
    public Services.Assistant.AssistantSettings Assistant { get; set; } = new();

    // ── Preferences → Performance ────────────────────────────────────────────
    // Read through PerformanceSettings.FromWindowSettings, written through
    // PerformanceSettings.WriteTo. Every default below is the Balanced value,
    // and PerformancePreset defaults to null, so a window.json written before
    // these fields existed resolves from its values: all defaults read as
    // Balanced, and a saved CacheTrimSoftTriggers=false is kept (as Custom).

    /// <summary>
    /// The preset last saved (a <see cref="Models.PerformancePreset"/> name), or
    /// null. A named preset is re-derived for this machine on load; Custom or
    /// null uses the individual values below.
    /// </summary>
    public string? PerformancePreset { get; set; }

    /// <summary>Budget of the cache of drawn page tiles, MiB.</summary>
    public int TileCacheBudgetMb { get; set; } = 200;

    /// <summary>Background thumbnail pre-render after a document opens.</summary>
    // #1565: off by default — see PerformanceSettings.Balanced for the measurement.
    public bool ThumbnailPrewarm { get; set; }

    /// <summary>Thumbnails kept in memory either side of the visible ones.</summary>
    public int ThumbnailKeepMargin { get; set; } = 48;

    /// <summary>Concurrent continuous-view band renders.</summary>
    public int RenderThreads { get; set; } = Math.Clamp(Environment.ProcessorCount - 1, 2, 6);

    private static readonly object StoreLock = new();

    /// <summary>
    /// The one way to write window.json: load the file as it is NOW, apply
    /// <paramref name="mutate"/>, save, all under one lock. Every writer
    /// changes only the fields it owns, so the window-close writer cannot
    /// revert a Preferences save and the document-state writer cannot revert
    /// either (before this, each saved a whole snapshot and the last one won).
    /// When the file is there but cannot be read, nothing is changed: saving would
    /// replace every other setting with its default (#2894).
    /// </summary>
    public static void Update(Action<WindowSettings> mutate, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        lock (StoreLock)
        {
            if (Read(logger) is not { } settings)
                return;
            mutate(settings);
            settings.Save(logger);
        }
    }

    /// <summary>
    /// Per-document state: file path -> (zoom level, last page index, timestamp).
    /// Limited to 50 most recent documents to avoid unbounded growth.
    /// </summary>
    public List<DocumentState> DocumentStates { get; set; } = new();

    /// <summary>
    /// Per-document state model.
    /// </summary>
    public class DocumentState
    {
        public string FilePath { get; set; } = string.Empty;
        public double ZoomLevel { get; set; } = 1.0;
        public int LastPageIndex { get; set; }
        public DateTime LastAccessed { get; set; } = DateTime.UtcNow;
    }

    // Use AppPaths for cross-platform correct paths
    private static string SettingsPath => AppPaths.WindowSettingsPath;

    /// <summary>
    /// Load settings from disk, or return default settings if there are none or they cannot be read.
    /// A damaged file is set aside first.
    /// </summary>
    public static WindowSettings Load(ILogger? logger = null)
    {
        lock (StoreLock)
            return Read(logger) ?? new WindowSettings();
    }

    /// <summary>The settings on disk, defaults when there is no usable file, or null when there is one that must not be replaced.</summary>
    private static WindowSettings? Read(ILogger? logger)
    {
        try
        {
            if (SavedFile.Read(SettingsPath, Parse, "the settings", logger) is not { } settings)
                return new WindowSettings();

            if (MigrateToCurrent(settings))
                settings.Save(logger);

            // Only the text is checked, not the files (#2902): one on a network folder that doesn't answer
            // would hold up the window, and one on an unplugged drive would lose its place. Nothing opens a
            // document because it is in this list; it is only looked up for one that is being opened.
            settings.DocumentStates.RemoveAll(d => string.IsNullOrEmpty(d?.FilePath));
            return settings;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger?.LogWarning(ex, "Could not read the settings");
            return null;
        }
    }

    private static WindowSettings Parse(string json)
    {
        var settings = JsonSerializer.Deserialize(json, ExciseJsonContext.Default.WindowSettings);
        // An explicit null is not something Save writes, and every reader counts on these being there.
        if (settings is not { Redaction: not null, DocumentStates: not null, OpenDocuments: not null, Assistant: not null })
            throw new JsonException("The settings file has null where settings belong.");

        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty(nameof(Redaction), out _))
            settings.Redaction = ReadFlatRedactionKeys(document.RootElement);
        return settings;
    }

    /// <summary>
    /// One-time, versioned migrations (Refs #1715). Version 1: the default width
    /// changed from FixedMarker (closes the gap, reflows the line) to the keep-layout
    /// engine default, but every window.json saved since 2026-09-27 holds the old
    /// default as an explicit choice. Reset it once; every other value is left alone.
    /// A FixedMarker chosen after this runs is saved at the current version and kept.
    /// Version 2 does the same for link addresses, whose default changed from cutting
    /// the redacted text out to removing the address: the rest of it can show the word.
    /// </summary>
    /// <returns>True when the settings changed and should be saved.</returns>
    private static bool MigrateToCurrent(WindowSettings settings)
    {
        if (settings.SettingsVersion >= CurrentSettingsVersion)
            return false;

        if (settings.SettingsVersion < 1 && settings.Redaction.Width == WidthPolicy.FixedMarker)
            settings.Redaction.Width = RedactionOptions.Default.Width;
        if (settings.SettingsVersion < 2 && settings.Redaction.LinkUriPolicy == CarrierScrubMode.Strip)
            settings.Redaction.LinkUriPolicy = CarrierScrubMode.RemoveWhole;
        settings.SettingsVersion = CurrentSettingsVersion;
        return true;
    }

    /// <summary>
    /// A window.json written before the redaction preferences became one nested
    /// object holds them as six top-level keys with the enum NAME as a string.
    /// Read those, so an upgrade keeps a saved Maximum profile, FixedMarker
    /// width, carrier policy or attachment choice instead of quietly loosening
    /// it. A missing or unrecognised value keeps that field's default, never a
    /// different policy. The next save writes the nested form.
    /// </summary>
    private static RedactionPreferences ReadFlatRedactionKeys(JsonElement root)
    {
        bool Flag(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
        T Name<T>(string key, T fallback) where T : struct, Enum =>
            root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            && Enum.TryParse(v.GetString(), out T parsed) ? parsed : fallback;

        var defaults = new RedactionPreferences();
        return new RedactionPreferences
        {
            WholeWord = Flag("RedactionWholeWord"),
            KeepAttachments = Flag("RedactionKeepAttachments"),
            Width = Name("RedactionWidthPolicy", defaults.Width),
            Profile = Name("RedactionProfile", defaults.Profile),
            LinkUriPolicy = Name("LinkUriCarrierPolicy", defaults.LinkUriPolicy),
            MetadataPolicy = Name("MetadataCarrierPolicy", defaults.MetadataPolicy),
        };
    }

    /// <summary>
    /// Save settings to disk. An interrupted or failed save leaves the old file (#2894).
    /// </summary>
    public void Save(ILogger? logger = null)
    {
        try
        {
            // AppPaths.ConfigDir ensures directory exists. WriteIndented comes
            // from ExciseJsonContext's [JsonSourceGenerationOptions].
            SettingsVersion = CurrentSettingsVersion;
            AtomicFileReplace.Write(SettingsPath, stream =>
                JsonSerializer.Serialize(stream, this, ExciseJsonContext.Default.WindowSettings));
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger?.LogWarning(ex, "Could not save the settings");
        }
    }

    /// <summary>
    /// Get or create document state for a file path.
    /// </summary>
    public DocumentState GetOrCreateDocumentState(string filePath)
    {
        var normalizedPath = Path.GetFullPath(filePath);
        var existing = DocumentStates.FirstOrDefault(d =>
            Path.GetFullPath(d.FilePath) == normalizedPath);

        if (existing != null)
        {
            existing.LastAccessed = DateTime.UtcNow;
            return existing;
        }

        var newState = new DocumentState
        {
            FilePath = filePath,
            ZoomLevel = 1.0,
            LastPageIndex = 0,
            LastAccessed = DateTime.UtcNow
        };
        DocumentStates.Add(newState);
        TrimToMaxDocuments();
        return newState;
    }

    /// <summary>
    /// Update document state for a file path.
    /// </summary>
    public void UpdateDocumentState(string filePath, double zoomLevel, int pageIndex)
    {
        var state = GetOrCreateDocumentState(filePath);
        state.ZoomLevel = zoomLevel;
        state.LastPageIndex = pageIndex;
        state.LastAccessed = DateTime.UtcNow;
    }

    /// <summary>
    /// Trim document states to keep only the 50 most recently accessed.
    /// </summary>
    private void TrimToMaxDocuments()
    {
        const int MaxDocuments = 50;
        if (DocumentStates.Count > MaxDocuments)
        {
            var excess = DocumentStates.Count - MaxDocuments;
            var toRemove = DocumentStates
                .OrderBy(d => d.LastAccessed)
                .Take(excess)
                .ToList();
            foreach (var item in toRemove)
            {
                DocumentStates.Remove(item);
            }
        }
    }
}
