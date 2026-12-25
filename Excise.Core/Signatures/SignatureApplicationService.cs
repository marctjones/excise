using Org.BouncyCastle.Cms;
using Excise.Core.Document;
using Excise.Core.IO;
using Excise.Core.Primitives;
using Excise.Core.Writing;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace Excise.Core.Signatures;

/// <summary>
/// Options controlling how a signature is applied by
/// <see cref="SignatureApplicationService"/>.
/// </summary>
public sealed class SignatureApplicationOptions
{
    internal const string DefaultFieldName = "Signature1";

    /// <summary>
    /// Name of the signature field to sign. If a field with this name already
    /// exists (authored earlier via <c>AddSignatureField</c>) and is unsigned,
    /// it is signed in place; otherwise a new invisible signature field with
    /// this name is created. Default: <c>Signature1</c>.
    /// </summary>
    public string FieldName { get; init; } = DefaultFieldName;

    /// <summary>Optional signing reason (<c>/Reason</c>).</summary>
    public string? Reason { get; init; }

    /// <summary>Optional signing location (<c>/Location</c>).</summary>
    public string? Location { get; init; }

    /// <summary>Optional contact info (<c>/ContactInfo</c>).</summary>
    public string? ContactInfo { get; init; }

    /// <summary>
    /// Human-readable signer name (<c>/Name</c>). Defaults to the signing
    /// certificate's subject common name.
    /// </summary>
    public string? SignerName { get; init; }

    /// <summary>
    /// Signing time recorded in the signature dictionary (<c>/M</c>). Defaults
    /// to the current UTC time. The CMS signed attributes carry their own
    /// signingTime added by BouncyCastle.
    /// </summary>
    public DateTimeOffset? SigningTime { get; init; }

    /// <summary>
    /// Allow no changes after this signature (#2663): nobody can sign again or fill in a field without breaking
    /// it. The signature field gets a <c>/Lock</c> over all fields with <c>/P 1</c> (ISO 32000-2 Table 236),
    /// in place of one it may have.
    /// </summary>
    public bool LockDocument { get; init; }

    /// <summary>
    /// Bytes reserved for the DER-encoded CMS signature in <c>/Contents</c>.
    /// The hole is written before the signature exists (two-pass ByteRange),
    /// so it must be large enough for the final CMS structure including all
    /// embedded certificates. More is reserved when the certificates are too large for it.
    /// </summary>
    public int SignatureCapacityBytes { get; init; } = 8192;

    /// <summary>
    /// Additional certificates (e.g. intermediates for a locally-held chain)
    /// to embed in the CMS bundle so verifiers can build the chain offline.
    /// </summary>
    public IReadOnlyList<X509Certificate2>? AdditionalCertificates { get; init; }

    /// <summary>Where a new signature field shows, as a 1-based page and its rectangle; null for nowhere (#2557).</summary>
    internal (int PageNumber, PdfRectangle Rect)? Place { get; init; }

    /// <summary>
    /// Draws the box for a width and height as the reader sees them; null from it draws nothing. Without
    /// this the box has <see cref="SignatureAppearanceAuthoring"/>'s lines of text.
    /// </summary>
    internal Func<PdfDocument, double, double, PdfStream?>? DrawBox { get; init; }
}

