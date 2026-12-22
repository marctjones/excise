using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto;

namespace Excise.Core.Signatures;

/// <summary>
/// Signs for BouncyCastle's CMS generator with a certificate's private key, which stays where it is:
/// the system may hold it in a keychain, a certificate store or a card, and forbid copying it (#2591).
/// </summary>
internal sealed class SigningKey : ISignatureFactory, IDisposable
{
    private readonly RSA? _rsa;
    private readonly ECDsa? _ecdsa;

    /// <exception cref="ArgumentException">The certificate has no RSA or ECDSA private key.</exception>
    internal SigningKey(X509Certificate2 certificate)
    {
        _rsa = certificate.GetRSAPrivateKey();
        _ecdsa = _rsa == null ? certificate.GetECDsaPrivateKey() : null;
        if (_rsa == null && _ecdsa == null)
            throw new ArgumentException("The signing certificate has no RSA or ECDSA private key.", nameof(certificate));
        // RFC 4055 §5 asks for a NULL parameter with RSA; RFC 5758 §3.2 for none with ECDSA.
        AlgorithmDetails = _rsa != null
            ? new AlgorithmIdentifier(PkcsObjectIdentifiers.Sha256WithRsaEncryption, DerNull.Instance)
            : new AlgorithmIdentifier(X9ObjectIdentifiers.ECDsaWithSha256);
    }

    public object AlgorithmDetails { get; }

    public IStreamCalculator<IBlockResult> CreateCalculator() => new Calculator(this);

    private byte[] Sign(byte[] data) => _rsa != null
        ? _rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
        // CMS carries the two numbers as a DER sequence (RFC 5753 §2.1.1), not .NET's plain default.
        : _ecdsa!.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    public void Dispose()
    {
        _rsa?.Dispose();
        _ecdsa?.Dispose();
    }

    /// <summary>Collects the signed attributes, a few hundred bytes, and signs them when asked for the result.</summary>
    private sealed class Calculator(SigningKey key) : IStreamCalculator<IBlockResult>, IDisposable
    {
        private readonly MemoryStream _data = new();

        public Stream Stream => _data;

        public IBlockResult GetResult() => new Result(key.Sign(_data.ToArray()));

        public void Dispose() => _data.Dispose();
    }

    private sealed class Result(byte[] signature) : IBlockResult
    {
        public byte[] Collect() => signature;

        public int Collect(byte[] buffer, int offset)
        {
            signature.CopyTo(buffer, offset);
            return signature.Length;
        }

        public int Collect(Span<byte> output)
        {
            signature.CopyTo(output);
            return signature.Length;
        }

        public int GetMaxResultLength() => signature.Length;
    }
}
