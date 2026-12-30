using System.Text;
using Excise.Core.Writing;
using Excise.Objects.Encryption;
using Excise.Objects.IO;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Writer compatibility members exposed on the document model. The partial
/// type preserves the established public API while fresh serialization remains
/// owned by <c>core-writing</c>.
/// </summary>
public partial class PdfDocument
{
    private PdfDocumentSaveLifecycle? _saveLifecycle;

    private PdfDocumentSaveLifecycle SaveLifecycle
        => _saveLifecycle ??= new PdfDocumentSaveLifecycle(
            _objectStore, Trailer, Catalog, Version);

    /// <summary>
    /// Register idempotent document finalization to run once at the start of
    /// each serialization. Font subsets, tagged structure, and PDF/A policy
    /// all enter the same lifecycle through this seam.
    /// </summary>
    /// <param name="afterWrite">Runs when that serialization has ended, written or failed.</param>
    internal void RegisterPreSaveAction(Action action, Action? afterWrite = null)
        => SaveLifecycle.RegisterPreSaveAction(action, afterWrite);

    /// <summary>
    /// Start one writer-facing view after all registered finalizers have run.
    /// </summary>
    internal PdfDocumentSaveSession BeginSaveSession(bool emptyLockedAttachments = false)
        => SaveLifecycle.BeginSave(emptyLockedAttachments);

    /// <summary>The write that <see cref="BeginSaveSession"/> started has ended, written or failed.</summary>
    internal void EndSaveSession()
        => SaveLifecycle.EndSave();

    /// <summary>
    /// Find the indirect reference of a cached object instance by identity.
    /// Tagged-PDF authoring uses this for widget annotation /OBJR entries.
    /// </summary>
    internal PdfReference? GetReferenceTo(PdfObject obj)
        => SaveLifecycle.GetReferenceTo(obj);

    /// <summary>
    /// Encryption options that re-encrypt a save of this document with the
    /// same protection its source was opened with (#643): same algorithm
    /// where the writer supports it, same <c>/P</c> permission mask, same
    /// <c>/EncryptMetadata</c> choice. Returns <c>null</c> when the source
    /// was not encrypted — so <c>doc.Save(path, doc.GetReEncryptionOptions(pw))</c>
    /// is always safe: unencrypted sources stay unencrypted.
    /// </summary>
    /// <remarks>
    /// Algorithm mapping: V=5 R=6 sources round-trip as
    /// <see cref="PdfEncryptionAlgorithm.Aes256"/>; V=4 R=4 AESV2 sources as
    /// <see cref="PdfEncryptionAlgorithm.Aes128"/>. RC4 variants and an
    /// unparseable /Encrypt dictionary upgrade to AES-256 rather than
    /// downgrading protection, unless that would lose a password.
    ///
    /// Both passwords stay as they were, also the one that is not known (#2779,
    /// #2967). For that, RC4 with 128 bits becomes AES-128, whose owner entry is
    /// the same, and R=5 stays R=5. RC4 with a shorter key has no such successor:
    /// a file that opens without a password keeps it, as its encryption hides
    /// nothing, and one that asks for a password gets AES-256 and
    /// <paramref name="userPassword"/> as its owner's password.
    /// </remarks>
    /// <param name="userPassword">The password the document was opened with, the user's or the owner's.</param>
    public PdfEncryptionOptions? GetReEncryptionOptions(string? userPassword)
        => GetReEncryptionOptions(userPassword, keepUnknownOwner: true);

    /// <param name="userPassword">The password the document was opened with, the user's or the owner's.</param>
    /// <param name="keepUnknownOwner">False for a file made of several, which have an owner each: its owner's
    /// password is then <paramref name="userPassword"/> unless the document was opened with the owner's.</param>
    internal PdfEncryptionOptions? GetReEncryptionOptions(string? userPassword, bool keepUnknownOwner)
    {
        if (!IsEncrypted)
            return null;

        var securityHandler = SecurityHandler;
        var kept = keepUnknownOwner || OpenedWithOwnerPassword ? securityHandler?.KeptPasswords : null;
        var algorithm = securityHandler switch
        {
            _ when kept is KeptPasswords.OwnerEntry { StaysRc4: false } => PdfEncryptionAlgorithm.Aes128,
            { V: 5, R: 6 } => PdfEncryptionAlgorithm.Aes256,
            { V: 4, R: 4, UsesAes: true } => PdfEncryptionAlgorithm.Aes128,
            _ => PdfEncryptionAlgorithm.Aes256,
        };

        return new PdfEncryptionOptions
        {
            UserPassword = securityHandler?.RecoveredUserPassword is { } recovered ? PasswordText(recovered) : userPassword,
            OwnerPassword = userPassword,
            Permissions = Permissions.RawValue,
            EncryptMetadata = EncryptMetadata,
            Algorithm = algorithm,
            KeptPasswords = kept,
        };
    }

