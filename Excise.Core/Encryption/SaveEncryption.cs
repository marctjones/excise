using System.Text;
using Excise.Core.Primitives;

namespace Excise.Core.Encryption;

/// <summary>
/// How one save encrypts its file: the key made for it, the <c>/Encrypt</c> dictionary that describes the key,
/// and which bytes are encrypted with it. <see cref="Writing.PdfDocumentWriter"/> decides where they go.
/// </summary>
internal sealed class SaveEncryption
{
    private readonly PdfEncryptionOptions _options;
    private readonly PdfStandardSecurityEncryptor _encryptor;

    /// <param name="options">The algorithm, the passwords and the permissions.</param>
    /// <param name="firstId">The first half of the trailer's <c>/ID</c>. Asked for only when the key depends on it (R=4),
    /// and then the trailer must hold the same bytes.</param>
    internal SaveEncryption(PdfEncryptionOptions options, Func<byte[]> firstId)
    {
        _options = options;
        var userPassword = EncodePassword(options.UserPassword, options.Algorithm);
        var ownerPassword = EncodePassword(options.OwnerPassword, options.Algorithm);

        switch (options.Algorithm)
        {
            case PdfEncryptionAlgorithm.Aes256:
                _encryptor = options.KeptPasswordEntries is { } kept
                    ? PdfStandardSecurityEncryptor.KeepR6(kept, options.Permissions, options.EncryptMetadata)
                    : PdfStandardSecurityEncryptor.CreateR6(
                        userPassword, ownerPassword, options.Permissions, options.EncryptMetadata);
                Dictionary = R6Dictionary(_encryptor, options);
                break;
            case PdfEncryptionAlgorithm.Aes128:
                _encryptor = PdfStandardSecurityEncryptor.CreateR4(
                    userPassword, ownerPassword, options.Permissions, options.EncryptMetadata, firstId());
                Dictionary = R4Dictionary(_encryptor, options);
                break;
            default:
                throw new NotSupportedException($"Encryption algorithm {options.Algorithm} is not supported.");
        }
    }

    /// <summary>The <c>/Encrypt</c> dictionary. Its own strings are never encrypted.</summary>
    internal PdfDictionary Dictionary { get; }

    /// <summary>
    /// Encrypt the bytes of a string or stream of one object. R=6 uses the file's key for every object;
    /// R=4 derives a key for each (Algorithm 1).
    /// </summary>
    internal byte[] Encrypt(int objectNumber, int generation, byte[] plaintext)
        => _options.Algorithm == PdfEncryptionAlgorithm.Aes128
            ? _encryptor.EncryptObjectBytes(objectNumber, generation, plaintext)
            : _encryptor.EncryptBytes(plaintext);

    /// <summary>
    /// With <c>/EncryptMetadata</c> false, the XMP metadata stream stays readable though every other stream is
    /// encrypted (ISO 32000-2 §7.6.1). Readers rely on it.
    /// </summary>
    internal bool LeavesPlain(PdfStream stream)
        => !_options.EncryptMetadata && stream.GetDirectNameOrNull("Type") == "Metadata";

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

    private static PdfDictionary R6Dictionary(PdfStandardSecurityEncryptor enc, PdfEncryptionOptions options)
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
            ["R"] = new PdfInteger(6),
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
}
