using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Excise.App.Services;

namespace Excise.App.ViewModels;

/// <summary>
/// ViewModel for the About window. Loads the embedded list of third-party
/// components written by <c>scripts/update-licenses.py</c> and exposes it as
/// a strongly-typed list the dialog can bind to.
/// </summary>
internal sealed class AboutWindowViewModel
{
    public string AppName { get; } = "Excise";

    /// <summary>
    /// What the user is told they are running. The BUNDLE wins where there is
    /// one: scripts/build-macos-app.sh stamps Info.plist from its --version,
    /// so CFBundleShortVersionString is the version of the thing that shipped,
    /// while the assembly attribute is whatever the build happened to set.
    /// Until 2026-09-18 nothing set it, so this read "version 1.0.0" inside a
    /// 3.10.0 app. Both are stamped now; the bundle stays first so a future
    /// build that forgets -p:Version reports the shipped number rather than a
    /// default, and the "+&lt;commit sha&gt;" suffix is trimmed because it is
    /// build provenance, not a version a user can act on.
    /// </summary>
    public string AppVersion { get; } = ResolveVersion();

    internal static string ResolveVersion(string? bundlePlistPath = null)
    {
        var fromBundle = ReadBundleShortVersion(bundlePlistPath ?? BundlePlistPath());
        if (!string.IsNullOrWhiteSpace(fromBundle))
            return fromBundle!;

        var informational = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational!.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }

        return Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";
    }

    /// <summary>
    /// &lt;app&gt;.app/Contents/Info.plist for a macOS bundle; null anywhere else.
    /// The managed binaries live in Contents/MacOS, so the plist is one level up.
    /// </summary>
    private static string? BundlePlistPath()
    {
        var dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        if (!string.Equals(Path.GetFileName(dir), "MacOS", StringComparison.Ordinal))
            return null;
        var contents = Path.GetDirectoryName(dir);
        return contents == null ? null : Path.Combine(contents, "Info.plist");
    }

    /// <summary>
    /// CFBundleShortVersionString, read with a deliberately small XML walk
    /// rather than a plist library: this runs at window construction and must
    /// never throw or block. Anything unreadable returns null and the caller
    /// falls back to the assembly attribute.
    /// </summary>
    private static string? ReadBundleShortVersion(string? plistPath)
    {
        if (plistPath == null || !File.Exists(plistPath))
            return null;
        try
        {
            var text = File.ReadAllText(plistPath);
            const string key = "<key>CFBundleShortVersionString</key>";
            var at = text.IndexOf(key, StringComparison.Ordinal);
            if (at < 0) return null;
            var open = text.IndexOf("<string>", at, StringComparison.Ordinal);
            if (open < 0) return null;
            var close = text.IndexOf("</string>", open, StringComparison.Ordinal);
            if (close < 0) return null;
            var value = text[(open + "<string>".Length)..close].Trim();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public string Tagline { get; } =
        "Cross-platform PDF editor with true content-level redaction, " +
        "AcroForm authoring, and PDF 2.0 conformance.";

    public string Copyright { get; } =
        "Copyright © 2024–2026 Marc Jones · MIT License";

    public string ProjectUrl { get; } = "https://github.com/marctjones/excise";

    public LicenseManifest Manifest { get; }

    public IReadOnlyList<ThirdPartyPackage> Packages => Manifest.Packages;

    public AboutWindowViewModel()
    {
        Manifest = LoadManifest() ?? new LicenseManifest();
    }

    private static LicenseManifest? LoadManifest()
    {
        using var stream = OpenLicenseResource("index.json");
        return stream == null ? null : JsonSerializer.Deserialize(stream, ExciseJsonContext.Default.LicenseManifest);
    }

    /// <summary>The program that has the list of what ships. Android ships other libraries, so it has its own list.</summary>
    internal static Assembly LicenseSource { get; set; } = typeof(AboutWindowViewModel).Assembly;

    /// <summary>A file from Assets/licenses, embedded under the name the csproj gives it.</summary>
    internal static Stream? OpenLicenseResource(string file) =>
        LicenseSource.GetManifestResourceStream("licenses/" + file);
}

internal sealed class LicenseManifest
{
    [JsonPropertyName("packages")]
    public List<ThirdPartyPackage> Packages { get; set; } = new();
}

/// <summary>One shipped component: a NuGet package, the .NET runtime, or data copied into excise.</summary>
internal sealed class ThirdPartyPackage
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
    [JsonPropertyName("copyright")] public string? Copyright { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("spdx")] public string? Spdx { get; set; }
    [JsonPropertyName("licenseName")] public string? LicenseName { get; set; }
    [JsonPropertyName("texts")] public List<LicenseText> Texts { get; set; } = new();
}

/// <summary>A verbatim text that travels with a component: its license, or the notices for code inside it.</summary>
internal sealed class LicenseText
{
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("file")] public string? File { get; set; }

    public string Read()
    {
        using var stream = AboutWindowViewModel.OpenLicenseResource(File ?? "")
            ?? throw new InvalidOperationException($"The license text {File} is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
