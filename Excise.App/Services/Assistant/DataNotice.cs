using System;
using System.Globalization;
using System.Linq;

namespace Excise.App.Services.Assistant;

/// <summary>
/// Where a question and the document's text go, and what is kept there: shown before the first question
/// and beside the choice of model.
/// </summary>
/// <param name="Key">Stands for this address and model. The user's agreement is to this and to nothing else.</param>
/// <param name="Destination">The model and who runs it, in a few words.</param>
/// <param name="Where">What is sent, and where.</param>
/// <param name="Keeping">What the provider says about keeping it, or what Excise can't know.</param>
/// <param name="Details">The provider's own page, or null.</param>
internal sealed record DataNotice(string Key, string Destination, string Where, string Keeping, string? Details)
{
    /// <summary>Anthropic's page about what the API keeps. The wording below follows it as of 28 December 2026.</summary>
    internal const string AnthropicRetentionPage = "https://platform.claude.com/docs/en/manage-claude/api-and-data-retention";

    private static string AnthropicAlways =>
        " " + Strings.AnythingItsSafetyChecksFlagCan;

    /// <summary>The models Anthropic keeps everything for, for 30 days.</summary>
    private static readonly string[] KeptModels = ["claude-opus-5-6", "claude-fable-5", "claude-mythos-5"];

    /// <summary>The models that were out when the page was read, and are not on its list of kept ones.</summary>
    private static readonly string[] OtherModels =
    [
        "claude-opus-5-5", "claude-opus-5", "claude-opus-4", "claude-sonnet-5-6", "claude-sonnet-5-5",
        "claude-sonnet-5", "claude-sonnet-4", "claude-haiku-5-5", "claude-haiku-4",
    ];

    /// <summary>Null when the settings name no model to send anything to.</summary>
    public static DataNotice? For(AssistantSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.GetProvider() switch
        {
            AssistantProvider.Claude when !string.IsNullOrWhiteSpace(settings.ClaudeModel) => ForClaude(settings.ClaudeModel),
            AssistantProvider.LocalServer when !string.IsNullOrWhiteSpace(settings.LocalModel)
                && AssistantSettings.ReadServerAddress(settings.LocalAddress) is { } address => ForServer(address, settings.LocalModel),
            _ => null,
        };
    }

    private static DataNotice ForClaude(string model) => new(
        $"Claude {model}",
        UiText.Format(Strings.RunByAnthropic, ClaudeModelName(model)),
        Strings.YourQuestionsAndTheTextOf,
        KeepingByAnthropic(model),
        AnthropicRetentionPage);

    private static string KeepingByAnthropic(string model) =>
        IsOneOf(KeptModels, model)
            ? UiText.Format(Strings.AnthropicSaysThatItKeepsQuestions, AnthropicAlways)
        : IsOneOf(OtherModels, model)
            ? UiText.Format(Strings.AnthropicSaysThatItDoesNot, AnthropicAlways)
        : UiText.Format(Strings.AnthropicKeepsQuestionsDocumentTextAnd, AnthropicAlways);

    private static DataNotice ForServer(Uri address, string model)
    {
        var key = $"{address.AbsoluteUri} {model}";
        // Ollama passes the models it names this way on to its own servers.
        if (address.IsLoopback && model.EndsWith("cloud", StringComparison.OrdinalIgnoreCase))
            return new(key, UiText.Format(Strings.NotOnThisComputer, model),
                Strings.YourQuestionsAndTheTextOfTheWhole,
                Strings.ExciseCantTellWhatIsKept, null);
        return address.IsLoopback
            ? new(key, UiText.Format(Strings.OnThisComputer, model),
                UiText.Format(Strings.YourQuestionsAndTheTextOfTheWholeDocumentGoTo, address.Authority),
                Strings.TheServerIsASeparateProgram, null)
            : new(key, UiText.Format(Strings.At, model, address.Host),
                UiText.Format(Strings.YourQuestionsAndTheTextOfTheWholeDocumentGoOver, address.Authority),
                Strings.ExciseCantTellWhatIsKeptThereAsk, null);
    }

    /// <summary>A model's own name, or one with a date after it: claude-opus-5 is not claude-opus-5-6.</summary>
    private static bool IsOneOf(string[] names, string model) => names.Any(name =>
        model == name || (model.StartsWith(name + "-", StringComparison.Ordinal)
            && (IsDate(model[(name.Length + 1)..]) || IsFamily(name))));

    /// <summary>Names in the lists that stand for every version after them.</summary>
    private static bool IsFamily(string name) =>
        name is "claude-fable-5" or "claude-mythos-5" or "claude-opus-4" or "claude-sonnet-4" or "claude-haiku-4";

    private static bool IsDate(string text) => text.Length == 8 && text.All(char.IsAsciiDigit);

    /// <summary>claude-opus-5-6 as Claude Opus 5.6.</summary>
    internal static string ClaudeModelName(string model)
    {
        var parts = model.Split('-', StringSplitOptions.RemoveEmptyEntries).Where(part => !IsDate(part)).ToArray();
        var words = parts.Where(part => !char.IsAsciiDigit(part[0])).Select(CultureInfo.InvariantCulture.TextInfo.ToTitleCase);
        return $"{string.Join(' ', words)} {string.Join('.', parts.Where(part => char.IsAsciiDigit(part[0])))}".TrimEnd();
    }
}
