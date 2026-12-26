using System.Text.Json;

namespace Excise.Pages;

/// <summary>The names in a question. One that is missing or is something else is a wrong question.</summary>
internal readonly struct PageQuestion(JsonElement json)
{
    public string Text(string name) => Value(name) is { ValueKind: JsonValueKind.String } value
        ? value.GetString()!
        : throw Wrong(name);

    public string? TextOrNull(string name) =>
        Value(name) is null or { ValueKind: JsonValueKind.Null } ? null : Text(name);

    public double Number(string name) =>
        Value(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) && double.IsFinite(number)
            ? number
            : throw Wrong(name);

    public int WholeNumber(string name) => WholeNumberOrNull(name) ?? throw Wrong(name);

    public int? WholeNumberOrNull(string name) =>
        Value(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : null;

    public bool Has(string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

    private JsonElement? Value(string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) ? value : null;

    private static InvalidDataException Wrong(string name) => new($"The question has no proper \"{name}\".");
}
