using System.Security.Cryptography;
using System.Text;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

// #2363: the PDF standard security handler (ISO 32000-2 §7.6.4) mandates MD5 and RC4 for
// R2-R4, AES-ECB for /Perms, and fixed or key-derived IVs for /UE, /OE and Algorithm 2.B.
// These are format requirements, not choices: a document keeps the revision it was opened with.
#pragma warning disable CA5351, CA5401

namespace Excise.Objects.Encryption;

/// <summary>
/// PDF Standard Security Handler — derives the file encryption key
/// from the user's or the owner's password, verifies it against the /U and /O entries,
/// and produces per-object keys for stream/string decryption.
///
/// References: ISO 32000-2:2020 §7.6.3 (Standard Security Handler),
/// Algorithms 2 (key derivation), 4-5 (encryption), 6 and 7 (user and owner
/// password verification). Algorithm numbering matches the spec.
///
/// This implementation supports:
/// - V=1 R=2 (40-bit RC4) — legacy
/// - V=2 R=3 (128-bit RC4) — most common
/// - V=4 R=4 with CFM=V2 (RC4-128 via crypt filters) — common
/// - V=4 R=4 with CFM=AESV2 (AES-128 in CBC mode) — modern pre-PDF-2.0
/// - V=5 R=6 with CFM=AESV3 (AES-256 in CBC mode) — PDF 2.0 native
///
/// PDF 2.0 (R=6) is materially different from R=2/3/4: 48-byte /U /O,
/// new /UE /OE entries holding the encrypted file key, and the chained
/// SHA-256/384/512 hash from Algorithm 2.B replacing the old MD5-50x
/// loop. R=5 (an Adobe Extension Level 3 transitional spec, AES-256 as
/// Acrobat 9 shipped it before ISO 32000-2 settled on R=6) shares that
/// whole flow but uses a single SHA-256 in place of Algorithm 2.B; it is
/// supported for decryption and re-encrypts to R=6 (#1128).
/// </summary>
internal sealed class PdfStandardSecurityHandler
{
    /// <summary>32-byte padding string used by Algorithms 2 and 6.</summary>
    internal static readonly byte[] PasswordPadding =
    {
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41,
        0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80,
        0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
    };

    /// <summary>Encryption algorithm version (/V).</summary>
    public int V { get; }

    /// <summary>Standard security handler revision (/R).</summary>
    public int R { get; }

    /// <summary>Encryption key length in bytes (e.g. 5 for V=1, 16 for V=2/4).</summary>
    public int KeyLengthBytes { get; }

    /// <summary>The derived file encryption key for stream/string keys.</summary>
    private readonly byte[] _fileEncryptionKey;

    /// <summary>How strings, streams and attachments are encrypted. Each can differ (§7.6.6).</summary>
    private readonly CryptMethods _methods;

    /// <summary>True if streams use AES (V=4 with CFM=AESV2 or V=5).</summary>
    public bool UsesAes => _methods.Streams == CryptMethod.Aes;

    /// <summary>
    /// The source's <c>/EncryptMetadata</c> value (default <c>true</c> when
    /// absent, per spec). Retained so that saving an opened-encrypted
    /// document can round-trip the same metadata-coverage choice (#643) —
    /// the trailer's /Encrypt dictionary itself is excluded on save, so
    /// this cannot be re-read later.
    /// </summary>
    public bool EncryptMetadata { get; }

    /// <summary>
    /// The password that opened the file is the owner's and not the user's (#2779). A password that is
    /// both counts as the user's, so the file's restrictions still apply.
    /// </summary>
    public bool OpenedWithOwnerPassword { get; private init; }

    /// <summary>
    /// The user's password of a file up to R=4, which the owner's password brings out of <c>/O</c>
    /// (#2779). Null unless the owner's password opened the file.
    /// </summary>
    internal byte[]? RecoveredUserPassword { get; private init; }

    /// <summary>
    /// What a save needs to keep both passwords when one of them is not known. Null when both are, or when
    /// keeping them would cost a file that asks for a password its better encryption: see <see cref="OwnerEntryToKeep"/>.
    /// </summary>
    internal KeptPasswords? KeptPasswords { get; private init; }

    private PdfStandardSecurityHandler(int v, int r, int keyLengthBytes, byte[] fileKey, CryptMethods methods,
        bool encryptMetadata)
    {
        V = v;
        R = r;
        KeyLengthBytes = keyLengthBytes;
        _fileEncryptionKey = fileKey;
        _methods = methods;
        EncryptMetadata = encryptMetadata;
    }

