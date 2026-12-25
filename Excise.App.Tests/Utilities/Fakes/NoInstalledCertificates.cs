using Excise.App.Services;

namespace Excise.App.Tests.Utilities.Fakes;

/// <summary>A computer with no certificate installed.</summary>
internal sealed class NoInstalledCertificates : IInstalledCertificates
{
    public InstalledCertificateList Read() => new([], []);

    public string? PlaceName => null;

    public void Add(byte[] pkcs12, string password) => throw new System.NotSupportedException();
}