    /// <summary>
    /// The text of a password from a file up to R=4. Writers use UTF-8 or PDFDocEncoding without saying
    /// which, and bytes past ASCII that are valid UTF-8 are hardly ever anything else.
    /// </summary>
    private static string PasswordText(byte[] password)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(password);
        }
        catch (DecoderFallbackException)
        {
            return new PdfString(password).Value;
        }
    }

    /// <summary>
    /// The source's <c>/EncryptMetadata</c> value: <c>true</c> when the source was
    /// unencrypted or the key is absent (the ISO 32000-2 Table 21 default). A save
    /// that changes only the passwords carries it, as it carries <see cref="Permissions"/>
    /// (#2085).
    /// </summary>
    internal bool EncryptMetadata => SecurityHandler?.EncryptMetadata ?? true;

    /// <summary>What decrypts the document, or null when it is not encrypted or could not be unlocked.</summary>
    internal PdfStandardSecurityHandler? SecurityHandler => SaveLifecycle.SecurityHandler;

    /// <summary>
    /// Save the document to a stream. Writes an unencrypted file — even when
    /// the source was opened encrypted (see <see cref="IsEncrypted"/>). To
    /// keep an encrypted source encrypted, pass
    /// <see cref="GetReEncryptionOptions"/>'s result to
    /// <see cref="Save(Stream, PdfEncryptionOptions?)"/> (#643).
    /// The plaintext default is deliberate: dozens of flows (rendering,
    /// splitting, extraction) rely on "save = decrypt" being explicit, so
    /// nothing re-encrypts by surprise.
    /// </summary>
    public void Save(Stream outputStream) => Save(outputStream, encryptionOptions: null);

    /// <summary>
    /// Save the document to a stream, optionally encrypting the output with
    /// the PDF Standard Security Handler. <paramref name="encryptionOptions"/>
    /// of <c>null</c> writes plaintext (identical to <see cref="Save(Stream)"/>).
    /// Combine with <see cref="GetReEncryptionOptions"/> to preserve an
    /// encrypted source's protection across a redact/edit round-trip (#643).
    /// </summary>
    public void Save(Stream outputStream, PdfEncryptionOptions? encryptionOptions)
    {
        var writer = new PdfDocumentWriter(this, encryptionOptions);
        writer.Write(outputStream);
    }

    /// <summary>
    /// Save the document to a byte array. Plaintext output — see
    /// <see cref="Save(Stream)"/>'s remarks.
    /// </summary>
    public byte[] SaveToBytes() => SaveToBytes(encryptionOptions: null);

    /// <summary>
    /// Save the document to a byte array, optionally encrypted — see
    /// <see cref="Save(Stream, PdfEncryptionOptions?)"/>.
    /// </summary>
    public byte[] SaveToBytes(PdfEncryptionOptions? encryptionOptions)
    {
        using var ms = new MemoryStream();
        Save(ms, encryptionOptions);
        return ms.ToArray();
    }

    /// <summary>
    /// The document for a private copy that nobody keeps, such as the one that is printed. Attachments that
    /// need a password that was not given are empty in it, where every other save refuses (#2742).
    /// </summary>
    internal byte[] SaveToBytesWithoutLockedAttachments()
    {
        using var ms = new MemoryStream();
        new PdfDocumentWriter(this) { EmptyLockedAttachments = true }.Write(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Save the document to a file. Plaintext output — see
    /// <see cref="Save(Stream)"/>'s remarks.
    /// </summary>
    public void Save(string path) => Save(path, encryptionOptions: null);

    /// <summary>
    /// Save the document to a file, optionally encrypted — see
    /// <see cref="Save(Stream, PdfEncryptionOptions?)"/>.
    /// </summary>
    public void Save(string path, PdfEncryptionOptions? encryptionOptions)
    {
        // Sibling temp + rename (AtomicFileReplace): the target is never
        // truncated, which matters when the document is being read from that
        // same path — the GUI's current document is (#1567). Saving back onto
        // that file is refused if another program replaced or rewrote it since
        // it was opened or last saved (#1683).
        var saved = AtomicFileReplace.Write(
            path, stream => Save(stream, encryptionOptions), expected: SourceFileState);
        if (SourceFileState is { } source && source.IsSameFileAs(saved.FullPath))
            SourceFileState = saved;
    }

    /// <summary>
    /// The on-disk state of the file this document reads from, as of the open
    /// or this document's last save onto it; null when it was not opened from
    /// a file (#1683). An undo that goes back past a save sets it: the document from before the
    /// save is then the one that writes over the file the save wrote (#2617).
    /// </summary>
    internal OnDiskFileState? SourceFileState { get; set; }
}
