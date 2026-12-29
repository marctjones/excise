using System.Globalization;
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

    /// <summary>Whether it is there and true.</summary>
    public bool IsTrue(string name) => Value(name) switch
    {
        null or { ValueKind: JsonValueKind.Null or JsonValueKind.False } => false,
        { ValueKind: JsonValueKind.True } => true,
        _ => throw Wrong(name),
    };

    /// <summary>The things in a list.</summary>
    public List<JsonElement> List(string name) => Value(name) is { ValueKind: JsonValueKind.Array } value
        ? value.EnumerateArray().ToList()
        : throw Wrong(name);

    /// <summary>This, as the left, top, right and bottom of a box.</summary>
    public PageShown.Box Box()
    {
        if (json.ValueKind == JsonValueKind.Array && json.GetArrayLength() == 4)
        {
            var sides = new double[4];
            for (var i = 0; i < 4; i++)
                if (json[i].ValueKind != JsonValueKind.Number || !json[i].TryGetDouble(out sides[i]) || !(Math.Abs(sides[i]) < PageProgram.MaxNumber))
                    throw Wrong("boxes");
            if (sides[0] < sides[2] && sides[1] < sides[3])
                return new PageShown.Box(sides[0], sides[1], sides[2], sides[3]);
        }
        throw Wrong("boxes");
    }

    /// <summary>A time, or null when it is left out.</summary>
    public DateTimeOffset? TimeOrNull(string name) => TextOrNull(name) is not { } text ? null
        : DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time.ToUniversalTime()
        : throw Wrong(name);

    /// <summary>A color such as #ffe600, each part from 0 to 1, or null when it is left out.</summary>
    public (double Red, double Green, double Blue)? ColorOrNull(string name)
    {
        if (TextOrNull(name) is not { } text)
            return null;
        return text.Length == 7 && text[0] == '#' && uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var color)
            ? ((color >> 16) / 255.0, (color >> 8 & 255) / 255.0, (color & 255) / 255.0)
            : throw Wrong(name);
    }

    private JsonElement? Value(string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) ? value : null;

    private static InvalidDataException Wrong(string name) => new($"The question has no proper \"{name}\".");
}