/// <summary>
/// Applies a PKCS#7/CMS detached digital signature (<c>/Filter /Adobe.PPKLite</c>,
/// <c>/SubFilter /adbe.pkcs7.detached</c>) to a PDF document using a self-signed
/// or locally-held certificate. No CA account, no external API, no network —
/// the deliberate constraint of issue #623.
///
/// <para><b>Two-pass ByteRange strategy.</b> The signature covers the whole
/// file except the <c>/Contents</c> hex string itself, so the file must be
/// fully serialized before the signature can be computed, yet the signature
/// must live inside that same file. The service therefore:</para>
/// <list type="number">
///   <item>writes the signature dictionary with a zero-filled fixed-capacity
///     <c>/Contents</c> hex placeholder and a fixed-width <c>/ByteRange</c>
///     placeholder (<c>[0 1000000000 1000000000 1000000000]</c> — each number
///     exactly 10 digits);</item>
///   <item>writes the file and locates the placeholder hex hole
///     (offset of <c>&lt;</c> … offset just past <c>&gt;</c>);</item>
///   <item>patches the real ByteRange values in place, zero-padded to 10
///     digits so no byte offset in the file shifts;</item>
///   <item>digests the two signed ranges (everything before <c>&lt;</c> and
///     everything after <c>&gt;</c>), produces the detached CMS SignedData with
///     BouncyCastle, and backfills its hex into the hole (remaining capacity
///     stays <c>0</c>, i.e. trailing zero bytes after the DER — trimmed by
///     verifiers).</item>
/// </list>
///
/// <para>The output verifies through <see cref="SignatureVerificationService"/>
/// (#466), which is an independent implementation of ByteRange + CMS checking
/// and serves as the round-trip oracle in tests. A self-signed signer verifies
/// as cryptographically valid but untrusted — the correct, expected result.</para>
///
/// <para><b>First and later signatures.</b> The first signature of a file goes through the normal
/// save. A file that already has one is added to instead (<see cref="PdfIncrementalUpdate"/>), so the
/// signatures in it stay valid (#2592); only <see cref="SignFile"/> can do that, because the bytes to
/// keep are the ones on disk. Timestamping (RFC3161) and LTV remain out of scope per #623; a visible
/// appearance (<c>/AP /N</c>) is baked onto the widget when its <c>/Rect</c> has non-zero area; see
/// <see cref="SignatureAppearanceAuthoring"/>.</para>
/// </summary>
public class SignatureApplicationService
{
    // Placeholder ByteRange as serialized by PdfObjectWriter: each of the
    // three non-zero entries is exactly 10 digits so the real values can be
    // patched in as zero-padded 10-digit numbers without moving any byte.
    // BuildSignatureDictionary puts /Contents right after it.
    private const long ByteRangePlaceholderValue = 1000000000;
    private const string PlaceholderStart =
        "/ByteRange [0 1000000000 1000000000 1000000000] /Contents <";

    private readonly Action<string>? _diagnostics;

