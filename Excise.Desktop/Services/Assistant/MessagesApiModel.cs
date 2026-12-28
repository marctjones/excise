using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services.Assistant;

/// <summary>
/// A model behind the Claude Messages API: Claude itself, or a local server that takes the same
/// requests, as Ollama, LM Studio and llama.cpp's do.
/// </summary>
/// <remarks>
/// Written on .NET's own HTTP and JSON. Anthropic's library (13.25.0) serializes through reflection, so it
/// throws on the first question in a Native AOT build, which is how Excise ships.
/// </remarks>
internal sealed class MessagesApiModel : ILanguageModel
{
    private static readonly Uri ClaudeAddress = new("https://api.anthropic.com");

    /// <summary>One request, and two more when the server is busy or fails.</summary>
    private const int Attempts = 3;

    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;
    private readonly string _address;
    private readonly string? _key;
    private readonly string _model;

    /// <summary>How long the server may send nothing. A local one may load a model and read a long document first.</summary>
    private readonly TimeSpan _patience;

    /// <summary>Only Claude is given a key.</summary>
    private bool IsClaude => _key != null;

    private MessagesApiModel(Uri address, string? key, string model)
    {
        _address = address.AbsoluteUri.TrimEnd('/');
        _key = key;
        _model = model;
        _patience = IsClaude ? TimeSpan.FromMinutes(5) : TimeSpan.FromHours(1);
        IsOnThisComputer = address.IsLoopback;
#pragma warning disable CA2000 // _http disposes it
        var handler = new SocketsHttpHandler
        {
            // A redirect would take the key and the document to another address.
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = !address.IsLoopback,
        };
#pragma warning restore CA2000
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <param name="key">The user's own API key.</param>
    /// <param name="address">For a test.</param>
    public static MessagesApiModel ForClaude(string key, string model, Uri? address = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new(address ?? ClaudeAddress, key, model);
    }

    public static MessagesApiModel ForServer(Uri address, string model)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new(address, null, model);
    }

    public bool IsOnThisComputer { get; }