    /// <summary>
    /// Build a handler from the /Encrypt dict and document /ID, verifying
    /// the supplied password. Throws <see cref="PdfEncryptionNotSupportedException"/>
    /// for unsupported algorithm versions and a clear message when the
    /// password is wrong.
    /// </summary>
    /// <param name="encryptDict">The /Encrypt dictionary from the trailer.</param>
    /// <param name="firstId">First element of the trailer /ID array.</param>
    /// <param name="password">The user's or the owner's password (empty array for empty password — the most common case).</param>
    public static PdfStandardSecurityHandler Build(
        PdfDictionary encryptDict, byte[] firstId, byte[] password)
    {
        var filter = encryptDict.GetDirectNameOrNull("Filter");
        if (filter != "Standard")
            throw new PdfEncryptionNotSupportedException(
                $"Only the Standard security handler is supported (file uses /Filter /{filter}).");

        // /V and /R are required for the Standard handler. Their ABSENCE means
        // this is not really a Standard-handler dict -- certificate/public-key
        // encryption (/Filter /Adobe.PubSec, /SubFilter adbe.pkcs7.*) can slip
        // past the filter check on appended/hybrid files and reach here with no
        // /R. A raw KeyNotFoundException from the accessor is an unhandled crash
        // on untrusted input (the DoS #648 guards); refuse gracefully instead
        // (#1109 corpus surfaced 16 of these).
        if (!encryptDict.ContainsKey("V") || !encryptDict.ContainsKey("R"))
            throw new PdfEncryptionNotSupportedException(
                "The /Encrypt dictionary has no /V or /R -- likely certificate/public-key " +
                "encryption (/Adobe.PubSec), which is not supported.");
        int v = RequiredInt(encryptDict, "V");
        int r = RequiredInt(encryptDict, "R");
        int lengthBits = encryptDict.ContainsKey("Length") ? RequiredInt(encryptDict, "Length") : CryptMethods.UsualKeyBits(encryptDict, v);
        // /Length is in bits per spec; some files (incorrectly) store bytes.
        // Bytes vs bits is unambiguous: encryption keys are 40-128 bits = 5-16 bytes.
        int keyBytes = lengthBits >= 40 ? lengthBits / 8 : lengthBits;
        if (keyBytes < 5 || keyBytes > 32)
            throw new PdfEncryptionNotSupportedException(
                $"Unsupported /Length value {lengthBits} in /Encrypt dict.");

        var methods = CryptMethods.Read(encryptDict, v);

        if (v == 5)
        {
            // PDF 2.0 path: 48-byte /U + /UE encrypted file key + SHA-256
            // chained hash (Algorithm 2.B). Completely separate from the
            // V=1/2/4 KDF flow, so handle it in a dedicated builder.
            return BuildR6(encryptDict, password, methods);
        }
        if (v != 1 && v != 2 && v != 4)
            throw new PdfEncryptionNotSupportedException(
                $"Encryption algorithm V={v} is not supported. Only V=1, V=2, V=4, V=5 are implemented.");

        // These versions derive the key from an MD5 hash, so 128 bits is all there is. A larger
        // /Length is a mistake, and the password check below still decides whether the key fits.
        keyBytes = Math.Min(keyBytes, 16);

        // /O, /U: usually 32-byte hex strings. Read as raw bytes.
        var oBytes = GetByteString(encryptDict, "O", 32);
        var uBytes = GetByteString(encryptDict, "U", 32);
        // /P is a 32-bit signed integer of permission flags.
        long permissions = RequiredInt(encryptDict, "P");
        bool encryptMetadata = !encryptDict.ContainsKey("EncryptMetadata") ||
                               encryptDict.GetDirectBool("EncryptMetadata");

        // Algorithm 2: derive file encryption key.
        var fileKey = DeriveFileKey(
            password, oBytes, permissions, firstId, r, keyBytes, encryptMetadata);

        // Algorithm 6: verify the user password. Failing that, Algorithm 7: as the owner's
        // password it opens /O, which holds the user's.
        byte[]? recoveredUserPassword = null;
        if (!VerifyUserPassword(fileKey, uBytes, firstId, r))
        {
            foreach (var candidate in UserPasswordCandidates(password, oBytes, r, keyBytes))
            {
                fileKey = DeriveFileKey(candidate, oBytes, permissions, firstId, r, keyBytes, encryptMetadata);
                if (!VerifyUserPassword(fileKey, uBytes, firstId, r))
                    continue;
                recoveredUserPassword = RemovePadding(candidate);
                break;
            }

            if (recoveredUserPassword == null)
            {
                throw new PdfPasswordException(
                    "Password verification failed. The supplied password was rejected, " +
                    "or the file requires a non-empty user password.");
            }
        }

        if (v == 4 && r == 4 && fileKey.Length < 16)
        {
            var paddedFileKey = new byte[16];
            Array.Copy(fileKey, paddedFileKey, fileKey.Length);
            fileKey = paddedFileKey;
            keyBytes = 16;
        }

        return new PdfStandardSecurityHandler(v, r, keyBytes, fileKey, methods, encryptMetadata)
        {
            OpenedWithOwnerPassword = recoveredUserPassword != null,
            RecoveredUserPassword = recoveredUserPassword,
            KeptPasswords = recoveredUserPassword == null ? OwnerEntryToKeep(v, r, keyBytes, oBytes, password) : null,
        };
    }