    /// <param name="diagnostics">Optional sink for progress messages.</param>
    public SignatureApplicationService(Action<string>? diagnostics = null)
    {
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// Sign <paramref name="document"/> with <paramref name="certificate"/>
    /// (which must carry an accessible RSA or ECDSA private key) and return
    /// the signed file bytes. The in-memory document is mutated (signature
    /// field + signature dictionary are added), but only the returned bytes
    /// constitute the signed file — re-saving the document produces a fresh
    /// serialization whose placeholder is unsigned. A document that is already
    /// signed is refused: writing it again would break the signatures in it.
    /// </summary>
    public byte[] SignDocument(
        PdfDocument document,
        X509Certificate2 certificate,
        SignatureApplicationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(certificate);
        options = Checked(options);
        GuardNotEncrypted(document);
        GuardNoExistingSignedSignature(document);

        using var file = new MemoryStream();
        WriteFirstSignature(document, file, certificate, options);
        return file.ToArray();
    }

    /// <summary>
    /// Sign the file at <paramref name="inputPath"/> and write the signed file to
    /// <paramref name="outputPath"/>. A file that is already signed is added to, so its first part is
    /// the input byte for byte and the signatures in it stay valid (#2592); a signature those do not
    /// allow is refused (#2560). Nothing is left at <paramref name="outputPath"/> when signing fails.
    /// </summary>
    public void SignFile(
        string inputPath,
        string outputPath,
        X509Certificate2 certificate,
        SignatureApplicationOptions? options = null) =>
        SignFile(inputPath, outputPath, certificate, options, answers: null);

    /// <param name="answers">Answers typed into a signed form and not saved: added together with the signature (#2593).</param>
    internal void SignFile(
        string inputPath,
        string outputPath,
        X509Certificate2 certificate,
        SignatureApplicationOptions? options,
        FormAnswers? answers)
    {
        ArgumentException.ThrowIfNullOrEmpty(inputPath);
        ArgumentException.ThrowIfNullOrEmpty(outputPath);
        ArgumentNullException.ThrowIfNull(certificate);
        options = Checked(options);

        using (var document = PdfDocument.Open(inputPath))
        {
            GuardNotEncrypted(document);
            if (!SignedFieldDetector.HasSignedField(document))
            {
                AtomicFileReplace.Write(outputPath, file => WriteFirstSignature(document, file, certificate, options));
                return;
            }
        }

        using var update = PdfIncrementalUpdate.Open(OpenShared(inputPath));
        if (SigningRules.For(update.Document).RefusalToSign(options.FieldName) is { } refusal)
            throw new InvalidOperationException(refusal);
        answers?.AddTo(update);
        AtomicFileReplace.Write(outputPath, file => AddSignature(update, file, certificate, options));
    }

    /// <summary>
    /// The room kept for the signature: what was asked for, or more when the certificates need it. Besides
    /// them the signature holds the signer's issuer name again, the signed attributes and the signature value.
    /// </summary>
    private static int Capacity(X509Certificate2 certificate, SignatureApplicationOptions options) => Math.Max(
        options.SignatureCapacityBytes,
        4096 + 2 * certificate.RawData.Length + (options.AdditionalCertificates?.Sum(c => c.RawData.Length + 16) ?? 0));

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static SignatureApplicationOptions Checked(SignatureApplicationOptions? options)
    {
        options ??= new SignatureApplicationOptions();
        if (options.SignatureCapacityBytes < 2048)
        {
            throw new ArgumentException(
                "SignatureCapacityBytes must be at least 2048 to hold a CMS SignedData structure.",
                nameof(options));
        }
        return options;
    }

    // Fail closed on encrypted sources: signing serializes via the plain
    // (plaintext-by-design) save path, which would silently strip the
    // document's protection — the exact loss #638/#641 exist to prevent.
    // Signing while preserving encryption needs writer support for an
    // unencrypted /Contents inside an otherwise-encrypted file (spec
    // §7.6.2) and is a follow-up on #623.
    private static void GuardNotEncrypted(PdfDocument document)
    {
        if (document.IsEncrypted)
        {
            throw new InvalidOperationException(
                "Signing an encrypted document is not supported yet: the signed file would be " +
                "written without its encryption. Remove protection explicitly first if that is " +
                "intended (issue #623).");
        }
    }

    private void WriteFirstSignature(
        PdfDocument document, Stream file, X509Certificate2 certificate, SignatureApplicationOptions options)
    {
        // Opened first, so a certificate without a usable private key fails before the document is mutated.
        using var key = new SigningKey(certificate);
        PlaceSignature(document, certificate, options, changed: static _ => { });
        document.Save(file);
        FillInSignature(file, searchFrom: 0, certificate, key, options);
    }

    private void AddSignature(
        PdfIncrementalUpdate update, Stream file, X509Certificate2 certificate, SignatureApplicationOptions options)
    {
        using var key = new SigningKey(certificate);
        PlaceSignature(update.Document, certificate, options, update.Include);
        var kept = update.WriteTo(file);
        FillInSignature(file, kept, certificate, key, options);
    }

    /// <summary>
    /// Put the signature, with placeholders, into its field.
    /// </summary>
    /// <param name="changed">Told every existing object that was changed.</param>
    private void PlaceSignature(
        PdfDocument document, X509Certificate2 certificate, SignatureApplicationOptions options, Action<PdfObject> changed)
    {
        var signingTime = options.SigningTime ?? DateTimeOffset.UtcNow;
        var signerName = ResolveSignerName(options, certificate);

        var field = FindOrCreateSignatureField(document, options, changed);
        if (options.LockDocument)
        {
            var wholeDocument = new PdfDictionary();
            wholeDocument.SetName("Type", "SigFieldLock");
            wholeDocument.SetName("Action", "All");
            wholeDocument.SetInt("P", 1);
            field["Lock"] = wholeDocument;
        }
        foreach (var locked in SigningRules.FieldsLockedBySigning(document, field))
            MakeReadOnly(document, locked, changed);
        var signature = BuildSignatureDictionary(options, Capacity(certificate, options), signerName, signingTime);
        if (FieldLockReference(document, field) is { } reference)
            signature["Reference"] = new PdfArray(reference);
        field["V"] = document.AddIndirectObject(signature);
        changed(field);
        SetSigFlags(document, changed);

        // Visible signature appearance (#623, last bullet): a baked /AP /N
        // is only added when the widget's /Rect has non-zero area. A
        // zero-size /Rect (the default for a freshly-created field, see
        // FindOrCreateSignatureField) stays invisible — still a fully valid
        // signature. See SignatureAppearanceAuthoring for the appearance
        // stream itself; it mirrors PdfAnnotationAuthoring's baked-appearance
        // pattern (#626) and does not touch the CMS/ByteRange machinery below.
        var existing = document.GetAcroForm()?.FindField(options.FieldName);
        foreach (var widget in WidgetsOf(document, field))
        {
            var index = existing?.WidgetDictionaries.ToList().IndexOf(widget) ?? -1;
            var pageNumber = (index >= 0 ? existing!.WidgetPageNumbers[index] : null) ?? options.Place?.PageNumber ?? 1;
            if (SignatureAppearanceAuthoring.ApplyVisibleAppearance(
                document, widget, document.GetPage(pageNumber).Rotation,
                options.DrawBox ?? ((d, width, height) => SignatureAppearanceAuthoring.BuildAppearanceStream(
                    d, new PdfRectangle(0, 0, width, height), BuildAppearanceLines(options, signerName, signingTime)))))
                changed(widget);
        }

        _diagnostics?.Invoke($"Signing document as {certificate.Subject} into field {options.FieldName}");
    }

    /// <summary>Locate the hole, fix the ByteRange in place, digest, sign, backfill.</summary>
    private void FillInSignature(
        Stream file, long searchFrom, X509Certificate2 certificate, SigningKey key, SignatureApplicationOptions options)
    {
        var (holeStart, holeEnd) = LocateHole(file, searchFrom, Capacity(certificate, options));
        PatchByteRange(file, holeStart, holeEnd);

        var signed = new SignedByteRanges(file, CancellationToken.None, (0, holeStart), (holeEnd, file.Length - holeEnd));
        var cmsSignature = CreateDetachedCmsSignature(signed, certificate, key, options.AdditionalCertificates);
        BackfillContents(file, holeStart, holeEnd, cmsSignature);
        file.Position = file.Length;

        _diagnostics?.Invoke($"Applied {cmsSignature.Length}-byte CMS signature; ByteRange [0 {holeStart} {holeEnd} {file.Length - holeEnd}] over {file.Length} bytes");
    }

    // ── field / dictionary construction ─────────────────────────────────────

    /// <summary>A full-rewrite save invalidates any signature already in the file (#623).</summary>
    private static void GuardNoExistingSignedSignature(PdfDocument document)
    {
        if (SignedFieldDetector.HasSignedField(document))
        {
            throw new InvalidOperationException(
                "Document already contains a signed signature field. Writing it again would " +
                "invalidate that signature; sign the file on disk instead (SignFile).");
        }
    }

    private static PdfDictionary FindOrCreateSignatureField(
        PdfDocument document, SignatureApplicationOptions options, Action<PdfObject> changed)
    {
        var fieldName = options.FieldName;
        var existing = document.GetAcroForm()?.FindField(fieldName);
        if (existing != null)
        {
            if (existing.FieldType != PdfFieldType.Signature)
            {
                throw new InvalidOperationException(
                    $"Field '{fieldName}' exists but is a {existing.FieldType} field, not a signature field.");
            }

            if (existing.RawDictionary.GetOptional("V") != null)
            {
                throw new InvalidOperationException(
                    $"Signature field '{fieldName}' is already signed.");
            }

            return existing.RawDictionary;
        }

        // No such field: a new one, invisible on page 1 unless it has a place.
        var (pageNumber, rect) = options.Place ?? (1, new PdfRectangle(0, 0, 0, 0));
        return AddField(document, fieldName, pageNumber, rect.Normalize(), changed);
    }

    /// <summary>
    /// A new signature field, one dictionary with its widget. Only the lists it goes into change: a
    /// signed file's form is not otherwise touched, as <c>AddSignatureField</c> would by giving it
    /// default fonts.
    /// </summary>
    private static PdfDictionary AddField(
        PdfDocument document, string fieldName, int pageNumber, PdfRectangle rect, Action<PdfObject> changed)
    {
        var field = new PdfDictionary();
        field.SetName("Type", "Annot");
        field.SetName("Subtype", "Widget");
        field.SetName("FT", "Sig");
        field.SetString("T", fieldName);
        // Print, and Locked: a signed box is not to be moved (§12.5.3).
        field.SetInt("F", 4 | 128);
        field["Rect"] = PdfArray.FromRectangle(rect.Left, rect.Bottom, rect.Right, rect.Top);
        if (document.GetPageReference(pageNumber) is { } page)
            field["P"] = page;
        var reference = document.AddIndirectObject(field);

        AppendTo(document, document.GetPage(pageNumber).Dictionary, "Annots", reference, changed);

        if (AcroForm(document) is { } form)
        {
            AppendTo(document, form, "Fields", reference, document.FindObjectNumber(form) != null ? changed : _ => changed(document.Catalog));
        }
        else
        {
            document.Catalog["AcroForm"] = new PdfDictionary { ["Fields"] = new PdfArray(reference) };
            changed(document.Catalog);
        }
        return field;
    }

    /// <summary>Add to a list that may be missing, inside <paramref name="owner"/> or an object of its own.</summary>
    private static void AppendTo(
        PdfDocument document, PdfDictionary owner, string key, PdfReference item, Action<PdfObject> changed)
    {
        if (document.Resolve(owner.GetOptional(key) ?? PdfNull.Instance) is PdfArray list)
        {
            list.Add(item);
            if (owner[key] is PdfReference)
            {
                changed(list);
                return;
            }
            owner[key] = list;   // marks the owner modified
        }
        else
        {
            owner[key] = new PdfArray(item);
        }
        changed(owner);
    }

    /// <summary>The boxes of a field: itself, or its kids (§12.7.4.1).</summary>
    private static IEnumerable<PdfDictionary> WidgetsOf(PdfDocument document, PdfDictionary field)
    {
        if (document.Resolve(field.GetOptional("Kids") ?? PdfNull.Instance) is not PdfArray { Count: > 0 } kids)
            return [field];
        return kids.Select(document.Resolve).OfType<PdfDictionary>().ToList();
    }

    private static PdfDictionary? AcroForm(PdfDocument document) =>
        document.Resolve(document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) as PdfDictionary;

    private static PdfDictionary BuildSignatureDictionary(
        SignatureApplicationOptions options,
        int capacityBytes,
        string? signerName,
        DateTimeOffset signingTime)
    {
        var signature = new PdfDictionary();
        signature.SetName("Type", "Sig");
        signature.SetName("Filter", "Adobe.PPKLite");
        signature.SetName("SubFilter", "adbe.pkcs7.detached");

        // Fixed-width placeholders — see the class remarks for why the exact
        // serialized width matters. The two stay next to each other: PlaceholderStart.
        var byteRange = new PdfArray();
        byteRange.Add((PdfObject)new PdfInteger(0));
        byteRange.Add((PdfObject)new PdfInteger(ByteRangePlaceholderValue));
        byteRange.Add((PdfObject)new PdfInteger(ByteRangePlaceholderValue));
        byteRange.Add((PdfObject)new PdfInteger(ByteRangePlaceholderValue));
        signature["ByteRange"] = byteRange;
        signature["Contents"] = new PdfString(new byte[capacityBytes], isHex: true);

        if (!string.IsNullOrEmpty(signerName))
        {
            signature.SetString("Name", signerName);
        }

        if (!string.IsNullOrEmpty(options.Reason))
        {
            signature.SetString("Reason", options.Reason);
        }

        if (!string.IsNullOrEmpty(options.Location))
        {
            signature.SetString("Location", options.Location);
        }

        if (!string.IsNullOrEmpty(options.ContactInfo))
        {
            signature.SetString("ContactInfo", options.ContactInfo);
        }

        signature.SetString("M", PdfDate.Format(signingTime));
        return signature;
    }

    /// <summary>
    /// Set ReadOnly (Table 227), as Acrobat does, so that readers which do not look at the lock do not let
    /// anyone change the answer and break the signature (#2616). Part of what is signed, not a later change.
    /// </summary>
    private static void MakeReadOnly(PdfDocument document, PdfDictionary field, Action<PdfObject> changed)
    {
        const int readOnly = 1;
        var flags = InheritedFlags(document, field);
        // A field without an object of its own cannot be added to the end of a file; the lock still covers it.
        if ((flags & readOnly) != 0 || document.FindObjectNumber(field) == null)
            return;
        field.SetInt("Ff", flags | readOnly);
        changed(field);
    }

    /// <summary><c>/Ff</c> is inheritable (Table 226): the nearest one counts.</summary>
    private static int InheritedFlags(PdfDocument document, PdfDictionary field)
    {
        PdfDictionary? node = field;
        for (var depth = 0; node != null && depth < 64; depth++)
        {
            if (node.ContainsKey("Ff"))
                return node.GetInt("Ff", 0);
            node = document.Resolve(node.GetOptional("Parent") ?? PdfNull.Instance) as PdfDictionary;
        }
        return 0;
    }

    /// <summary>
    /// What the field's <c>/Lock</c> locks, as the signature reference that "shall be created" on signing
    /// (ISO 32000-2 §12.8.2.4); null without a usable lock. Acrobat calls the signature invalid when it is
    /// missing (#2616). Everything in it is direct, as §12.8.2.4 asks, except <c>/Data</c>.
    /// </summary>
    private static PdfDictionary? FieldLockReference(PdfDocument document, PdfDictionary field)
    {
        if (document.Resolve(field.GetOptional("Lock") ?? PdfNull.Instance) is not PdfDictionary fieldLock
            || document.Resolve(fieldLock.GetOptional("Action") ?? PdfNull.Instance) is not PdfName { Value: "All" or "Include" or "Exclude" } action)
            return null;

        var parameters = new PdfDictionary();
        parameters.SetName("Type", "TransformParams");
        parameters.SetName("Action", action.Value);
        if (document.Resolve(fieldLock.GetOptional("Fields") ?? PdfNull.Instance) is PdfArray fields)
        {
            var names = new PdfArray();
            foreach (var name in fields.Select(document.Resolve).OfType<PdfString>())
                names.Add((PdfObject)new PdfString(name.Bytes, name.IsHex));
            parameters["Fields"] = names;
        }
        // Table 258 has no P, but Acrobat copies the lock's here when it signs (pdf-association/pdf-issues#61).
        if (document.Resolve(fieldLock.GetOptional("P") ?? PdfNull.Instance) is PdfInteger { Value: >= 1 and <= 3 } permission)
            parameters.SetInt("P", (int)permission.Value);
        parameters.SetName("V", "1.2");

        var reference = new PdfDictionary();
        reference.SetName("Type", "SigRef");
        reference.SetName("TransformMethod", "FieldMDP");
        reference["TransformParams"] = parameters;
        reference.SetName("DigestMethod", "SHA256");
        if (document.Trailer.GetOptional("Root") is PdfReference catalog)
            reference["Data"] = catalog;
        return reference;
    }

    /// <summary>
    /// Resolve the human-readable signer name used both in the signature
    /// dictionary's <c>/Name</c> and in the visible appearance text.
    /// </summary>
    private static string? ResolveSignerName(SignatureApplicationOptions options, X509Certificate2 certificate) =>
        options.SignerName ?? certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);

