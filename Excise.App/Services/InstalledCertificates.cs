using Excise.Core.Signatures;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;

namespace Excise.App.Services;

/// <summary>The certificates installed for this user (#2559).</summary>
/// <param name="Usable">Those that can sign now, by name. The caller disposes them.</param>
/// <param name="LeftOut">The others, each as "Ann Lee: It expired on 1/2/2024."</param>
internal sealed record InstalledCertificateList(IReadOnlyList<SigningCertificate> Usable, IReadOnlyList<string> LeftOut);

/// <summary>Where Sign with Certificate finds installed certificates. A test gives its own, so none reads the real store.</summary>
internal interface IInstalledCertificates
{
    /// <summary>Read them. Slow with some stores, so not on the UI thread.</summary>
    InstalledCertificateList Read();

    /// <summary>What the user calls the place <see cref="Add"/> puts a certificate, or null when there is none.</summary>
    string? PlaceName { get; }

    /// <summary>
    /// Install a certificate and its private key for this user, from the bytes of a PKCS#12 file.
    /// Not on the UI thread: the system may ask the user first.
    /// </summary>
    void Add(byte[] pkcs12, string password);
}

/// <summary>
/// The user's personal certificate store on Windows, the default keychain on macOS, and .NET's own
/// store on Linux, usually empty there. Keys stay in it. Only a certificate the user makes in Excise is added.
/// </summary>
internal sealed class InstalledCertificates : IInstalledCertificates
{
    public InstalledCertificateList Read()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        return Sort(store.Certificates, DateTimeOffset.Now);
    }

    // .NET's own store on Linux is a folder that keeps private keys without a password, so there the file is all.
    public string? PlaceName =>
        OperatingSystem.IsMacOS() ? Strings.YourMacsKeychain
        : OperatingSystem.IsWindows() ? Strings.YourWindowsAccount
        : null;

    public void Add(byte[] pkcs12, string password)
    {
        // Without PersistKeySet the key goes when the certificate is released. macOS copies a key into the
        // keychain only when it may be exported; on Windows it can stay locked in, since the file is the backup.
        var flags = X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet;
        if (OperatingSystem.IsMacOS())
            flags |= X509KeyStorageFlags.Exportable;
        using var certificate = X509CertificateLoader.LoadPkcs12(pkcs12, password, flags);
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(certificate);
    }

    /// <summary>Part them into the usable and the rest, which are disposed.</summary>
    internal static InstalledCertificateList Sort(IEnumerable<X509Certificate2> certificates, DateTimeOffset now)
    {
        var usable = new List<SigningCertificate>();
        var leftOut = new List<string>();
        foreach (var certificate in certificates)
        {
            try
            {
#pragma warning disable CA2000 // Handed to the caller, or its only certificate is disposed below
                var candidate = new SigningCertificate(certificate, []);
#pragma warning restore CA2000
                if (candidate.Problem(now) is not { } problem)
                {
                    usable.Add(candidate);
                    continue;
                }
                leftOut.Add($"{candidate.Name}: {problem}");
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                leftOut.Add(Strings.OneCertificateCouldNotBeRead);
            }
            certificate.Dispose();
        }
        return new InstalledCertificateList(
            usable.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(c => c.Certificate.NotAfter).ToList(),
            leftOut.Order(StringComparer.CurrentCultureIgnoreCase).ToList());
    }
}
