using System;
using System.Linq;
using System.Security.Cryptography;

namespace Excise.Core.Signatures;

/// <summary>
/// A certificate's SHA-256 fingerprint: what two people compare to know that they mean the same
/// certificate. Anyone can make one with somebody else's name on it, but not with its fingerprint.
/// </summary>
internal static class CertificateFingerprint
{
    /// <summary>Sixteen groups of four digits, easy to read aloud: "3F2A 09BC ...".</summary>
    internal static string Of(byte[] certificate) =>
        string.Join(' ', Convert.ToHexString(SHA256.HashData(certificate)).Chunk(4).Select(group => new string(group)));
}