    /// <summary>
    /// Build the text lines drawn into the visible signature appearance
    /// (see <see cref="SignatureAppearanceAuthoring"/>): signer identity,
    /// date, and any optional reason/location the caller supplied.
    /// </summary>
    private static IReadOnlyList<string> BuildAppearanceLines(
        SignatureApplicationOptions options, string? signerName, DateTimeOffset signingTime)
    {
        var lines = new List<string>
        {
            string.IsNullOrEmpty(signerName)
                ? "Digitally signed"
                : $"Digitally signed by {signerName}",
            $"Date: {signingTime:yyyy-MM-dd HH:mm:ss zzz}"
        };

        if (!string.IsNullOrEmpty(options.Reason))
        {
            lines.Add($"Reason: {options.Reason}");
        }

        if (!string.IsNullOrEmpty(options.Location))
        {
            lines.Add($"Location: {options.Location}");
        }

        return lines;
    }

    private static void SetSigFlags(PdfDocument document, Action<PdfObject> changed)
    {
        // /SigFlags 3 = SignaturesExist | AppendOnly (PDF spec §12.7.2).
        if (AcroForm(document) is not { } form || form.GetInt("SigFlags", 0) == 3)
            return;
        form.SetInt("SigFlags", 3);
        if (document.FindObjectNumber(form) != null)
        {
            changed(form);
            return;
        }
        document.Catalog["AcroForm"] = form;   // marks the catalog modified
        changed(document.Catalog);
    }

