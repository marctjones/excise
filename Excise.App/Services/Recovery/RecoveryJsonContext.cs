using System.Text.Json.Serialization;

namespace Excise.App.Services.Recovery;

/// <summary>The JSON inside a recovery copy, generated for the reasons <see cref="ExciseJsonContext"/> gives.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(RecoveryHeader))]
[JsonSerializable(typeof(RecoveryState))]
internal partial class RecoveryJsonContext : JsonSerializerContext
{
}
