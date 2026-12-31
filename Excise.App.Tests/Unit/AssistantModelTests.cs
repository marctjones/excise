using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services.Assistant;
using Excise.App.Services;

namespace Excise.App.Tests.Unit;

/// <summary>The assistant's connection, against a server in this process. Nothing goes to Claude.</summary>
public sealed class AssistantModelTests : IDisposable
{
    private const string Key = "sk-ant-test-key";

    private static readonly string[] Variables = ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL"];

    private readonly StandInServer _server = new();
    private readonly string?[] _before = Array.ConvertAll(Variables, Environment.GetEnvironmentVariable);

    public void Dispose()
    {
        for (var i = 0; i < Variables.Length; i++)
            Environment.SetEnvironmentVariable(Variables[i], _before[i]);
        _server.Dispose();
    }

    private static readonly ModelQuestion Question = new(
        "Answer from the document.", "Rent is due on the first.",
        [new(true, "When is rent due?"), new(false, "On the first."), new(true, "Of what?")]);

    private MessagesApiModel Claude() => MessagesApiModel.ForClaude(Key, AssistantSettings.DefaultClaudeModel, _server.Address);

    private MessagesApiModel Local() => MessagesApiModel.ForServer(_server.Address, "qwen3:8b");

    private static async Task<List<ReplyPart>> Ask(ILanguageModel model, CancellationToken cancellationToken = default)
    {
        var parts = new List<ReplyPart>();
        await foreach (var part in model.AskAsync(Question, cancellationToken))
            parts.Add(part);
        return parts;
    }

    [Fact]
    public async Task AReply_ArrivesInParts_WithWhatItUsed()
    {
        _server.Reply = StandInServer.Stream(["Of the ", "month."], "end_turn");
        using var model = Claude();

        (await Ask(model)).Should().Equal(
            new ReplyText("Of the "), new ReplyText("month."), new ReplyEnd(ReplyEnding.Finished, 120, 7));
    }

    [Fact]
    public async Task Claude_GetsTheKey_TheDocumentOnce_AndNothingAboutTheComputer()
    {
        _server.Reply = StandInServer.Stream(["Yes."], "end_turn");
        using var model = Claude();
        await Ask(model);

        _server.LastPath.Should().Be("/v1/messages");
        _server.LastHeaders.Values.Count(v => v.Contains(Key)).Should().Be(1);
        _server.LastHeaders.Keys.Should().NotContain(k => k.StartsWith("x-", StringComparison.OrdinalIgnoreCase) && k != "x-api-key");

        using var body = JsonDocument.Parse(_server.LastBody);
        var root = body.RootElement;
        root.GetProperty("model").GetString().Should().Be("claude-sonnet-5-6");
        root.GetProperty("stream").GetBoolean().Should().BeTrue();
        root.GetProperty("system").GetString().Should().Be(Question.Instructions);
        root.GetProperty("fallbacks").GetString().Should().Be("default");
        var messages = root.GetProperty("messages");
        messages.EnumerateArray().Select(m => m.GetProperty("role").GetString()).Should().Equal("user", "assistant", "user");
        var first = messages[0].GetProperty("content");
        first[0].GetProperty("text").GetString().Should().Be("<document>\nRent is due on the first.\n</document>");
        first[0].GetProperty("cache_control").GetProperty("type").GetString().Should().Be("ephemeral");
        first[1].GetProperty("text").GetString().Should().Be("When is rent due?");
        messages[2].GetProperty("content").GetArrayLength().Should().Be(1);
    }

    [Theory]
    [InlineData("ANTHROPIC_API_KEY")]
    [InlineData("ANTHROPIC_AUTH_TOKEN")]
    public async Task ALocalServer_GetsAPlainRequest_AndNoKey(string variable)
    {
        // Another program's settings: they must neither reach the server nor redirect the document.
        Environment.SetEnvironmentVariable(variable, "from-environment");
        Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", "http://127.0.0.1:9");
        _server.Reply = StandInServer.Stream(["Yes."], "end_turn");
        using var model = Local();
        await Ask(model);

        model.IsOnThisComputer.Should().BeTrue();
        _server.LastHeaders.Values.Should().NotContain(v => v.Contains("from-environment"));
        _server.LastHeaders.Keys.Should().NotContain(["Authorization", "x-api-key", "anthropic-beta"]);
        using var body = JsonDocument.Parse(_server.LastBody);
        body.RootElement.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("model", "max_tokens", "system", "messages", "stream");
        _server.LastBody.Should().NotContain("cache_control");
    }

