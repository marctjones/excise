using System.Text;
using Excise.Core.Primitives;

namespace Excise.Core.Encryption;

/// <summary>
/// How one save encrypts its file: the key made for it, the <c>/Encrypt</c> dictionary that describes the key,
/// and which bytes are encrypted with it. <see cref="Writing.PdfDocumentWriter"/> decides where they go.
/// </summary>
internal sealed class SaveEncryption
{
    private readonly bool _encryptsMetadata;
    private readonly PdfStandardSecurityEncryptor _encryptor;

    /// <param name="options">The algorithm, the passwords and the permissions.</param>
    /// <param name="firstId">The first half of the trailer's <c>/ID</c>. Asked for only when the key depends on it (up to R=4),
    /// and then the trailer must hold the same bytes.</param>
    internal SaveEncryption(PdfEncryptionOptions options, Func<byte[]> firstId)
    {
        _encryptsMetadata = options.EncryptMetadata;
        switch (options.KeptPasswords, options.Algorithm)
        {
            case (KeptPasswords.Entries kept, _):
                _encryptor = PdfStandardSecurityEncryptor.Keep(kept, options.Permissions, options.EncryptMetadata);
                Dictionary = V5Dictionary(_encryptor, options);
                break;
            case (KeptPasswords.OwnerEntry { StaysRc4: true } kept, _):
                // Before V=4 there is no choice about the metadata.
                _encryptsMetadata = true;
                _encryptor = PdfStandardSecurityEncryptor.Keep(kept, options.Permissions, encryptMetadata: true, firstId());
                Dictionary = Rc4Dictionary(_encryptor, kept, options);
                break;
            case (KeptPasswords.OwnerEntry kept, _):
                _encryptor = PdfStandardSecurityEncryptor.Keep(kept, options.Permissions, options.EncryptMetadata, firstId());
                Dictionary = R4Dictionary(_encryptor, options);
                break;
            case (_, PdfEncryptionAlgorithm.Aes256):
                _encryptor = PdfStandardSecurityEncryptor.CreateR6(
                    EncodePassword(options.UserPassword, options.Algorithm), EncodePassword(options.OwnerPassword, options.Algorithm),
                    options.Permissions, options.EncryptMetadata);
                Dictionary = V5Dictionary(_encryptor, options);
                break;
            case (_, PdfEncryptionAlgorithm.Aes128):
                _encryptor = PdfStandardSecurityEncryptor.CreateR4(
                    EncodePassword(options.UserPassword, options.Algorithm), EncodePassword(options.OwnerPassword, options.Algorithm),
                    options.Permissions, options.EncryptMetadata, firstId());
                Dictionary = R4Dictionary(_encryptor, options);
                break;
            default:
                throw new NotSupportedException($"Encryption algorithm {options.Algorithm} is not supported.");
        }
    }

    /// <summary>The <c>/Encrypt</c> dictionary. Its own strings are never encrypted.</summary>
    internal PdfDictionary Dictionary { get; }

    /// <summary>
    /// Encrypt the bytes of a string or stream of one object. V=5 uses the file's key for every object;
    /// the versions before derive a key for each (Algorithm 1).
    /// </summary>
    internal byte[] Encrypt(int objectNumber, int generation, byte[] plaintext)
        => _encryptor.Encrypt(objectNumber, generation, plaintext);

    /// <summary>
    /// With <c>/EncryptMetadata</c> false, the XMP metadata stream stays readable though every other stream is
    /// encrypted (ISO 32000-2 §7.6.1). Readers rely on it.
    /// </summary>
    internal bool LeavesPlain(PdfStream stream)
        => !_encryptsMetadata && stream.GetDirectNameOrNull("Type") == "Metadata";

