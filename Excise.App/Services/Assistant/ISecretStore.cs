using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services.Assistant;

/// <summary>
/// Where the user's API key is kept: the system's own store for passwords, never a file of Excise's.
/// The system may ask the user first, so not on the UI thread.
/// </summary>
internal interface ISecretStore
{
    /// <summary>What the user calls the place, or null when a key lasts only until Excise closes.</summary>
    string? PlaceName { get; }

    /// <summary>Null when none is saved.</summary>
    Task<string?> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Save it over any earlier one. Throws <see cref="System.IO.IOException"/> when the system refuses.</summary>
    Task SaveAsync(string secret, CancellationToken cancellationToken);

    Task DeleteAsync(CancellationToken cancellationToken);
}

/// <summary>Keeps the key in memory, where the system has no store.</summary>
internal sealed class SessionSecretStore : ISecretStore
{
    private volatile string? _secret;

    public string? PlaceName => null;

    public Task<string?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(_secret);

    public Task SaveAsync(string secret, CancellationToken cancellationToken)
    {
        _secret = secret;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        _secret = null;
        return Task.CompletedTask;
    }
}
