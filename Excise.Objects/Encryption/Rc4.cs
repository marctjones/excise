using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace Excise.Objects.Encryption;

/// <summary>
/// The RC4 stream cipher, from BouncyCastle: .NET has none, because RC4 is broken for new use, but
/// PDFs encrypted with R=2/R=3 (and some R=4 with CFM=V2) still need it.
/// </summary>
internal static class Rc4
{
    /// <summary>Encrypt or decrypt <paramref name="data"/>, the same operation, into a new array.</summary>
    public static byte[] Transform(byte[] key, byte[] data)
    {
        var engine = new RC4Engine();
        engine.Init(forEncryption: true, new KeyParameter(key));
        var output = new byte[data.Length];
        engine.ProcessBytes(data, 0, data.Length, output, 0);
        return output;
    }
}
