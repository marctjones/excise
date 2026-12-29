using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;

namespace Excise.Pages.Tests;

/// <summary>Asks the program as another program would, and looks at each answer as closely as the caller does.</summary>
internal sealed class Conversation : IDisposable
{
    public static readonly string[] KnownErrors = ["password", "damaged", "unsupported", "too-large", "failed"];

    private readonly StringWriter _log = new();
    private readonly PageProgram _program;

    public Conversation() => _program = new PageProgram(_log);

    /// <summary>What went to standard error.</summary>
    public string Log => _log.ToString();

    /// <summary>A program that has opened <paramref name="file"/>.</summary>
    public static Conversation About(byte[] file, string password = "")
    {
        var conversation = new Conversation();
        conversation.Open(file, password).Error.Should().BeNull(conversation.Log);
        return conversation;
    }

    public Reply Open(byte[] file, string password = "") =>
        Ask($$"""{"ask":"open","version":1,"password":{{JsonSerializer.Serialize(password)}}}""", file);

    public Reply Draw(int page, double scale, int x, int y, int width, int height) =>
        Ask(FormattableString.Invariant(
            $$"""{"ask":"draw","page":{{page}},"scale":{{scale}},"x":{{x}},"y":{{y}},"width":{{width}},"height":{{height}}}"""));

    /// <summary>Put these changes, given as JSON, in the place of the list before.</summary>
    public Reply Change(params string[] changes) => Ask($$"""{"ask":"change","changes":[{{string.Join(',', changes)}}]}""");

    public Reply Marks(int page = 0) => Ask($$"""{"ask":"marks","page":{{page}}}""");

    /// <summary>The names of the marks of a page.</summary>
    public string?[] MarkNames(int page = 0) =>
        [.. Marks(page)["marks"].EnumerateArray().Select(mark => mark.GetProperty("mark").GetString())];

    public byte[] Picture(int page = 0) => Draw(page, 1, 0, 0, 800, 800).Rest;

    public byte[] Saved()
    {
        var answer = Ask("""{"ask":"save"}""");
        answer.Error.Should().BeNull(Log);
        return answer.Rest;
    }

    /// <summary>How long the slowest answer took.</summary>
    public TimeSpan Slowest { get; private set; }

    public Reply Ask(string json, byte[]? rest = null)
    {
        var time = Stopwatch.StartNew();
        var answer = _program.Answer(new Message(Encoding.UTF8.GetBytes(json), rest ?? []));
        if (time.Elapsed > Slowest)
            Slowest = time.Elapsed;
        return new Reply(answer);
    }

    public void Dispose()
    {
        _program.Dispose();
        _log.Dispose();
    }
}

internal sealed class Reply
{
    public Reply(Message message)
    {
        // A lone surrogate, NaN or a second object fails here, as it does for the caller.
        Json = JsonDocument.Parse(message.Json).RootElement;
        Json.ValueKind.Should().Be(JsonValueKind.Object);
        using var sent = new MemoryStream();
        message.Write(sent);
        Rest = sent.ToArray()[(8 + message.Json.Length)..];
        if (Error != null)
        {
            Conversation.KnownErrors.Should().Contain(Error);
            Rest.Should().BeEmpty();
        }
    }

    public JsonElement Json { get; }

    public byte[] Rest { get; }

    public string? Error => Json.TryGetProperty("error", out var error) ? error.GetString() : null;

    /// <summary>The change at fault and the reason, as in "2 too-long".</summary>
    public string Fault => $"{this["change"]} {(Json.TryGetProperty("why", out var why) ? why.GetString() : "")}".Trim();

    public JsonElement this[string name] => Json.GetProperty(name);

    /// <summary>Left, top, right and bottom of each character of the text.</summary>
    public float[][] Places()
    {
        var text = this["text"].GetString()!;
        Rest.Should().HaveCount(16 * text.EnumerateRunes().Count());
        return Enumerable.Range(0, Rest.Length / 16)
            .Select(i => Enumerable.Range(0, 4).Select(n => BitConverter.ToSingle(Rest, i * 16 + n * 4)).ToArray())
            .ToArray();
    }
}
