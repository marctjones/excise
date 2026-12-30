using System.Diagnostics.CodeAnalysis;
using Excise.App.Services.Assistant;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>The Assistant pane. The job lives on <see cref="AssistantPaneViewModel"/>.</summary>
internal partial class MainWindowViewModel : IAssistantHost
{
    private ILanguageModels _languageModels;
    private ISecretStore _secretStore;

    /// <summary>The Assistant pane; XAML binds to it directly.</summary>
    public AssistantPaneViewModel Assistant { get; private set; }

    [MemberNotNull(nameof(_languageModels), nameof(_secretStore), nameof(Assistant))]
    private void ConstructAssistant(ILanguageModels? languageModels, ISecretStore? secretStore)
    {
        _languageModels = languageModels ?? new NoLanguageModels();
        _secretStore = secretStore ?? new SessionSecretStore();
        Assistant = new AssistantPaneViewModel(_logger, _documentService, _languageModels, _settingsStore, this, Lifecycle);
    }

    /// <summary>The assistant's part of Preferences, or null where there is no assistant.</summary>
    internal AssistantPreferencesViewModel? CreateAssistantPreferences() =>
        _languageModels.IsSupported ? new(_settingsStore, _languageModels, _secretStore) : null;

    bool IAssistantHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        Permissions.EnsureDocumentPermission(action, actionDescription);

    (int, int) IAssistantHost.ContentRevision => (FileState.UnsavedEditCount, _history.Revision);

    bool IAssistantHost.HasPendingRedactions => RedactionWorkflow.HasPendingRedactions;

    void IAssistantHost.ShowAssistantPreferences() => Preferences.ShowPreferences(PreferencesViewModel.AssistantSection);
}
