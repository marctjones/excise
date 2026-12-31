using System.Text.Json;
using Excise.App.Models;
using Excise.Objects.IO;
using Excise.Redaction;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>window.json: how <see cref="WindowSettings"/> is read, written and brought up to date.</summary>
internal static class WindowSettingsFile
{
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
    internal static void Update(Action<WindowSettings> mutate, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        lock (StoreLock)
        {
            if (Read(logger) is not { } settings)
                return;
            mutate(settings);
            Save(settings, logger);
        }
    }

    // Use AppPaths for cross-platform correct paths
    private static string SettingsPath => AppPaths.WindowSettingsPath;

    /// <summary>
    /// Load settings from disk, or return default settings if there are none or they cannot be read.
    /// A damaged file is set aside first.
    /// </summary>
    internal static WindowSettings Load(ILogger? logger = null)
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
                Save(settings, logger);

            // Only the text is checked, not the files (#2902): one on a network folder that doesn't answer
            // would hold up the window, and one on an unplugged drive would lose its place. Nothing opens a
            // document because it is in this list; it is only looked up for one that is being opened.
            settings.DocumentStates.RemoveAll(d => string.IsNullOrEmpty(d?.FilePath));
            return settings;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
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
        if (!document.RootElement.TryGetProperty(nameof(WindowSettings.Redaction), out _))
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
        if (settings.SettingsVersion >= WindowSettings.CurrentSettingsVersion)
            return false;

        if (settings.SettingsVersion < 1 && settings.Redaction.Width == WidthPolicy.FixedMarker)
            settings.Redaction.Width = RedactionOptions.Default.Width;
        if (settings.SettingsVersion < 2 && settings.Redaction.LinkUriPolicy == CarrierScrubMode.Strip)
            settings.Redaction.LinkUriPolicy = CarrierScrubMode.RemoveWhole;
        settings.SettingsVersion = WindowSettings.CurrentSettingsVersion;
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
        };
    }

    /// <summary>
    /// Save settings to disk. An interrupted or failed save leaves the old file (#2894).
    /// </summary>
    internal static void Save(WindowSettings settings, ILogger? logger = null)
    {
        try
        {
            // AppPaths.ConfigDir ensures directory exists. WriteIndented comes
            // from ExciseJsonContext's [JsonSourceGenerationOptions].
            settings.SettingsVersion = WindowSettings.CurrentSettingsVersion;
            AtomicFileReplace.Write(SettingsPath, stream =>
                JsonSerializer.Serialize(stream, settings, ExciseJsonContext.Default.WindowSettings));
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger?.LogWarning(ex, "Could not save the settings");
        }
    }
}