    [Fact]
    public async Task Claude_IgnoresTheEnvironment()
    {
        Environment.SetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN", "from-environment");
        Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", "http://127.0.0.1:9");
        _server.Reply = StandInServer.Stream(["Yes."], "end_turn");
        using var model = Claude();
        await Ask(model);

        _server.LastHeaders.Values.Should().NotContain(v => v.Contains("from-environment"));
    }

    [Theory]
    [InlineData("max_tokens", ReplyEnding.CutShort)]
    [InlineData("model_context_window_exceeded", ReplyEnding.CutShort)]
    [InlineData("refusal", ReplyEnding.Declined)]
    [InlineData("stop_sequence", ReplyEnding.Finished)]
    public async Task HowAReplyEnded_IsReported(string reason, object ending)
    {
        _server.Reply = StandInServer.Stream(["Part"], reason);
        using var model = Claude();
        (await Ask(model)).Last().Should().BeOfType<ReplyEnd>().Which.Ending.Should().Be((ReplyEnding)ending);
    }

    [Fact]
    public async Task AReplyThatStopsHalfway_IsAFailure()
    {
        _server.Reply = StandInServer.Stream(["Part"], null);
        using var model = Claude();
        (await FluentActions.Awaiting(() => Ask(model)).Should().ThrowAsync<LanguageModelException>())
            .Which.Problem.Should().Be(LanguageModelProblem.Unreachable);
    }

    [Theory]
    [InlineData(400, "invalid_request_error", LanguageModelProblem.Other)]
    [InlineData(401, "authentication_error", LanguageModelProblem.KeyRefused)]
    [InlineData(402, "billing_error", LanguageModelProblem.NoCredit)]
    [InlineData(404, "not_found_error", LanguageModelProblem.ModelNotFound)]
    [InlineData(413, "request_too_large", LanguageModelProblem.TooLong)]
    [InlineData(429, "rate_limit_error", LanguageModelProblem.Busy)]
    [InlineData(529, "overloaded_error", LanguageModelProblem.Busy)]
    [InlineData(302, "none", LanguageModelProblem.Other)]
    public async Task ARefusedRequest_IsExplained(int status, string type, object problem)
    {
        _server.Status = status;
        _server.Reply = $$$"""{"type":"error","error":{"type":"{{{type}}}","message":"The reason."}}""";
        using var model = Claude();

        var failure = (await FluentActions.Awaiting(() => Ask(model)).Should().ThrowAsync<LanguageModelException>()).Which;
        failure.Problem.Should().Be((LanguageModelProblem)problem);
        failure.Message.Should().NotContain(Key).And.NotContain("Rent");
        _server.Requests.Should().Be(status is 429 or 529 ? 3 : 1);
        if (status == 400)
            failure.Message.Should().Contain("The reason.");
    }

    [Fact]
    public async Task ARedirect_IsNotFollowed()
    {
        using var elsewhere = new StandInServer();
        _server.Status = 307;
        _server.Location = elsewhere.Address.AbsoluteUri;
        using var model = Claude();

        await FluentActions.Awaiting(() => Ask(model)).Should().ThrowAsync<LanguageModelException>();
        elsewhere.Requests.Should().Be(0);
    }

    [Fact]
    public async Task AnErrorInsideTheReply_IsExplained()
    {
        _server.Reply = StandInServer.Stream(["Part"], null)
            + "event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}\n\n";
        using var model = Claude();
        (await FluentActions.Awaiting(() => Ask(model)).Should().ThrowAsync<LanguageModelException>())
            .Which.Problem.Should().Be(LanguageModelProblem.Busy);
    }

