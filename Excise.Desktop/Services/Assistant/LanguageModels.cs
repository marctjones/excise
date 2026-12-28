using System;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services.Assistant;

/// <summary>Claude, and the model servers that take the same requests as Claude.</summary>
/// <remarks>A model run inside Excise would be another <see cref="ILanguageModel"/> and another case here.</remarks>
internal sealed class LanguageModels(ISecretStore secrets) : ILanguageModels
{
    public bool IsSupported => true;

    public async Task<ILanguageModel> CreateAsync(AssistantSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        switch (settings.GetProvider())
        {
            case AssistantProvider.Claude:
                var key = await secrets.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(key))
                    throw NotSetUp("Add your Claude API key in Preferences first.");
                return MessagesApiModel.ForClaude(key.Trim(), settings.ClaudeModel);

            case AssistantProvider.LocalServer:
                // The Claude key is not read here, so it can't reach another server.
                if (AssistantSettings.ReadServerAddress(settings.LocalAddress) is not { } address)
                    throw NotSetUp("The model server's address must start with https://, or with http:// for this computer.");
                return MessagesApiModel.ForServer(address, settings.LocalModel);

            default:
                throw NotSetUp("Choose an assistant in Preferences first.");
        }
    }

    private static LanguageModelException NotSetUp(string message) => new(LanguageModelProblem.NotSetUp, message);
}