    /// <summary>
    /// Build a handler from a .NET password string. PDF encryption algorithms
    /// operate on byte strings; legacy files commonly use PDFDocEncoding bytes
    /// while PDF 2.0 AES-256 files use UTF-8 bytes. This overload tries the
    /// spec-appropriate encoding first and keeps the byte-exact overload
    /// available for callers that already have raw password bytes.
    /// </summary>
    /// <param name="encryptDict">The /Encrypt dictionary from the trailer.</param>
    /// <param name="firstId">First element of the trailer /ID array.</param>
    /// <param name="passwordText">The user's or the owner's password. <c>null</c> is treated as the empty password.</param>
    public static PdfStandardSecurityHandler Build(
        PdfDictionary encryptDict, byte[] firstId, string? passwordText)
    {
        var password = passwordText ?? string.Empty;
        // #1109: guard /R before reading it here too -- this string overload is
        // the one the open path calls (line 808), and certificate/public-key
        // encryption reaches it with no /R. A raw KeyNotFoundException is an
        // unhandled crash on untrusted input; refuse gracefully.
        if (!encryptDict.ContainsKey("R") || !encryptDict.ContainsKey("V"))
            throw new PdfEncryptionNotSupportedException(
                "The /Encrypt dictionary has no /V or /R -- likely certificate/public-key " +
                "encryption (/Adobe.PubSec), which is not supported.");
        var revision = RequiredInt(encryptDict, "R");
        PdfPasswordException? lastPasswordFailure = null;

        foreach (var candidate in EncodePasswordCandidates(password, revision))
        {
            try
            {
                return Build(encryptDict, firstId, candidate);
            }
            catch (PdfPasswordException ex)
            {
                lastPasswordFailure = ex;
            }
        }

        throw new PdfPasswordException(
            lastPasswordFailure?.Message
            ?? "Password verification failed. The supplied password was rejected.");
    }

    /// <summary>
    /// Decrypt a stream's encoded bytes for the given indirect object. The
    /// returned bytes are still subject to the stream's /Filter pipeline
    /// (FlateDecode etc.) — Crypt is conceptually the first filter.
    /// </summary>
    public byte[] DecryptStream(int objNum, int gen, byte[] cipherBytes)
        => Decrypt(_methods.Streams, objNum, gen, cipherBytes);

    /// <summary>
    /// Decrypt <paramref name="stream"/> with the filter it names itself, or the one for attachments
    /// (<c>/EFF</c>), or the one for all other streams (<c>/StmF</c>).
    /// </summary>
    /// <param name="cryptFilter">The name in the stream's own <c>/Crypt</c> filter, or null without one.</param>
    public byte[] DecryptStream(int objNum, int gen, PdfStream stream, string? cryptFilter)
        => Decrypt(_methods.ForStream(cryptFilter), objNum, gen, stream.EncodedData);

    /// <summary>
    /// Decrypt a PDF string belonging to the given indirect object.
    /// AES-mode strings are also AES-CBC encrypted with a 16-byte IV
    /// prefix.
    /// </summary>
    public byte[] DecryptString(int objNum, int gen, byte[] cipherBytes)
        => Decrypt(_methods.Strings, objNum, gen, cipherBytes);

    /// <summary>Encrypt a stream's bytes as the file's other streams are, for an object added to the file.</summary>
    internal byte[] EncryptStream(int objNum, int gen, byte[] plaintext) => Encrypt(_methods.Streams, objNum, gen, plaintext);

    /// <summary>Encrypt a string as the file's other strings are, for an object added to the file.</summary>
    internal byte[] EncryptString(int objNum, int gen, byte[] plaintext) => Encrypt(_methods.Strings, objNum, gen, plaintext);

    private byte[] Encrypt(CryptMethod method, int objNum, int gen, byte[] plaintext) => method switch
    {
        CryptMethod.None => plaintext,
        CryptMethod.Aes => PdfStandardSecurityEncryptor.AesCbcEncrypt(DeriveObjectKey(objNum, gen, usesAes: true), plaintext),
        _ => Rc4.Transform(DeriveObjectKey(objNum, gen, usesAes: false), plaintext),
    };