    [Fact]
    public async Task AnAnswerThatIsNotJson_IsExplained()
    {
        _server.Reply = "data: <html>\n\n";
        using var model = Local();
        (await FluentActions.Awaiting(() => Ask(model)).Should().ThrowAsync<LanguageModelException>())
            .Which.Message.Should().Contain("can't read");
    }

    [Fact]
    public async Task NoServer_IsExplained()
    {
        var address = _server.Address;
        _server.Dispose();
        using var model = MessagesApiModel.ForServer(address, "qwen3:8b");
        (await FluentActions.Awaiting(() => Ask(model)).Should().ThrowAsync<LanguageModelException>())
            .Which.Message.Should().Contain("Check that it is running");
    }

    [Fact]
    public async Task Cancelling_IsNotAFailure()
    {
        _server.Hold = true;
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        using var model = Claude();
        await FluentActions.Awaiting(() => Ask(model, stop.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Models_AreListed_FromClaude_AndFromAServerThatListsThemAsOpenAIDoes()
    {
        _server.ContentType = "application/json";
        _server.Reply = """{"data":[{"type":"model","id":"claude-opus-5-6","display_name":"Claude Opus 5.6","created_at":"2026-11-01T00:00:00Z"}],"has_more":false,"first_id":"a","last_id":"a"}""";
        using (var claude = Claude())
            (await claude.ListModelsAsync(default)).Should().Equal(new LanguageModelInfo("claude-opus-5-6", "Claude Opus 5.6"));

        _server.Reply = """{"object":"list","data":[{"id":"qwen3:8b","object":"model","created":1766000000,"owned_by":"library"}]}""";
        using (var local = Local())
            (await local.ListModelsAsync(default)).Should().Equal(new LanguageModelInfo("qwen3:8b", "qwen3:8b"));
    }

    [Theory]
    [InlineData("http://localhost:11434", true)]
    [InlineData(" http://127.0.0.1:8080/ ", true)]
    [InlineData("http://[::1]:1234", true)]
    [InlineData("https://models.example.org/llm", true)]
    [InlineData("http://192.168.1.20:11434", false)]
    [InlineData("http://localhost.example.org", false)]
    [InlineData("https://name:word@example.org", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("localhost:11434", false)]
    [InlineData("", false)]
    public void PlainHttp_IsForThisComputerOnly(string text, bool allowed) =>
        (AssistantSettings.ReadServerAddress(text) != null).Should().Be(allowed);

    [Fact]
    public async Task ItIsOff_UntilTheUserSetsItUp()
    {
        var secrets = new SessionSecretStore();
        var models = new LanguageModels(secrets);
        var settings = new WindowSettings().Assistant;

        await NotSetUp();
        settings.Provider = "SomethingNewer";
        await NotSetUp();
        settings.Provider = nameof(AssistantProvider.Claude);
        await NotSetUp();

        await secrets.SaveAsync(Key, default);
        using (var claude = await models.CreateAsync(settings, default))
            claude.IsOnThisComputer.Should().BeFalse();
        settings.Provider = nameof(AssistantProvider.LocalServer);
        using (var local = await models.CreateAsync(settings, default))
            local.IsOnThisComputer.Should().BeTrue();

        async Task NotSetUp() =>
            (await FluentActions.Awaiting(() => models.CreateAsync(settings, default)).Should().ThrowAsync<LanguageModelException>())
                .Which.Problem.Should().Be(LanguageModelProblem.NotSetUp);
    }

    [Fact]
    public void TheChoice_IsKept_WithoutTheKey()
    {
        WindowSettingsFile.Update(s => s.Assistant = new AssistantSettings
        {
            Provider = nameof(AssistantProvider.LocalServer),
            LocalModel = "qwen3:8b",
        });
        var loaded = WindowSettingsFile.Load().Assistant;
        loaded.GetProvider().Should().Be(AssistantProvider.LocalServer);
        loaded.LocalModel.Should().Be("qwen3:8b");
        typeof(AssistantSettings).GetProperties().Should().NotContain(p => p.Name.Contains("Key"));
    }

    /// <summary>Set EXCISE_KEY_STORE_TEST=1 to use this computer's real store, which may ask you to unlock it.</summary>
    [Fact]
    public async Task ThisSystemsStore_KeepsReplacesAndForgetsAKey()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EXCISE_KEY_STORE_TEST") == "1",
            "uses this computer's real password store; EXCISE_KEY_STORE_TEST=1 runs it");
        const string name = "Excise test, safe to delete";
        ISecretStore store = OperatingSystem.IsMacOS() ? new MacKeychain(name)
            : OperatingSystem.IsWindows() ? new WindowsCredentials(name)
            : new LinuxSecretService(name);

        await store.DeleteAsync(default);
        (await store.ReadAsync(default)).Should().BeNull();
        await store.SaveAsync("first", default);
        await store.SaveAsync("sécond-longer-key", default);
        (await store.ReadAsync(default)).Should().Be("sécond-longer-key");
        await store.DeleteAsync(default);
        (await store.ReadAsync(default)).Should().BeNull();
    }

    /// <summary>Answers every request the same way and keeps the last one.</summary>
    private sealed class StandInServer : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _closing = new();

        public StandInServer()
        {
            // HttpListener takes no port 0, so try until one is free.
            for (var port = 18480; ; port++)
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                try
                {
                    _listener.Start();
                    Address = new Uri($"http://127.0.0.1:{port}/");
                    break;
                }
                catch (HttpListenerException) when (port < 18600)
                {
                    _listener.Close();
                }
            }
            _ = Task.Run(ServeAsync);
        }

        public Uri Address { get; }
        public int Status { get; set; } = 200;
        public string Reply { get; set; } = "";
        public string? Location { get; set; }
        public string ContentType { get; set; } = "text/event-stream";
        public bool Hold { get; set; }
        public int Requests { get; private set; }
        public string LastPath { get; private set; } = "";
        public string LastBody { get; private set; } = "";
        public Dictionary<string, string> LastHeaders { get; private set; } = [];

        /// <param name="ending">Null leaves out the end of the reply.</param>
        public static string Stream(string[] texts, string? ending)
        {
            var events = new StringBuilder();
            Add("message_start", """{"type":"message_start","message":{"id":"m","type":"message","role":"assistant","model":"m","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":20,"cache_read_input_tokens":100,"output_tokens":1}}}""");
            Add("content_block_start", """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""");
            foreach (var text in texts)
                Add("content_block_delta", $$$"""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":{{{JsonSerializer.Serialize(text)}}}}}""");
            if (ending != null)
            {
                Add("content_block_stop", """{"type":"content_block_stop","index":0}""");
                Add("message_delta", $$$"""{"type":"message_delta","delta":{"stop_reason":"{{{ending}}}","stop_sequence":null},"usage":{"output_tokens":7}}""");
                Add("message_stop", """{"type":"message_stop"}""");
            }
            return events.ToString();

            void Add(string name, string data) => events.Append($"event: {name}\ndata: {data}\n\n");
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }

                Requests++;
                LastPath = context.Request.Url!.AbsolutePath;
                LastHeaders = context.Request.Headers.AllKeys.ToDictionary(k => k!, k => context.Request.Headers[k]!, StringComparer.OrdinalIgnoreCase);
                using (var reader = new StreamReader(context.Request.InputStream))
                    LastBody = await reader.ReadToEndAsync();
                if (Hold)
                    await Task.Delay(Timeout.Infinite, _closing.Token).ContinueWith(_ => { }, TaskScheduler.Default);
                context.Response.StatusCode = Status;
                context.Response.ContentType = Status == 200 ? ContentType : "application/json";
                context.Response.Headers["Retry-After"] = "0"; // Excise asks again when the server is busy
                if (Location != null)
                    context.Response.RedirectLocation = Location;
                try
                {
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Reply));
                    context.Response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException) { }
            }
        }

        public void Dispose()
        {
            _closing.Cancel();
            _listener.Close();
        }
    }
}