    // ── two-pass byte patching ──────────────────────────────────────────────

    /// <summary>
    /// Locate the zero-filled <c>/Contents</c> placeholder in the written file, from
    /// <paramref name="searchFrom"/> on. Returns the offset of <c>&lt;</c> and the offset just past
    /// <c>&gt;</c> — exactly the excluded gap the ByteRange must describe.
    /// </summary>
    private static (long HoleStart, long HoleEnd) LocateHole(Stream file, long searchFrom, int capacityBytes)
    {
        var pattern = Encoding.ASCII.GetBytes(PlaceholderStart + new string('0', capacityBytes * 2) + ">");
        var found = Find(file, pattern, searchFrom);
        if (found < 0)
        {
            throw new InvalidOperationException(
                "Serialized document does not contain the signature placeholder. " +
                "The writer's dictionary serialization may have changed shape.");
        }

        if (Find(file, pattern, found + 1) >= 0)
        {
            throw new InvalidOperationException(
                "Serialized document contains more than one signature placeholder; " +
                "cannot determine which signature dictionary to sign.");
        }

        return (found + PlaceholderStart.Length - 1, found + pattern.Length);
    }

    /// <summary>
    /// Overwrite the placeholder ByteRange with the real offsets, zero-padded
    /// to the same 10-digit width so the file length and every offset in it
    /// are unchanged (leading zeros are valid PDF integer syntax).
    /// </summary>
    private static void PatchByteRange(Stream file, long holeStart, long holeEnd)
    {
        var patched = string.Create(CultureInfo.InvariantCulture,
            $"/ByteRange [0 {holeStart:D10} {holeEnd:D10} {file.Length - holeEnd:D10}] /Contents <");
        if (patched.Length != PlaceholderStart.Length)
        {
            throw new InvalidOperationException(
                "ByteRange values exceed the reserved 10-digit width; file too large to sign in place.");
        }

        file.Position = holeStart + 1 - patched.Length;
        file.Write(Encoding.ASCII.GetBytes(patched));
    }