    private byte[] Decrypt(CryptMethod method, int objNum, int gen, byte[] cipherBytes) => method switch
    {
        CryptMethod.None => cipherBytes,
        CryptMethod.Aes => AesCbcDecrypt(DeriveObjectKey(objNum, gen, usesAes: true), cipherBytes),
        _ => Rc4.Transform(DeriveObjectKey(objNum, gen, usesAes: false), cipherBytes),
    };

    /// <summary>
    /// A required integer entry of the /Encrypt dictionary. Missing or not a number is a
    /// malformed document, refused with a typed exception rather than the raw
    /// KeyNotFoundException / InvalidCastException of <see cref="PdfDictionary.GetDirectInt(string)"/> (#2298).
    /// </summary>
    private static int RequiredInt(PdfDictionary encryptDict, string key)
    {
        if (!encryptDict.TryGetValue(key, out var value))
            throw new PdfParseException($"The /Encrypt dictionary has no /{key}, which it requires.");
        if (!value.TryGetNumber(out _))
            throw new PdfParseException($"The /Encrypt dictionary's /{key} is not a number.");
        // GetInt wraps a PdfInteger to 32 bits. Producers write /P unsigned
        // (4294967292 for -4), and Algorithm 2 hashes those 32 bits; a cast
        // through double saturates instead and derives the wrong key.
        return value.GetInt();
    }

    /// <summary>
    /// AES-128/CBC with PKCS#7 padding. Per PDF spec the first 16 bytes
    /// of <paramref name="cipherBytes"/> are the IV; the rest is the
    /// ciphertext. Empty/under-block-size inputs are returned as-is —
    /// some PDFs (notably qpdf-emitted ones) emit empty AES strings
    /// when the underlying string is empty.
    /// </summary>
    private static byte[] AesCbcDecrypt(byte[] key, byte[] cipherBytes)
    {
        if (cipherBytes.Length < 16)
            return Array.Empty<byte>();

        var iv = new byte[16];
        Array.Copy(cipherBytes, 0, iv, 0, 16);
        int cipherLen = cipherBytes.Length - 16;
        if (cipherLen == 0) return Array.Empty<byte>();

        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        try
        {
            using var decryptor = aes.CreateDecryptor();
            return decryptor.TransformFinalBlock(cipherBytes, 16, cipherLen);
        }
        catch (CryptographicException)
        {
            // Fall back to no-padding: some non-PKCS7 PDFs emit garbage
            // tails. Return whatever survives stripping the trailing block.
            // No-padding CBC still needs whole blocks: drop a partial trailing block
            // rather than throw a raw CryptographicException on hostile input (#2296).
            aes.Padding = PaddingMode.None;
            int wholeBlocks = cipherLen - cipherLen % 16;
            if (wholeBlocks == 0) return Array.Empty<byte>();
            using var decryptor = aes.CreateDecryptor();
            return decryptor.TransformFinalBlock(cipherBytes, 16, wholeBlocks);
        }
    }

    /// <summary>
    /// Algorithm 1: per-object key from file key + obj# + gen# (+ "sAlT"
    /// for AES). Used by both string and stream decryption.
    ///
    /// V=5 R=6 special case: per spec §7.6.3.1, the file encryption key
    /// is used directly as the AES-256 cipher key for every object —
    /// Algorithm 1 is not applied. Skip the derivation entirely.
    /// </summary>
    private byte[] DeriveObjectKey(int objNum, int gen, bool usesAes)
    {
        if (V == 5) return _fileEncryptionKey;
        return ComputeObjectKey(_fileEncryptionKey, objNum, gen, usesAes);
    }

    /// <summary>
    /// Algorithm 1 core (R2-R4 family): per-object key from file key +
    /// obj# + gen# (+ "sAlT" for AES), independent of any handler
    /// instance state. Internal so <see cref="PdfStandardSecurityEncryptor"/>
    /// (the R=4 writer, which needs a per-object key for every
    /// stream/string — unlike R=6, which uses the file key directly) can
    /// derive the exact same key the read side computes, instead of
    /// duplicating this MD5 machinery.
    /// </summary>
    internal static byte[] ComputeObjectKey(byte[] fileEncryptionKey, int objNum, int gen, bool usesAes)
    {
        // Append low-order 3 bytes of obj#, low-order 2 bytes of gen# (LE).
        // For AES (CFM=AESV2), append "sAlT" (4 bytes 0x73 0x41 0x6C 0x54)
        // before MD5 — this differentiates AES per-object keys from RC4.
        int extra = usesAes ? 9 : 5;
        var input = new byte[fileEncryptionKey.Length + extra];
        Array.Copy(fileEncryptionKey, input, fileEncryptionKey.Length);
        int p = fileEncryptionKey.Length;
        input[p + 0] = (byte)(objNum & 0xFF);
        input[p + 1] = (byte)((objNum >> 8) & 0xFF);
        input[p + 2] = (byte)((objNum >> 16) & 0xFF);
        input[p + 3] = (byte)(gen & 0xFF);
        input[p + 4] = (byte)((gen >> 8) & 0xFF);
        if (usesAes)
        {
            input[p + 5] = 0x73; // 's'
            input[p + 6] = 0x41; // 'A'
            input[p + 7] = 0x6C; // 'l'
            input[p + 8] = 0x54; // 'T'
        }

        var hash = MD5.HashData(input);
        // Object key length: min(filekey + 5, 16). For AES the cipher
        // requires exactly the file-key length bytes (16 for AES-128).
        int n = Math.Min(fileEncryptionKey.Length + 5, 16);
        var key = new byte[n];
        Array.Copy(hash, key, n);
        return key;
    }

