using System;

namespace Excise.App.Services.Assistant;

/// <summary>Which language model answers.</summary>
internal enum AssistantProvider
{
    /// <summary>None: Excise stays off the network.</summary>
    Off,

    /// <summary>Claude, over the internet, with the user's own API key.</summary>
    Claude,

    /// <summary>A model server the user runs, such as Ollama, LM Studio or llama.cpp's.</summary>
    LocalServer,
}

/// <summary>What <c>window.json</c> holds about the assistant. Never the API key, which is in <see cref="ISecretStore"/>.</summary>
internal sealed class AssistantSettings
{
    /// <summary>Marc's choice, 2026-12-28: Anthropic keeps nothing by default with it, and keeps 30 days with Claude Opus 5.6.</summary>
    public const string DefaultClaudeModel = "claude-sonnet-5-6";

    /// <summary>Ollama's own address.</summary>
    public const string DefaultLocalAddress = "http://localhost:11434";

    /// <summary>An <see cref="AssistantProvider"/> name. A string, so that a name from a newer Excise does not lose the other settings.</summary>
    public string Provider { get; set; } = nameof(AssistantProvider.Off);

    public string ClaudeModel { get; set; } = DefaultClaudeModel;

    public string LocalAddress { get; set; } = DefaultLocalAddress;

    /// <summary>The server's name for the model. There is no usual one.</summary>
    public string LocalModel { get; set; } = string.Empty;

    /// <summary>The <see cref="DataNotice.Key"/> the user agreed to send documents to. Another model or address asks again.</summary>
    public string AgreedTo { get; set; } = string.Empty;

    /// <summary>The provider; anything unknown is <see cref="AssistantProvider.Off"/>.</summary>
    public AssistantProvider GetProvider() =>
        Enum.TryParse<AssistantProvider>(Provider, out var provider) && Enum.IsDefined(provider) ? provider : AssistantProvider.Off;

    /// <summary>
    /// The address of a model server, or null when Excise won't send a document there: plain http is
    /// for this computer only, because others on the network could read it.
    /// </summary>
    public static Uri? ReadServerAddress(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var address)
        && (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
        && address.UserInfo.Length == 0 && address.Query.Length == 0 && address.Fragment.Length == 0
            ? address
            : null;
}