    private static void BackfillContents(Stream file, long holeStart, long holeEnd, byte[] cmsSignature)
    {
        var capacityHexChars = holeEnd - holeStart - 2;
        var signatureHex = Convert.ToHexString(cmsSignature);
        if (signatureHex.Length > capacityHexChars)
        {
            throw new InvalidOperationException(
                $"CMS signature ({cmsSignature.Length} bytes) exceeds the reserved /Contents capacity " +
                $"({capacityHexChars / 2} bytes). Increase SignatureApplicationOptions.SignatureCapacityBytes.");
        }

        // The rest of the hole stays '0' — trailing zero bytes after the DER
        // structure, which verifiers trim (the reserved capacity is fixed, so
        // the hex string keeps its exact serialized width).
        file.Position = holeStart + 1;
        file.Write(Encoding.ASCII.GetBytes(signatureHex));
    }

    /// <summary>The first place <paramref name="needle"/> starts at or after <paramref name="from"/>; -1 for none.</summary>
    private static long Find(Stream file, byte[] needle, long from)
    {
        var buffer = new byte[Math.Max(1 << 20, needle.Length * 2)];
        var kept = 0;
        file.Position = from;
        while (true)
        {
            var read = file.ReadAtLeast(buffer.AsSpan(kept), buffer.Length - kept, throwOnEndOfStream: false);
            var filled = kept + read;
            var index = buffer.AsSpan(0, filled).IndexOf(needle);
            if (index >= 0)
                return from + index;
            if (filled < buffer.Length)
                return -1;
            // Keep a tail long enough for a match that crosses the edge.
            kept = needle.Length - 1;
            buffer.AsSpan(filled - kept, kept).CopyTo(buffer);
            from += filled - kept;
        }
    }