    /// <summary>
    /// Algorithm 2: file encryption key from password + /O + /P + /ID[0].
    ///
    /// Internal (not private) so <see cref="PdfStandardSecurityEncryptor"/>
    /// (the R=4 writer-side counterpart — Algorithm 2 is also step (a) of
    /// Algorithm 5's /U computation) can reuse this exact implementation
    /// instead of duplicating it — mirrors how <see cref="ComputeR6Hash"/>
    /// is shared for the R=6 path.
    /// </summary>
    internal static byte[] DeriveFileKey(
        byte[] password, byte[] o, long p, byte[] firstId,
        int r, int keyBytes, bool encryptMetadata)
    {
        // Step 1-2: pad/truncate password to 32 bytes
        var paddedPwd = PadPassword(password);

        // Step 3-7: MD5 of padded password + O + P + ID[0]
        using var md5 = MD5.Create();
        md5.TransformBlock(paddedPwd, 0, 32, null, 0);
        md5.TransformBlock(o, 0, 32, null, 0);
        var pBytes = new byte[]
        {
            (byte)(p & 0xFF),
            (byte)((p >> 8) & 0xFF),
            (byte)((p >> 16) & 0xFF),
            (byte)((p >> 24) & 0xFF)
        };
        md5.TransformBlock(pBytes, 0, 4, null, 0);
        md5.TransformBlock(firstId, 0, firstId.Length, null, 0);

        // Step 6 (R≥4): if /EncryptMetadata is false, hash 4 bytes of 0xFF.
        if (r >= 4 && !encryptMetadata)
        {
            var ff = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF };
            md5.TransformBlock(ff, 0, 4, null, 0);
        }

        md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        var hash = md5.Hash!;

        // Step 8 (R≥3): re-hash 50 times, taking only first keyBytes bytes
        if (r >= 3)
        {
            for (int i = 0; i < 50; i++)
            {
                var input = new byte[keyBytes];
                Array.Copy(hash, input, keyBytes);
                hash = MD5.HashData(input);
            }
        }

