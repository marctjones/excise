using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Assistant;
using Excise.App.Services.Host;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The Assistant section of Preferences: which model answers, and how to reach it. The key goes straight to
/// the system's password store and never into the settings. Only Check Connection goes online.
/// </summary>
internal sealed class AssistantPreferencesViewModel : ViewModelBase
{
    private const string KeyPage = "https://platform.claude.com/settings/keys";
    private const string CreditPage = "https://support.claude.com/en/articles/17154008-monthly-api-credits-for-max-and-team-plans";

    private readonly ISettingsStore _settingsStore;
    private readonly ILanguageModels _models;
    private readonly ISecretStore _secrets;
    private readonly AssistantSettings _settings;
    private CancellationTokenSource? _work;

    public AssistantPreferencesViewModel(ISettingsStore settingsStore, ILanguageModels models, ISecretStore secrets)
    {
        _settingsStore = settingsStore;
        _models = models;
        _secrets = secrets;
        _settings = settingsStore.Load().Assistant;
        ListChosenModel();

        SaveKeyCommand = ReactiveCommand.CreateFromTask(SaveKeyAsync);
        RemoveKeyCommand = ReactiveCommand.CreateFromTask(RemoveKeyAsync);
        CheckCommand = ReactiveCommand.CreateFromTask(CheckAsync);
        ShowKeyPageCommand = ReactiveCommand.CreateFromTask(() => UrlOpener.OpenAsync(KeyPage));
        ShowCreditPageCommand = ReactiveCommand.CreateFromTask(() => UrlOpener.OpenAsync(CreditPage));
        ShowDetailsCommand = ReactiveCommand.CreateFromTask(() => UrlOpener.OpenAsync(Notice?.Details));
        _ = LookForKeyAsync();
    }

    public ReactiveCommand<Unit, Unit> SaveKeyCommand { get; }

    public ReactiveCommand<Unit, Unit> RemoveKeyCommand { get; }

    /// <summary>Ask the provider for its models, which shows that it answers. Sends no document.</summary>
    public ReactiveCommand<Unit, Unit> CheckCommand { get; }

    public ReactiveCommand<Unit, bool> ShowKeyPageCommand { get; }

    public ReactiveCommand<Unit, bool> ShowCreditPageCommand { get; }

    public ReactiveCommand<Unit, bool> ShowDetailsCommand { get; }

    /// <summary>A setting that <see cref="Save"/> writes has changed.</summary>
    internal event EventHandler? SettingsChanged;

    // ── The provider ──────────────────────────────────────────────────

    public AssistantProvider[] ProviderOptions { get; } =
        [AssistantProvider.Off, AssistantProvider.Claude, AssistantProvider.LocalServer];

