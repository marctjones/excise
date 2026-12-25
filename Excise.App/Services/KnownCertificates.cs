using Excise.Core.IO;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    private static readonly object StoreLock = new();

    public IReadOnlyList<KnownCertificate> List()
    {
        lock (StoreLock)
            return Try(Read, "read the certificates") ?? [];
    }

    /// <summary>Keep one, in place of the same certificate in the same role.</summary>
    public bool Add(KnownCertificate added) => Change(certificates =>
    {
        certificates.RemoveAll(c => IsSame(c, added));
        certificates.Add(added);
    });

    /// <summary>Forget one. Nothing else is deleted: not its file, and not an installed copy.</summary>
    public bool Remove(KnownCertificate removed) => Change(certificates => certificates.RemoveAll(c => IsSame(c, removed)));

    private static bool IsSame(KnownCertificate one, KnownCertificate other) =>
        one.Role == other.Role && one.Certificate.AsSpan().SequenceEqual(other.Certificate);

    private bool Change(Action<List<KnownCertificate>> change)
    {
        lock (StoreLock)
        {
            return Try(() =>
            {
                var certificates = Read();
                change(certificates);
                var file = new CertificateFile { Certificates = certificates };
                AtomicFileReplace.Write(AppPaths.CertificatesPath, stream =>
                    JsonSerializer.Serialize(stream, file, ExciseJsonContext.Default.CertificateFile));
                return true;
            }, "save the certificates");
        }
    }

    private List<KnownCertificate> Read()
    {
        var path = AppPaths.CertificatesPath;
        if (!File.Exists(path))
            return [];
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, ExciseJsonContext.Default.CertificateFile)?.Certificates ?? [];
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "The list of certificates is damaged; starting a new one");
            File.Move(path, path + ".damaged", overwrite: true);
            return [];
        }
    }

    private T? Try<T>(Func<T> action, string what)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Could not {What}", what);
            return default;
        }
    }
}
