namespace Excise.Core.Encryption;

/// <summary>
/// Standard Security Handler algorithm variant to encrypt with.
/// </summary>
/// <remarks>
/// Both variants are implemented: <see cref="Aes256"/> (V=5 R=6, the PDF 2.0
/// native algorithm — issue #639) and <see cref="Aes128"/> (V=4 R=4,
/// CFM=AESV2 — issue #640, for readers that don't support the PDF 2.0 R=6
/// handler). R=4 additionally derives a fresh AES key per object (ISO
/// 32000-1 §7.6.2 Algorithm 1), unlike R=6's single file-wide key — see
/// <see cref="Excise.Core.Writing.PdfDocumentWriter"/> and
/// <c>Excise.Core.Encryption.PdfStandardSecurityEncryptor</c> (internal) for the
/// writer-side implementation of each.
/// </remarks>
public enum PdfEncryptionAlgorithm
{
    /// <summary>AES-256 in CBC mode, V=5 R=6 (PDF 2.0 native).</summary>
    Aes256 = 0,

    /// <summary>AES-128 in CBC mode, V=4 R=4 (CFM=AESV2) — for compatibility with pre-PDF-2.0 readers.</summary>
    Aes128 = 1,
}

/// <summary>
/// Encryption intent for <see cref="Excise.Core.Writing.PdfDocumentWriter"/>:
/// the user/owner passwords, permission bitmask, and algorithm to encrypt
/// a saved document with, per the PDF Standard Security Handler (ISO
/// 32000-2 §7.6).
/// </summary>
/// <remarks>
/// This type intentionally carries only what the writer needs to produce a
/// spec-correct <c>/Encrypt</c> dictionary — it does not enforce permissions
/// (issue #642's scope), manage password prompts (issue #641's scope), or
/// preserve encryption across redaction/edit round-trips (issue #643's
/// scope). Those issues build their surfaces on top of this one without
/// needing to change its shape.
/// </remarks>
public sealed class PdfEncryptionOptions
{
    /// <summary>
    /// The user (open) password. <c>null</c> or empty means an empty user
    /// password — the common "encrypted, but no prompt to open" case.
    /// Encoded as UTF-8 for R=6, or PDFDocEncoding (falling back to UTF-8
    /// only if unrepresentable) for R=4 — matches the decrypt handler's
    /// <c>EncodePasswordCandidates</c> precedence for the corresponding
    /// revision.
    /// </summary>
    public string? UserPassword { get; init; }

    /// <summary>
    /// The owner (permissions) password, which lifts every restriction in <see cref="Permissions"/>.
    /// <c>null</c> or empty means <see cref="UserPassword"/> is the owner password too, so whoever can open
    /// the file can also lift its restrictions; with neither password, anyone can. To restrict a file, give
    /// an owner password that differs from the user password.
    /// </summary>
    public string? OwnerPassword { get; init; }

    /// <summary>
    /// The <c>/P</c> permission bitmask (ISO 32000-2 Table 22), a signed
    /// 32-bit integer. Plumbed through structurally and stored correctly
    /// in <c>/P</c> and the encrypted <c>/Perms</c> field. On read excise
    /// enforces <c>/P</c> at the action layer, never in the engine (#642;
    /// see <see cref="PdfPermissions"/>). Default (-4,
    /// i.e. 0xFFFFFFFC) grants every permission bit while keeping the two
    /// reserved low-order bits zero, matching the conventional
    /// "no restrictions" default used by other PDF libraries.
    /// </summary>
    public long Permissions { get; init; } = -4;

    /// <summary>
    /// Whether document metadata (the XMP <c>/Metadata</c> stream) is
    /// covered by encryption. Stored in <c>/EncryptMetadata</c> and the
    /// encrypted <c>/Perms</c> field. Default <c>true</c> (encrypt
    /// everything, including metadata).
    /// </summary>
    public bool EncryptMetadata { get; init; } = true;

    /// <summary>
    /// The Standard Security Handler algorithm variant; see
    /// <see cref="PdfEncryptionAlgorithm"/>'s remarks for what each value
    /// implies. Defaults to <see cref="PdfEncryptionAlgorithm.Aes256"/>
    /// (the PDF 2.0 native handler).
    /// </summary>
    public PdfEncryptionAlgorithm Algorithm { get; init; } = PdfEncryptionAlgorithm.Aes256;

    /// <summary>
    /// The passwords of an AES-256 file that its owner's password opened, kept as the file holds them
    /// because the user's is not known (#2779). They are used instead of the two password properties.
    /// </summary>
    internal PdfStandardSecurityHandler.PasswordEntries? KeptPasswordEntries { get; init; }
}