    public AssistantProvider SelectedProvider
    {
        get => _settings.GetProvider();
        set
        {
            if (value == SelectedProvider)
                return;
            Stop();
            _settings.Provider = value.ToString();
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsClaude));
            this.RaisePropertyChanged(nameof(IsServer));
            this.RaisePropertyChanged(nameof(IsOn));
            this.RaisePropertyChanged(nameof(CanCheck));
            Status = null;
            ListChosenModel();
            _ = LookForKeyAsync();
            RaiseChanged();
        }
    }

    public bool IsOn => SelectedProvider != AssistantProvider.Off;

    public bool IsClaude => SelectedProvider == AssistantProvider.Claude;

    public bool IsServer => SelectedProvider == AssistantProvider.LocalServer;

    // ── Claude's key ──────────────────────────────────────────────────

    private string _key = string.Empty;

    /// <summary>What is typed. Emptied once saved: a saved key is never shown again.</summary>
    public string Key
    {
        get => _key;
        set
        {
            this.RaiseAndSetIfChanged(ref _key, value ?? string.Empty);
            this.RaisePropertyChanged(nameof(CanSaveKey));
        }
    }

    public bool CanSaveKey => !string.IsNullOrWhiteSpace(Key);

    private bool _hasKey;

    public bool HasKey
    {
        get => _hasKey;
        private set
        {
            this.RaiseAndSetIfChanged(ref _hasKey, value);
            this.RaisePropertyChanged(nameof(KeyHint));
            this.RaisePropertyChanged(nameof(CanCheck));
        }
    }

    private string? _keyError;

    /// <summary>What the password store refused, or null.</summary>
    public string? KeyError
    {
        get => _keyError;
        private set => this.RaiseAndSetIfChanged(ref _keyError, value);
    }

    public string KeyHint =>
        HasKey ? _secrets.PlaceName is { } saved ? $"A key is saved in {saved}." : "A key is set until Excise closes."
        : _secrets.PlaceName is { } place ? $"Saved in {place}, not in Excise's settings."
        : "Kept until Excise closes, because this system has no password store.";

    private async Task LookForKeyAsync()
    {
        if (IsClaude)
            await UseStoreAsync(async cancel => HasKey = await _secrets.ReadAsync(cancel) != null);
    }

    internal Task SaveKeyAsync() => !CanSaveKey ? Task.CompletedTask : UseStoreAsync(async cancel =>
    {
        await _secrets.SaveAsync(Key.Trim(), cancel);
        Key = string.Empty;
        HasKey = true;
        Status = null;
    });

    internal Task RemoveKeyAsync() => UseStoreAsync(async cancel =>
    {
        await _secrets.DeleteAsync(cancel);
        HasKey = false;
        Status = null;
    });

    private async Task UseStoreAsync(Func<CancellationToken, Task> use)
    {
        KeyError = null;
        try
        {
            await use(CancellationToken.None);
        }
        catch (IOException ex)
        {
            KeyError = ex.Message;
        }
    }

    // ── A model server ────────────────────────────────────────────────

    public string ServerAddress
    {
        get => _settings.LocalAddress;
        set
        {
            value = value?.Trim() ?? string.Empty;
            if (value == _settings.LocalAddress)
                return;
            Stop();
            _settings.LocalAddress = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(HasBadAddress));
            this.RaisePropertyChanged(nameof(CanCheck));
            Status = null;
            RaiseChanged();
        }
    }

    public bool HasBadAddress => AssistantSettings.ReadServerAddress(ServerAddress) == null;

    // ── The model ─────────────────────────────────────────────────────

    /// <summary>The chosen model, and after a check every one the provider has.</summary>
    public ObservableCollection<LanguageModelInfo> Models { get; } = [];

    /// <summary>Null when a server's model has not been chosen yet.</summary>
    public LanguageModelInfo? SelectedModel
    {
        get => Models.FirstOrDefault(model => model.Id == ModelId);
        set
        {
            // The list clears the choice while it is filled again.
            if (value == null || value.Id == ModelId)
                return;
            ModelId = value.Id;
            this.RaisePropertyChanged();
            RaiseChanged();
        }
    }

    private string ModelId
    {
        get => IsClaude ? _settings.ClaudeModel : _settings.LocalModel;
        set
        {
            if (IsClaude)
                _settings.ClaudeModel = value;
            else
                _settings.LocalModel = value;
        }
    }

    /// <summary>Where questions go with this choice and what is kept there, or null when it is incomplete.</summary>
    public DataNotice? Notice => DataNotice.For(_settings);

    private void ListChosenModel() => List(ModelId.Length == 0 ? []
        : [new LanguageModelInfo(ModelId, IsClaude ? DataNotice.ClaudeModelName(ModelId) : ModelId)]);

    private void List(IEnumerable<LanguageModelInfo> models)
    {
        Models.Clear();
        foreach (var model in models)
            Models.Add(model);
        this.RaisePropertyChanged(nameof(SelectedModel));
    }

    // ── Checking ──────────────────────────────────────────────────────

    private string? _status;

    /// <summary>What the last check found, or null.</summary>
    public string? Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    private bool _isChecking;

    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isChecking, value);
            this.RaisePropertyChanged(nameof(CanCheck));
        }
    }

    public bool CanCheck => !IsChecking && (IsClaude ? HasKey : IsServer && !HasBadAddress);

    internal async Task CheckAsync()
    {
        if (!CanCheck)
            return;
        using var work = new CancellationTokenSource();
        _work = work;
        IsChecking = true;
        Status = "Checking…";
        try
        {
            using var model = await Task.Run(() => _models.CreateAsync(_settings, work.Token), work.Token);
            var found = await model.ListModelsAsync(work.Token);
            work.Token.ThrowIfCancellationRequested();
            // A choice the provider does not list stays: a server may load it under another name.
            var chosen = Models.FirstOrDefault(m => m.Id == ModelId);
            var isMissing = chosen != null && found.All(m => m.Id != chosen.Id);
            List(isMissing ? [chosen!, .. found] : found);
            Status = found.Count == 0 ? "Connected, but the server has no models yet."
                : isMissing ? $"Connected. {chosen!.Name} is not in the list, so choose another model."
                : string.Create(CultureInfo.CurrentCulture, $"Connected. Models to choose from: {found.Count}.");
            if (chosen == null && found.Count == 1)
                SelectedModel = found[0];
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            // Whatever stopped it has set the state.
        }
        catch (Exception ex) when (ex is LanguageModelException or IOException)
        {
            Status = ex.Message;
        }
        finally
        {
            if (_work == work)
            {
                _work = null;
                IsChecking = false;
            }
        }
    }

    /// <summary>Stop a check: the window closes, or what it checks has changed.</summary>
    internal void Stop()
    {
        if (_work == null)
            return;
        _work.Cancel();
        _work = null;
        IsChecking = false;
    }

    // ── Saving ────────────────────────────────────────────────────────

    /// <summary>Turn the assistant off and forget the choices. The key stays until it is removed.</summary>
    internal void Reset()
    {
        var standard = new AssistantSettings();
        _settings.ClaudeModel = standard.ClaudeModel;
        _settings.LocalModel = standard.LocalModel;
        ServerAddress = standard.LocalAddress;
        SelectedProvider = AssistantProvider.Off;
        ListChosenModel();
        RaiseChanged();
    }

    internal void Save() => _settingsStore.Update(settings =>
    {
        settings.Assistant.Provider = _settings.Provider;
        settings.Assistant.ClaudeModel = _settings.ClaudeModel;
        settings.Assistant.LocalAddress = _settings.LocalAddress;
        settings.Assistant.LocalModel = _settings.LocalModel;
    });

    private void RaiseChanged()
    {
        this.RaisePropertyChanged(nameof(Notice));
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }
}