    // ── CMS / identity conversion ───────────────────────────────────────────

    private static byte[] CreateDetachedCmsSignature(
        SignedByteRanges signedContent,
        X509Certificate2 certificate,
        SigningKey key,
        IReadOnlyList<X509Certificate2>? additionalCertificates)
    {
        var parser = new Org.BouncyCastle.X509.X509CertificateParser();
        var signer = parser.ReadCertificate(certificate.RawData);
        var signerInfoGenerator = new SignerInfoGeneratorBuilder()
            .Build(key, signer);

        var generator = new CmsSignedDataGenerator
        {
            // ISO 32000-1 12.8.3.3.1 / ISO 32000-2 12.8.3.3.1: the value of /Contents
            // "shall be a DER-encoded" PKCS#7 / CMS binary data object. BouncyCastle's
            // generator defaults to BER: its certificate and signerInfo SETs are BerSet,
            // which makes SignedData and the enclosing ContentInfo BerSequence, and the
            // object then starts `30 80` with indefinite length and an end-of-contents
            // marker. That is a spec violation, and it is what #1494 surfaced — an
            // indefinite-length object has no length header to read, so the verifier
            // could not tell where it ended inside the zero-padded /Contents value.
            UseDefiniteLength = true
        };
        generator.AddSignerInfoGenerator(signerInfoGenerator);
        generator.AddCertificate(signer);

        if (additionalCertificates != null)
        {
            foreach (var extra in additionalCertificates)
            {
                generator.AddCertificate(parser.ReadCertificate(extra.RawData));
            }
        }

        var cms = generator.Generate(signedContent, encapsulate: false);
        return cms.GetEncoded(Org.BouncyCastle.Asn1.Asn1Encodable.Der);
    }
}