        // Step 9: take first keyBytes
        var key = new byte[keyBytes];
        Array.Copy(hash, key, keyBytes);
        return key;
    }

    /// <summary>
    /// Algorithm 6: verify user password by comparing against /U.
    /// R=2: encrypt the padding string with the file key; compare to /U.
    /// R≥3: MD5(padding || ID[0]) → 20 RC4 rounds with key XOR i; compare first 16 bytes.
    /// </summary>
    private static bool VerifyUserPassword(byte[] fileKey, byte[] u, byte[] firstId, int r)
    {
        if (r == 2)
        {
            var encrypted = Rc4.Transform(fileKey, PasswordPadding);
            return ByteArrayEquals(encrypted, u);
        }

        // R ≥ 3
        var encrypted2 = ComputeUserPasswordHashR3Plus(fileKey, firstId);

        // Compare first 16 bytes only — /U for R≥3 is 32 bytes, but the
        // last 16 are arbitrary salt.
        for (int i = 0; i < 16; i++)
            if (encrypted2[i] != u[i]) return false;
        return true;
    }

    /// <summary>
    /// Algorithm 7: what <paramref name="ownerPassword"/> makes of <c>/O</c>, the user's password padded
    /// to 32 bytes if it is the owner's. The caller checks it against <c>/U</c>. For a key shorter than
    /// 128 bits, writers differ on how much of each digest goes into the next round, so there are two answers.
    /// </summary>
    private static IEnumerable<byte[]> UserPasswordCandidates(byte[] ownerPassword, byte[] o, int r, int keyBytes)
    {
        yield return Decrypt(rehashedBytes: 16);
        if (r >= 3 && keyBytes < 16)
            yield return Decrypt(rehashedBytes: keyBytes);

        byte[] Decrypt(int rehashedBytes)
        {
            var hash = MD5.HashData(PadPassword(ownerPassword));
            for (int i = 0; r >= 3 && i < 50; i++)
                hash = MD5.HashData(hash.AsSpan(0, rehashedBytes));

            var padded = o;
            for (int round = r >= 3 ? 19 : 0; round >= 0; round--)
            {
                var key = hash[..keyBytes];
                for (int i = 0; i < key.Length; i++)
                    key[i] ^= (byte)round;
                padded = Rc4.Transform(key, padded);
            }
            return padded;
        }
    }

    /// <summary>
    /// <c>/O</c> of a file that the user's password opened, when it holds a password of the owner's that is not
    /// known. Null when it is the same password, and null for a file that asks for a password and has a key shorter
    /// than 128 bits: it gets AES-256 instead, and loses the owner's.
    /// </summary>
    private static KeptPasswords.OwnerEntry? OwnerEntryToKeep(int v, int r, int keyBytes, byte[] o, byte[] userPassword)
    {
        var padded = PadPassword(userPassword);
        if (UserPasswordCandidates(userPassword, o, r, keyBytes).Any(candidate => candidate.AsSpan().SequenceEqual(padded)))
            return null;
        var entry = new KeptPasswords.OwnerEntry(v, r, keyBytes, o, userPassword);
        // V=4 has no key that short; such a file is read by filling the key up.
        return entry.StaysRc4 && (userPassword.Length > 0 || v == 4) ? null : entry;
    }

    /// <summary>The password that <see cref="PadPassword"/> padded.</summary>
    private static byte[] RemovePadding(byte[] padded)
    {
        int length = 0;
        while (!padded.AsSpan(length).SequenceEqual(PasswordPadding.AsSpan(0, 32 - length)))
            length++;
        return padded[..length];
    }

    /// <summary>
    /// Algorithm 5 (R≥3) core: MD5(padding || ID[0]) then 20 rounds of RC4
    /// keyed by the file key (round 0 uses the key as-is, rounds 1-19 XOR
    /// every key byte with the round index). Produces the 16-byte value
    /// that becomes the first 16 bytes of /U.
    ///
    /// Shared between <see cref="VerifyUserPassword"/> (which compares this
    /// against an existing /U — Algorithm 6's read-side check) and
    /// <see cref="PdfStandardSecurityEncryptor"/> (which captures this value
    /// to *compute* /U on write — Algorithm 5 proper). Internal so the
    /// writer-side type can call it instead of duplicating the RC4/MD5
    /// machinery.
    /// </summary>
    internal static byte[] ComputeUserPasswordHashR3Plus(byte[] fileKey, byte[] firstId)
    {
        using var md5 = MD5.Create();
        md5.TransformBlock(PasswordPadding, 0, 32, null, 0);
        md5.TransformBlock(firstId, 0, firstId.Length, null, 0);
        md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        var hash = md5.Hash!;

        var encrypted = Rc4.Transform(fileKey, hash);
        for (int i = 1; i <= 19; i++)
        {
            var keyMod = new byte[fileKey.Length];
            for (int j = 0; j < fileKey.Length; j++)
                keyMod[j] = (byte)(fileKey[j] ^ i);
            encrypted = Rc4.Transform(keyMod, encrypted);
        }
        return encrypted;
    }

    /// <summary>
    /// V=5 handler (R=5 and R=6): Algorithm 11 / 12 password validation via
    /// <see cref="ComputeR5R6Hash"/> — Algorithm 2.B (iterated) for R=6, a
    /// single SHA-256 for R=5 — then AES-256 decryption of /UE to recover the
    /// file encryption key. Per spec §7.6.3.1, V=5 uses the file key directly
    /// as the AES-256 cipher key — no Algorithm 1 per-object derivation.
    /// </summary>
    private static PdfStandardSecurityHandler BuildR6(
        PdfDictionary encryptDict, byte[] password, CryptMethods methods)
    {
        int r = RequiredInt(encryptDict, "R");
        if (r != 5 && r != 6)
            throw new PdfEncryptionNotSupportedException(
                $"V=5 with R={r} is not supported. Only R=5 (transitional Adobe " +
                "Extension Level 3, AES-256 as Acrobat 9 shipped it) and R=6 (PDF 2.0) " +
                "are implemented.");

        var u = GetByteString(encryptDict, "U", 48);
        var o = GetByteString(encryptDict, "O", 48);
        var ue = GetByteString(encryptDict, "UE", 32);
        var oe = GetByteString(encryptDict, "OE", 32);

        // Algorithm 11 step (a): try the user password.
        // U[0..32] = SHA-256-chained hash of (password || U[32..40])
        // U[32..40] = validation salt
        // U[40..48] = key salt
        var validationSalt = new byte[8];
        Array.Copy(u, 32, validationSalt, 0, 8);
        var userValidation = ComputeR5R6Hash(password, validationSalt, Array.Empty<byte>(), r);
        bool isUser = CryptographicOperations.FixedTimeEquals(userValidation, u.AsSpan(0, 32));

        // Algorithm 12: the owner password. /O is laid out like /U, and its hashes take /U in too.
        bool isOwner = CryptographicOperations.FixedTimeEquals(
            ComputeR5R6Hash(password, o[32..40], u, r), o.AsSpan(0, 32));
        if (!isUser && !isOwner)
        {
            throw new PdfPasswordException(
                $"AES-256 (V=5 R={r}) password verification failed for the supplied password.");
        }

        // Step (b) of either: derive the intermediate key, then AES-256
        // decrypt /UE or /OE to get the file encryption key.
        var intermediateKey = isUser
            ? ComputeR5R6Hash(password, u[40..48], Array.Empty<byte>(), r)
            : ComputeR5R6Hash(password, o[40..48], u, r);

        var fileKey = AesCbcDecryptNoPadZeroIv(intermediateKey, isUser ? ue : oe);
        if (fileKey.Length != 32)
            throw new PdfParseException(
                $"Decrypted {(isUser ? "/UE" : "/OE")} produced {fileKey.Length} bytes; expected 32 for AES-256.");

        bool encryptMetadata = !encryptDict.ContainsKey("EncryptMetadata") ||
                               encryptDict.GetDirectBool("EncryptMetadata");
        return new PdfStandardSecurityHandler(5, r, 32, fileKey, methods, encryptMetadata)
        {
            OpenedWithOwnerPassword = !isUser,
            KeptPasswords = isUser && isOwner ? null : new KeptPasswords.Entries(r, fileKey, u, o, ue, oe),
        };
    }

    /// <summary>
    /// The V=5 password/key hash, dispatched by revision. R=6 uses the
    /// iterated Algorithm 2.B (<see cref="ComputeR6Hash"/>); R=5 — the Adobe
    /// Extension Level 3 transitional spec, AES-256 as Acrobat 9 shipped it
    /// (2008–2010) before ISO 32000-2 settled on R=6 — uses a single SHA-256
    /// of (password ‖ salt ‖ userKey). The surrounding Algorithm 11/12 flow
    /// (48-byte /U /O, /UE→file-key, direct file key) is identical for both,
    /// so only the hash differs. (#1128)
    /// </summary>
    private static byte[] ComputeR5R6Hash(byte[] password, byte[] salt, byte[] userKey, int revision)
        => revision == 5
            ? SHA256.HashData(ConcatBytes(password, salt, userKey))
            : ComputeR6Hash(password, salt, userKey);

    /// <summary>
    /// Algorithm 2.B (PDF 2.0 §7.6.4.3.3): chained SHA-256/384/512 +
    /// AES-128 hash used for password verification and intermediate key
    /// derivation in R=6. The choice of hash for each round depends on
    /// (sum of first 16 bytes of the AES output) mod 3.
    ///
    /// Internal (not private) so <see cref="PdfStandardSecurityEncryptor"/>
    /// (the writer-side counterpart — Algorithms 8/9/10) can reuse this
    /// exact, already-correct implementation instead of duplicating it.
    /// </summary>
    internal static byte[] ComputeR6Hash(byte[] password, byte[] salt, byte[] userKey)
    {
        // Initial K = SHA-256(password || salt || userKey)
        // userKey is empty for the user-password path (Algorithm 11), or
        // the 48-byte /U for the owner-password path (Algorithm 12).
        var initial = ConcatBytes(password, salt, userKey);
        byte[] k = SHA256.HashData(initial);

        int round = 0;
        while (true)
        {
            // K1 = (password || K || userKey) repeated 64 times.
            var block = ConcatBytes(password, k, userKey);
            var k1 = new byte[block.Length * 64];
            for (int i = 0; i < 64; i++)
                Array.Copy(block, 0, k1, i * block.Length, block.Length);

            // E = AES-128-CBC encrypt K1 with key = K[0..16], IV = K[16..32], no padding.
            byte[] e;
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.None;
                aes.KeySize = 128;
                var aesKey = new byte[16];
                Array.Copy(k, 0, aesKey, 0, 16);
                var aesIv = new byte[16];
                Array.Copy(k, 16, aesIv, 0, 16);
                aes.Key = aesKey;
                aes.IV = aesIv;
                using var encryptor = aes.CreateEncryptor();
                e = encryptor.TransformFinalBlock(k1, 0, k1.Length);
            }

            // Sum the first 16 bytes of E modulo 3 → next hash variant.
            int sum = 0;
            for (int i = 0; i < 16; i++) sum += e[i];
            int variant = sum % 3;
            k = variant switch
            {
                0 => SHA256.HashData(e),
                1 => SHA384.HashData(e),
                2 => SHA512.HashData(e),
                _ => throw new InvalidOperationException()
            };

            round++;

            // Stopping condition (per spec): after at least 64 rounds, stop
            // when E[E.Length-1] ≤ round - 32.
            if (round >= 64 && e[e.Length - 1] <= round - 32)
                break;
        }

        // Result: first 32 bytes of K (it's 32, 48, or 64 bytes depending
        // on the last variant; the spec only uses the first 32).
        var result = new byte[32];
        Array.Copy(k, 0, result, 0, 32);
        return result;
    }

    /// <summary>
    /// AES-256 CBC decrypt with zero IV and no padding. Used to recover
    /// the file encryption key from /UE (Algorithm 11).
    /// </summary>
    private static byte[] AesCbcDecryptNoPadZeroIv(byte[] key, byte[] cipherBytes)
    {
        using var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.None;
        aes.KeySize = key.Length * 8;
        aes.Key = key;
        aes.IV = new byte[16];
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
    }

    private static IEnumerable<byte[]> EncodePasswordCandidates(string password, int revision)
    {
        if (password.Length == 0)
        {
            yield return Array.Empty<byte>();
            yield break;
        }

        var emitted = new List<byte[]>();

        if (revision >= 5)
        {
            foreach (var bytes in UniquePasswordEncodings(password, preferUtf8: true, emitted))
                yield return bytes;
        }
        else
        {
            foreach (var bytes in UniquePasswordEncodings(password, preferUtf8: false, emitted))
                yield return bytes;
        }
    }

    private static IEnumerable<byte[]> UniquePasswordEncodings(
        string password,
        bool preferUtf8,
        List<byte[]> emitted)
    {
        if (preferUtf8)
        {
            foreach (var bytes in AddUnique(Encoding.UTF8.GetBytes(password), emitted))
                yield return bytes;
            if (PdfString.TryEncodePdfDocEncoding(password, out var pdfDocBytes))
            {
                foreach (var bytes in AddUnique(pdfDocBytes, emitted))
                    yield return bytes;
            }
        }
        else
        {
            if (PdfString.TryEncodePdfDocEncoding(password, out var pdfDocBytes))
            {
                foreach (var bytes in AddUnique(pdfDocBytes, emitted))
                    yield return bytes;
            }
            foreach (var bytes in AddUnique(Encoding.UTF8.GetBytes(password), emitted))
                yield return bytes;
        }
    }

    private static IEnumerable<byte[]> AddUnique(byte[] candidate, List<byte[]> emitted)
    {
        if (emitted.Any(existing => existing.SequenceEqual(candidate)))
            yield break;

        emitted.Add(candidate);
        yield return candidate;
    }

    private static byte[] ConcatBytes(params byte[][] parts)
    {
        int total = parts.Sum(p => p.Length);
        var output = new byte[total];
        int offset = 0;
        foreach (var p in parts)
        {
            Array.Copy(p, 0, output, offset, p.Length);
            offset += p.Length;
        }
        return output;
    }

    /// <summary>
    /// Algorithms 2/3/6 step: pad/truncate a password to exactly 32 bytes
    /// using the fixed <see cref="PasswordPadding"/> string. Internal so
    /// <see cref="PdfStandardSecurityEncryptor"/>'s R=4 /O computation
    /// (Algorithm 3) can reuse it — /O and /U padding must be byte-for-byte
    /// identical to what this handler expects on read.
    /// </summary>
    internal static byte[] PadPassword(byte[] password)
    {
        var padded = new byte[32];
        int copyLen = Math.Min(password.Length, 32);
        if (copyLen > 0) Array.Copy(password, padded, copyLen);
        if (copyLen < 32) Array.Copy(PasswordPadding, 0, padded, copyLen, 32 - copyLen);
        return padded;
    }

    private static byte[] GetByteString(PdfDictionary dict, string name, int expectedLength)
    {
        var s = dict.GetOptional(name) as PdfString
            ?? throw new PdfParseException($"/Encrypt dict is missing /{name}");
        var bytes = s.Bytes;
        if (bytes.Length > expectedLength
            && expectedLength == 48
            && HasOnlyZeroPaddingAfter(bytes, expectedLength))
        {
            return bytes[..expectedLength];
        }

        if (bytes.Length != expectedLength)
            throw new PdfParseException(
                $"/{name} must be exactly {expectedLength} bytes; got {bytes.Length}");
        return bytes;
    }

    private static bool HasOnlyZeroPaddingAfter(byte[] bytes, int expectedLength)
    {
        for (int i = expectedLength; i < bytes.Length; i++)
        {
            if (bytes[i] != 0)
                return false;
        }

        return true;
    }

    private static bool ByteArrayEquals(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
}
