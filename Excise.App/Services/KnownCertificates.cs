using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Excise.App.Services;

/// <summary>What <c>certificates.json</c> holds.</summary>
internal sealed class CertificateFile
{
    public List<KnownCertificate> Certificates { get; set; } = [];
}

/// <summary>Why a certificate is kept.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CertificateRole>))]
internal enum CertificateRole
{
    /// <summary>The user made it in Excise. This grants no trust.</summary>
    Mine,

    /// <summary>A person the user trusts: this certificate and no other.</summary>
    Person,

    /// <summary>An issuer the user trusts, such as their firm's: every certificate it issued.</summary>
    Issuer,
}

/// <summary>One certificate, without its private key.</summary>
internal sealed record KnownCertificate
{
    public CertificateRole Role { get; init; }

    /// <summary>The certificate itself (DER).</summary>
    public byte[] Certificate { get; init; } = [];

    /// <summary>Where the user saved the file with its private key; null for somebody else's.</summary>
    public string? KeyFile { get; init; }

    [JsonIgnore]
    internal string Fingerprint => CertificateFingerprint.Of(Certificate);
}

/// <summary>
/// The certificates Excise keeps a note of, in the user's own account. A certificate is public, so the
/// file is not a secret. Read when needed, never at launch.
/// </summary>
/// <remarks>Failures are logged and reported as false or an empty list; a damaged file is set aside.</remarks>
internal sealed class KnownCertificates(ILogger<KnownCertificates> logger)
{
    private readonly SavedList<CertificateFile, KnownCertificate> _list = new(
        "the certificates", () => AppPaths.CertificatesPath, ExciseJsonContext.Default.CertificateFile,
        file => file.Certificates, logger);

    public IReadOnlyList<KnownCertificate> List() => _list.Read();

    /// <summary>Keep one, in place of the same certificate in the same role.</summary>
    public bool Add(KnownCertificate added) => _list.Change(certificates =>
    {
        certificates.RemoveAll(c => IsSame(c, added));
        certificates.Add(added);
    });

    /// <summary>Forget one. Nothing else is deleted: not its file, and not an installed copy.</summary>
    public bool Remove(KnownCertificate removed) =>
        _list.Change(certificates => { certificates.RemoveAll(c => IsSame(c, removed)); });

    private static bool IsSame(KnownCertificate one, KnownCertificate other) =>
        one.Role == other.Role && one.Certificate.AsSpan().SequenceEqual(other.Certificate);
}