    public async Task<IReadOnlyList<LanguageModelInfo>> ListModelsAsync(CancellationToken cancellationToken)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waiting.CancelAfter(_patience);
        try
        {
            using var response = await SendAsync(HttpMethod.Get, IsClaude ? "/v1/models?limit=1000" : "/v1/models", null, waiting.Token)
                .ConfigureAwait(false);
            var stream = await response.Content.ReadAsStreamAsync(waiting.Token).ConfigureAwait(false);
            using var list = await JsonDocument.ParseAsync(stream, cancellationToken: waiting.Token).ConfigureAwait(false);
            // The other servers give no display name.
            return [.. list.RootElement.GetProperty("data").EnumerateArray()
                .Select(m => (Id: m.GetProperty("id").GetString()!, Name: Text(m, "display_name")))
                .Select(m => new LanguageModelInfo(m.Id, m.Name ?? m.Id))];
        }
        catch (Exception ex) when (Explain(ex, cancellationToken) is { } explained)
        {
            throw explained;
        }
    }

    public async IAsyncEnumerable<ReplyPart> AskAsync(
        ModelQuestion question, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (string.IsNullOrWhiteSpace(_model))
            throw new LanguageModelException(LanguageModelProblem.NotSetUp, "Choose a model in Preferences first.");

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var events = ReadEventsAsync(question, waiting).GetAsyncEnumerator(waiting.Token);
        long input = 0, output = 0;
        string? ending = null;
        while (true)
        {
            string? text = null;
            try
            {
                if (!await events.MoveNextAsync().ConfigureAwait(false))
                    break;
                var current = events.Current;
                switch (Text(current, "type"))
                {
                    case "message_start":
                        input = InputTokens(current.GetProperty("message").GetProperty("usage"));
                        break;
                    case "content_block_delta" when Text(current.GetProperty("delta"), "type") == "text_delta":
                        text = Text(current.GetProperty("delta"), "text");
                        break;
                    case "message_delta":
                        ending = Text(current.GetProperty("delta"), "stop_reason") ?? ending;
                        if (current.TryGetProperty("usage", out var usage))
                        {
                            // Some servers count what they read only at the end.
                            input = Math.Max(input, InputTokens(usage));
                            output = Number(usage, "output_tokens");
                        }
                        break;
                    case "error":
                        throw Failure(HttpStatusCode.OK, current);
                }
            }
            catch (Exception ex) when (Explain(ex, cancellationToken) is { } explained)
            {
                throw explained;
            }
            if (!string.IsNullOrEmpty(text))
                yield return new ReplyText(text);
        }

        yield return new ReplyEnd(ending switch
        {
            "end_turn" or "stop_sequence" => ReplyEnding.Finished,
            "refusal" => ReplyEnding.Declined,
            // A stream that just stops must not pass for a whole answer.
            null => throw new LanguageModelException(LanguageModelProblem.Unreachable, "The connection closed before the answer was complete."),
            _ => ReplyEnding.CutShort,
        }, input, output);
    }

    private async IAsyncEnumerable<JsonElement> ReadEventsAsync(ModelQuestion question, CancellationTokenSource waiting)
    {
        waiting.CancelAfter(_patience);
        var body = JsonSerializer.SerializeToUtf8Bytes(BuildRequest(question), MessagesApiJson.Default.MessagesRequest);
        using var response = await SendAsync(HttpMethod.Post, "/v1/messages", body, waiting.Token).ConfigureAwait(false);
        var stream = await response.Content.ReadAsStreamAsync(waiting.Token).ConfigureAwait(false);
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(waiting.Token).ConfigureAwait(false))
        {
            waiting.CancelAfter(_patience);
            using var data = JsonDocument.Parse(item.Data);
            yield return data.RootElement;
        }
    }

    private MessagesRequest BuildRequest(ModelQuestion question)
    {
        var messages = new List<RequestMessage>();
        var document = question.Document;
        foreach (var turn in question.Turns)
        {
            var content = new List<RequestText>();
            if (document != null && turn.FromUser)
            {
                // Claude keeps the document for a few minutes, so a further question about it costs less.
                content.Add(new($"<document>\n{document}\n</document>", IsClaude ? new RequestCache() : null));
                document = null;
            }
            content.Add(new(turn.Text));
            messages.Add(new(turn.FromUser ? "user" : "assistant", content));
        }
        return new(_model, IsClaude ? 64000 : 16000, question.Instructions, messages)
        {
            // A question that Claude's newest models decline by mistake goes to the model Anthropic names for it.
            Fallbacks = IsClaude ? "default" : null,
        };
    }

    /// <summary>The answer once its headers are here. Throws <see cref="LanguageModelException"/> when it is a refusal.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, byte[]? body, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, _address + path);
            // The other servers know the first version; not all are sure to know a later one.
            request.Headers.Add("anthropic-version", IsClaude ? "2026-10-21" : "2023-06-01");
            if (_key != null)
            {
                request.Headers.Add("x-api-key", _key);
                request.Headers.Add("anthropic-beta", "server-side-fallback-2026-07-01");
            }
            if (body != null)
                request.Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };

            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return response;
            using (response)
            {
                if (attempt < Attempts && (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                    && WaitBeforeNext(response, attempt) is var wait && wait <= LongestWait)
                {
                    await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                throw Failure(response.StatusCode, await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false));
            }
        }
    }

    private static TimeSpan WaitBeforeNext(HttpResponseMessage response, int attempt) =>
        response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(attempt);

    /// <summary>Null when the server says nothing in JSON.</summary>
    private static async Task<JsonElement?> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var error = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            return error.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private LanguageModelException Failure(HttpStatusCode status, JsonElement? answer)
    {
        // Claude sends {"error":{"type":…,"message":…}}, and some servers {"error":"…"}.
        string? type = null, reason = null;
        if (answer is { ValueKind: JsonValueKind.Object } body && body.TryGetProperty("error", out var error))
        {
            type = Text(error, "type");
            reason = error.ValueKind == JsonValueKind.String ? error.GetString() : Text(error, "message");
        }

        var who = IsClaude ? "Claude" : "The model server";
        return (int)status switch
        {
            401 or 403 => new(LanguageModelProblem.KeyRefused, IsClaude
                ? "Claude did not accept the API key."
                : "The model server wants a password, which Excise can't give it."),
            402 => new(LanguageModelProblem.NoCredit, "Your Claude API account has no credit left."),
            404 => new(LanguageModelProblem.ModelNotFound, IsClaude
                ? $"Your Claude account has no model called {_model}."
                : $"The model server has no model called {_model}, or is too old to take Excise's questions."),
            413 => new(LanguageModelProblem.TooLong, "The document is too long to send."),
            429 or 529 => Busy(),
            _ when type is "overloaded_error" or "rate_limit_error" => Busy(),
            _ => new(LanguageModelProblem.Other, string.IsNullOrWhiteSpace(reason)
                ? $"{who} could not answer (error {(int)status})."
                : $"{who} could not answer: {reason}"),
        };

        LanguageModelException Busy() => new(LanguageModelProblem.Busy, $"{who} is busy. Try again in a minute.");
    }

    /// <summary>The failure in words, or null for one that is in words already, a cancelled question or a fault of Excise's.</summary>
    private LanguageModelException? Explain(Exception exception, CancellationToken cancellationToken) => exception switch
    {
        OperationCanceledException when cancellationToken.IsCancellationRequested => null,
        OperationCanceledException or HttpRequestException or IOException => new(LanguageModelProblem.Unreachable, IsClaude
            ? "Excise could not reach Claude. Check your internet connection."
            : "Excise could not reach the model server. Check that it is running.", exception),
        JsonException or KeyNotFoundException or InvalidOperationException => new(LanguageModelProblem.Other,
            $"{(IsClaude ? "Claude" : "The model server")} sent an answer Excise can't read.", exception),
        _ => null,
    };

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;

    /// <summary>What was read afresh, and what was kept from the last question.</summary>
    private static long InputTokens(JsonElement usage) =>
        Number(usage, "input_tokens") + Number(usage, "cache_read_input_tokens") + Number(usage, "cache_creation_input_tokens");

    public void Dispose() => _http.Dispose();
}

internal sealed record MessagesRequest(string Model, int MaxTokens, string System, IReadOnlyList<RequestMessage> Messages)
{
    public bool Stream { get; init; } = true;

    public string? Fallbacks { get; init; }
}

internal sealed record RequestMessage(string Role, IReadOnlyList<RequestText> Content);

internal sealed record RequestText(string Text, RequestCache? CacheControl = null)
{
    public string Type { get; } = "text";
}

internal sealed record RequestCache
{
    public string Type { get; } = "ephemeral";
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MessagesRequest))]
internal sealed partial class MessagesApiJson : JsonSerializerContext;
