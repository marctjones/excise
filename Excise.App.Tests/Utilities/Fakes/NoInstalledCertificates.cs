using Excise.App.Services;

namespace Excise.App.Tests.Utilities.Fakes;

/// <summary>A computer with no certificate installed.</summary>
internal sealed class NoInstalledCertificates : IInstalledCertificates
{
    public InstalledCertificateList Read() => new([], []);
}
