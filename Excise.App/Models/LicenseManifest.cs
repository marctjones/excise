using System.Text.Json.Serialization;

namespace Excise.App.Models;

/// <summary>The components that ship with the app, and their license texts.</summary>
internal sealed class LicenseManifest
{
    [JsonPropertyName("packages")]
    public List<ThirdPartyPackage> Packages { get; set; } = new();

    /// <summary>The program that has the list of what ships. Android ships other libraries, so it has its own list.</summary>
    internal static System.Reflection.Assembly Source { get; set; } = typeof(LicenseManifest).Assembly;

    /// <summary>A file from Assets/licenses, embedded under the name the csproj gives it.</summary>
    internal static Stream? OpenResource(string file) =>
        Source.GetManifestResourceStream("licenses/" + file);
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
        using var stream = LicenseManifest.OpenResource(File ?? "")
            ?? throw new InvalidOperationException($"The license text {File} is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