    /// <summary>
    /// Password bytes for the Standard Security Handler, encoding-matched
    /// to what <see cref="PdfStandardSecurityHandler"/>'s decrypt path tries
    /// first for the same revision (<c>EncodePasswordCandidates</c>):
    /// R=6 (V=5) prefers UTF-8; R&lt;=4 prefers PDFDocEncoding, falling back
    /// to UTF-8 only when the password can't be represented in it. A file
    /// excise writes must be openable by excise's own decrypt path (and by
    /// qpdf/mutool/Ghostscript, which follow the same spec precedence).
    /// </summary>
    private static byte[] EncodePassword(string? password, PdfEncryptionAlgorithm algorithm)
    {
        var text = password ?? string.Empty;
        if (text.Length == 0) return Array.Empty<byte>();

        if (algorithm == PdfEncryptionAlgorithm.Aes128)
        {
            if (PdfString.TryEncodePdfDocEncoding(text, out var pdfDocBytes))
                return pdfDocBytes;
            return Encoding.UTF8.GetBytes(text);
        }

        return Encoding.UTF8.GetBytes(text);
    }

    private static PdfDictionary V5Dictionary(PdfStandardSecurityEncryptor enc, PdfEncryptionOptions options)
    {
        var stdCf = new PdfDictionary
        {
            ["CFM"] = new PdfName("AESV3"),
            ["AuthEvent"] = new PdfName("DocOpen"),
            ["Length"] = new PdfInteger(32),
        };
        var cf = new PdfDictionary { ["StdCF"] = stdCf };

        return new PdfDictionary
        {
            ["Filter"] = new PdfName("Standard"),
            ["V"] = new PdfInteger(5),
            ["R"] = new PdfInteger(enc.R),
            ["Length"] = new PdfInteger(256),
            ["CF"] = cf,
            ["StmF"] = new PdfName("StdCF"),
            ["StrF"] = new PdfName("StdCF"),
            ["O"] = new PdfString(enc.O, isHex: true),
            ["U"] = new PdfString(enc.U, isHex: true),
            ["OE"] = new PdfString(enc.OE!, isHex: true),
            ["UE"] = new PdfString(enc.UE!, isHex: true),
            ["P"] = new PdfInteger(options.Permissions),
            ["Perms"] = new PdfString(enc.Perms!, isHex: true),
            ["EncryptMetadata"] = PdfBoolean.Get(options.EncryptMetadata),
        };
    }

    /// <summary>
    /// V=4 R=4 (CFM=AESV2) /Encrypt dict shape — deliberately narrower than
    /// R=6's: no /OE, /UE, or /Perms (those fields don't exist before V=5),
    /// and /CF's crypt filter /Length is in BYTES (16) unlike the outer
    /// /Length which stays in BITS (128), matching qpdf's own R=4 output.
    /// </summary>
    private static PdfDictionary R4Dictionary(PdfStandardSecurityEncryptor enc, PdfEncryptionOptions options)
    {
        var stdCf = new PdfDictionary
        {
            ["CFM"] = new PdfName("AESV2"),
            ["AuthEvent"] = new PdfName("DocOpen"),
            ["Length"] = new PdfInteger(16),
        };
        var cf = new PdfDictionary { ["StdCF"] = stdCf };

        return new PdfDictionary
        {
            ["Filter"] = new PdfName("Standard"),
            ["V"] = new PdfInteger(4),
            ["R"] = new PdfInteger(4),
            ["Length"] = new PdfInteger(128),
            ["CF"] = cf,
            ["StmF"] = new PdfName("StdCF"),
            ["StrF"] = new PdfName("StdCF"),
            ["O"] = new PdfString(enc.O, isHex: true),
            ["U"] = new PdfString(enc.U, isHex: true),
            ["P"] = new PdfInteger(options.Permissions),
            ["EncryptMetadata"] = PdfBoolean.Get(options.EncryptMetadata),
        };
    }

    /// <summary>The dictionary of a file that keeps RC4, whose key length is in bits.</summary>
    private static PdfDictionary Rc4Dictionary(
        PdfStandardSecurityEncryptor enc, KeptPasswords.OwnerEntry kept, PdfEncryptionOptions options) => new()
    {
        ["Filter"] = new PdfName("Standard"),
        ["V"] = new PdfInteger(kept.V),
        ["R"] = new PdfInteger(kept.R),
        ["Length"] = new PdfInteger(kept.KeyBytes * 8),
        ["O"] = new PdfString(enc.O, isHex: true),
        ["U"] = new PdfString(enc.U, isHex: true),
        ["P"] = new PdfInteger(options.Permissions),
    };
}
