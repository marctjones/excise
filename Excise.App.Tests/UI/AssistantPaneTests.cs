using System.Runtime.CompilerServices;
using Avalonia.Controls;
using AwesomeAssertions;
using Excise.App.Services.Assistant;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;
using Excise.App.Models;

namespace Excise.App.Tests.UI;

/// <summary>The Assistant pane and its settings, with a stand-in for the model. Nothing goes online.</summary>
[Collection("AvaloniaTests")]
public sealed class AssistantPaneTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("excise-assistant-").FullName;
    private readonly InMemorySettingsStore _settings = new();
    private readonly SessionSecretStore _secrets = new();
    private readonly StandInModels _models = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<MainWindowViewModel> OpenAsync(AssistantProvider provider = AssistantProvider.Claude)
    {
        _settings.Update(s =>
        {
            s.Assistant.Provider = provider.ToString();
            s.Assistant.LocalModel = "qwen3:8b";
        });
        var vm = MainWindowViewModelTestFactory.Create(settingsStore: _settings, languageModels: _models, secretStore: _secrets);
        await vm.LoadDocumentAsync(Pdf("three.pdf"));
        vm.Sidebar.IsAssistantSidebarVisible = true;
        return vm;
    }

    private string Pdf(string name)
    {
        var path = Path.Combine(_dir, name);
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        return path;
    }

    [FixedAvaloniaFact]
    public async Task NothingIsSent_UntilTheUserHasSeenWhereItGoes_AndThenItIsNotAskedAgain()
    {
        var vm = await OpenAsync();
        vm.Assistant.Question = "When is rent due?";

        await vm.Assistant.AskAsync(vm.Assistant.Question);
        vm.Assistant.IsAskingToSend.Should().BeTrue();
        vm.Assistant.Notice!.Destination.Should().Contain("Claude Sonnet 5.6");
        vm.Assistant.Notice.Keeping.Should().Contain("does not keep").And.NotContain("30 days");
        _models.Asked.Should().BeEmpty();

        await vm.Assistant.AgreeAsync();
        await vm.Assistant.AskAsync("And in March?");

        _models.Asked.Should().HaveCount(2);
        _models.Asked[0].Document.Should().Contain("[Page 1]").And.Contain("[Page 3]");
        _models.Asked[1].Turns.Select(t => t.Text).Should().Equal("When is rent due?", "On the first.", "And in March?");
        vm.Assistant.Messages.Select(m => m.Text).Should().Equal("When is rent due?", "On the first.", "And in March?", "On the first.");
        vm.Assistant.Question.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task AnotherModel_AsksAgain()
    {
        var vm = await OpenAsync();
        await vm.Assistant.AskAsync("One?");
        await vm.Assistant.AgreeAsync();

        _settings.Update(s => s.Assistant.ClaudeModel = "claude-opus-5-6");
        await vm.Assistant.AskAsync("Two?");

        vm.Assistant.IsAskingToSend.Should().BeTrue();
        vm.Assistant.Notice!.Keeping.Should().Contain("30 days");
        _models.Asked.Should().ContainSingle();
    }

    [FixedAvaloniaFact]
    public async Task ASettingChangedBehindTheNotice_IsShownBeforeAnythingIsSent()
    {
        var vm = await OpenAsync(AssistantProvider.LocalServer);
        await vm.Assistant.AskAsync("One?");
        _settings.Update(s => s.Assistant.Provider = nameof(AssistantProvider.Claude));

        await vm.Assistant.AgreeAsync();

        _models.Asked.Should().BeEmpty();
        vm.Assistant.IsAskingToSend.Should().BeTrue();
        vm.Assistant.Notice!.Destination.Should().Contain("Anthropic");
    }

    [FixedAvaloniaFact]
    public async Task TextMarkedForRedaction_AsksEveryTime()
    {
        var vm = await OpenAsync();
        await vm.Assistant.AskAsync("One?");
        await vm.Assistant.AgreeAsync();
        ((IHiddenContentHost)vm).MarkForRedaction(
            [(Excise.Core.Document.PdfPageRect.ViewerDips(1, 20, 20, 100, 20, 120), "Page 1")]);

        await vm.Assistant.AskAsync("Two?");

        vm.Assistant.SendsMarkedText.Should().BeTrue();
        _models.Asked.Should().ContainSingle();
    }

    [FixedAvaloniaFact]
    public async Task AFailure_SaysWhy_AndGivesTheQuestionBack()
    {
        var vm = await OpenAsync();
        _models.Failure = new LanguageModelException(LanguageModelProblem.Busy, "Claude is busy.");
        vm.Assistant.Question = "When?";
        await vm.Assistant.AskAsync("When?");
        await vm.Assistant.AgreeAsync();

        vm.Assistant.Messages[^1].Error.Should().Be("Claude is busy.");
        vm.Assistant.Question.Should().Be("When?");
        vm.Assistant.IsBusy.Should().BeFalse();

        _models.Failure = null;
        await vm.Assistant.AskAsync("When?");
        _models.Asked[^1].Turns.Should().ContainSingle("a question without an answer is not part of the conversation");
    }

    [FixedAvaloniaFact]
    public async Task ADeclinedAnswer_IsNotShown_AndACutDocumentIsReported()
    {
        var vm = await OpenAsync();
        _models.End = new ReplyEnd(ReplyEnding.Declined, 100, 1);
        await vm.Assistant.AskAsync("One?");
        await vm.Assistant.AgreeAsync();
        vm.Assistant.Messages[^1].HasText.Should().BeFalse();
        vm.Assistant.Messages[^1].Error.Should().Contain("declined");

        _models.End = new ReplyEnd(ReplyEnding.CutShort, 1, 1);
        await vm.Assistant.AskAsync("Two?");
        vm.Assistant.Messages[^1].Note.Should().Contain("stops early").And.Contain("only part of the document");
    }

    [FixedAvaloniaFact]
    public async Task ClosingTheDocument_StopsTheAnswer_AndForgetsTheConversation()
    {
        var vm = await OpenAsync();
        _models.Hold = new TaskCompletionSource();
        await vm.Assistant.AskAsync("One?");
        var asking = vm.Assistant.AgreeAsync();
        vm.Assistant.IsBusy.Should().BeTrue();

        await vm.LoadDocumentAsync(Pdf("other.pdf"));
        await asking;

        vm.Assistant.Messages.Should().BeEmpty();
        vm.Assistant.IsBusy.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task Off_OffersToSetItUp_AndSendsNothing()
    {
        var vm = await OpenAsync(AssistantProvider.Off);

        await vm.Assistant.AskAsync("One?");

        vm.Assistant.IsSetUp.Should().BeFalse();
        vm.Assistant.IsAskingToSend.Should().BeFalse();
        _models.Asked.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task Preferences_KeepTheKeyOutOfTheSettings_AndListTheModels()
    {
        var preferences = new AssistantPreferencesViewModel(_settings, _models, _secrets) { SelectedProvider = AssistantProvider.Claude };
        preferences.CanCheck.Should().BeFalse("there is no key");
        preferences.Key = " sk-ant-secret ";
        await preferences.SaveKeyAsync();
        (await _secrets.ReadAsync(default)).Should().Be("sk-ant-secret");
        preferences.Key.Should().BeEmpty();

        await preferences.CheckAsync();
        preferences.Models.Select(m => m.Id).Should().Equal("claude-opus-5-6", "claude-sonnet-5-6");
        preferences.SelectedModel!.Id.Should().Be("claude-sonnet-5-6");
        preferences.Notice!.Keeping.Should().Contain("does not keep");
        preferences.SelectedModel = preferences.Models[0];
        preferences.Notice!.Keeping.Should().Contain("30 days");
        preferences.Save();

        var saved = _settings.Load();
        saved.Assistant.ClaudeModel.Should().Be("claude-opus-5-6");
        System.Text.Json.JsonSerializer.Serialize(saved.Assistant).Should().NotContain("sk-ant");
    }

    [FixedAvaloniaFact]
    public async Task ThePreferencesWindow_OpensAtTheAssistant_AndSavesOnClose()
    {
        var preferences = new PreferencesViewModel
        {
            Assistant = new AssistantPreferencesViewModel(_settings, _models, _secrets),
            StartSection = PreferencesViewModel.AssistantSection,
        };
        var window = new PreferencesWindow { DataContext = preferences };
        window.Show();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        window.FindControl<ScrollViewer>("SettingsScroller")!.Offset.Y.Should().BePositive();
        window.FindControl<ComboBox>("AssistantProviderComboBox")!.SelectedItem = AssistantProvider.LocalServer;
        window.FindControl<TextBox>("AssistantAddressBox")!.Text = "http://localhost:1234";
        window.Close();

        _settings.Load().Assistant.GetProvider().Should().Be(AssistantProvider.LocalServer);
        _settings.Load().Assistant.LocalAddress.Should().Be("http://localhost:1234");
    }

    [Theory]
    [InlineData("claude-opus-5-6", "says that it keeps")]
    [InlineData("claude-fable-5-2", "says that it keeps")]
    [InlineData("claude-sonnet-5-6", "does not keep")]
    [InlineData("claude-opus-5-5", "does not keep")]
    [InlineData("claude-opus-5", "does not keep")]
    [InlineData("claude-haiku-4-5-20251001", "does not keep")]
    [InlineData("claude-opus-5-7", "with some models")]
    [InlineData("claude-opus-6", "with some models")]
    public void TheNotice_SaysWhatAnthropicKeeps_AndDoesNotGuessForANewModel(string model, string expected)
    {
        var notice = DataNotice.For(new AssistantSettings { Provider = "Claude", ClaudeModel = model })!;
        notice.Keeping.Should().Contain(expected);
        notice.Details.Should().Be(DataNotice.AnthropicRetentionPage);
    }

    [Theory]
    [InlineData("http://localhost:11434", "qwen3:8b", "on this computer")]
    [InlineData("http://localhost:11434", "gpt-oss:120b-cloud", "not on this computer")]
    [InlineData("https://models.example.org", "qwen3:8b", "at models.example.org")]
    public void TheNotice_SaysWhereAServerIs(string address, string model, string expected) =>
        DataNotice.For(new AssistantSettings { Provider = "LocalServer", LocalAddress = address, LocalModel = model })!
            .Destination.Should().Be($"{model}, {expected}");

    [Fact]
    public void AModelsName_IsReadFromItsId() =>
        DataNotice.ClaudeModelName("claude-haiku-4-5-20251001").Should().Be("Claude Haiku 4.5");
}

/// <summary>A model that gives one answer to everything.</summary>
internal sealed class StandInModels : ILanguageModels, ILanguageModel
{
    public List<ModelQuestion> Asked { get; } = [];

    public LanguageModelException? Failure { get; set; }

    public string Reply { get; set; } = "On the first.";

    public ReplyEnd End { get; set; } = new(ReplyEnding.Finished, 100_000, 5);

    /// <summary>When set, the answer waits for it.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public bool IsSupported => true;

    public bool IsOnThisComputer => false;

    public Task<ILanguageModel> CreateAsync(AssistantSettings settings, CancellationToken cancellationToken) =>
        Failure is { } failure ? Task.FromException<ILanguageModel>(failure) : Task.FromResult<ILanguageModel>(this);

    public Task<IReadOnlyList<LanguageModelInfo>> ListModelsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LanguageModelInfo>>(
            [new("claude-opus-5-6", "Claude Opus 5.6"), new("claude-sonnet-5-6", "Claude Sonnet 5.6")]);

    public async IAsyncEnumerable<ReplyPart> AskAsync(
        ModelQuestion question, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Asked.Add(question);
        if (Hold != null)
            await Hold.Task.WaitAsync(cancellationToken);
        yield return new ReplyText(Reply);
        yield return End;
    }

    public void Dispose()
    {
    }
}
