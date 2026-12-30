using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

using Excise.Rendering.Verification;

namespace Excise.ReferenceTools;

/// <summary>
/// What <c>qpdf --requires-password</c> reported about a file's password
/// status, mapped 1:1 from its documented exit codes (0/2/3; exit code 1 is
/// unused by qpdf for this flag). See
/// <see cref="QpdfReferenceTool.RequiresPassword"/>.
/// </summary>
/// <summary>
/// The normal appearance stream (<c>/AP /N</c>) an annotation points at, as
/// qpdf's own parser resolved it (#933) — the indirect reference followed, the
/// Form XObject's <c>/BBox</c> and <c>/Matrix</c> read from the target object.
///
/// <see cref="Matrix"/> is null when the form carries no <c>/Matrix</c>, which
/// §8.10.2 defines as the identity — the two are NOT distinguished here because
/// nothing downstream needs to.
/// </summary>
internal sealed record QpdfAppearance(
    double BBoxLeft,
    double BBoxBottom,
    double BBoxRight,
    double BBoxTop,
    IReadOnlyList<double>? Matrix)
{
    /// <summary>Width of the form's bounding box, corner order made irrelevant.</summary>
    public double BBoxWidth => Math.Abs(BBoxRight - BBoxLeft);

    /// <summary>Height of the form's bounding box, corner order made irrelevant.</summary>
    public double BBoxHeight => Math.Abs(BBoxTop - BBoxBottom);
}

/// <summary>
/// One annotation as qpdf's independent parser sees it (#933). Rect is
/// normalized so a comparison never fails merely because the two tools ordered
/// the corners differently.
///
/// The coordinate-bearing members (<see cref="QuadPoints"/>,
/// <see cref="Vertices"/>, <see cref="InkStrokes"/>, <see cref="LineEndpoints"/>)
/// are kept FLAT, in file order, exactly as the array appeared in the
/// dictionary. Reshaping them here would mean this class deciding what the
/// numbers mean, and a mis-grouping in that decision would then be invisible to
/// every caller — the oracle must report what it read, not an interpretation.
/// </summary>
internal sealed record QpdfAnnotation(
    string Subtype,
    double Left,
    double Bottom,
    double Right,
    double Top,
    int? VertexCount,
    int? InkStrokeCount,
    string? EndLineEnding,
    IReadOnlyList<double>? QuadPoints,
    string? Contents,
    IReadOnlyList<double>? Vertices,
    IReadOnlyList<IReadOnlyList<double>>? InkStrokes,
    IReadOnlyList<double>? LineEndpoints,
    QpdfAppearance? NormalAppearance);

/// <summary>
/// Why a <see cref="QpdfReferenceTool.FilteredStreamData"/> call produced (or
/// did not produce) bytes. The three outcomes are kept distinct ON PURPOSE:
/// collapsing them into a null return is exactly the #1527 failure mode, where
/// a check that could not run and a check that ran and was refused both read
/// as a harmless skip.
/// </summary>
internal enum QpdfStreamDataStatus
{
    /// <summary>qpdf decoded the stream; <see cref="QpdfFilteredStream.Bytes"/> holds the result.</summary>
    Ok,

    /// <summary>The qpdf CLI is not on PATH, or it timed out. A test should SKIP.</summary>
    ToolUnavailable,

    /// <summary>
    /// qpdf opened the file but would not decode that stream — its build has
    /// no decoder for the filter (CCITTFaxDecode, JBIG2Decode and JPXDecode are
    /// all refused by qpdf 12.3.2), or the object number names no stream. A
    /// test should FAIL: the fixture asked an oracle a question it cannot
    /// answer, which is a fixture-design error, not an environment gap.
    /// </summary>
    Refused,
}

/// <summary>
/// One AcroForm field widget as qpdf reads it (<see cref="QpdfReferenceTool.AcroFormWidgets"/>).
/// <see cref="Rect"/> is the widget's <c>/Rect</c> as written (four numbers, or empty).
/// </summary>
internal sealed record QpdfFieldWidget(
    string FullName,
    string FieldType,
    int FieldFlags,
    string? Value,
    int Page,
    int AnnotationFlags,
    double[] Rect,
    bool HasAction,
    bool HasAdditionalActions);

/// <summary>
/// The decoded bytes of one stream object as qpdf's own filter chain produced
/// them, with the outcome that produced them (#1527 — see
/// <see cref="QpdfStreamDataStatus"/>).
/// </summary>
/// <summary>See <see cref="QpdfReferenceTool.CertificationView"/> (#2024).</summary>
internal sealed record QpdfCertificationView(
    IReadOnlyList<string> PermsKeys,
    bool HasLegal,
    int? SigFlags,
    IReadOnlyList<string> SignatureObjects);

internal sealed record QpdfFilteredStream(QpdfStreamDataStatus Status, byte[] Bytes, string Diagnostics)
{
    /// <summary>True only when qpdf actually decoded the stream.</summary>
    public bool IsOk => Status == QpdfStreamDataStatus.Ok;
}

internal enum QpdfPasswordStatus
{
    /// <summary>Exit 0: a password, other than as supplied, is required — i.e. the supplied (or absent) password was REJECTED.</summary>
    PasswordRequired = 0,

    /// <summary>Exit 2: the file is not encrypted at all.</summary>
    NotEncrypted = 2,

    /// <summary>Exit 3: the file is encrypted, and the correct password (if any) has been supplied.</summary>
    PasswordCorrect = 3,
}

/// <summary>
/// Shells out to <c>qpdf</c> — an independent, non-excise oracle for PDF
/// structural validity and encryption metadata. Unlike the other tools in
/// this namespace (Ghostscript, mutool, pdfium, pdftocairo), qpdf has no
/// rasterizer: it cannot render a page to pixels, so it complements rather
/// than substitutes for <see cref="GhostscriptReferenceRenderer"/> /
/// <see cref="MutoolReferenceRenderer"/> in redaction/rendering
/// verification. Its value is specific: <c>--show-encryption</c> reports
/// the R/V value, key length, permission bits, and AES variant qpdf's own
/// independent parser found in a file's <c>/Encrypt</c> dictionary, and
/// <c>--check</c>/<c>--decrypt</c> confirm a reader other than excise can
/// actually open and validate what excise wrote — the same no-self-oracle
/// principle CLAUDE.md documents for redaction, applied to encryption.
///
/// Apache-2.0 licensed; invoked only as a subprocess (never linked), same
/// posture as the AGPL-licensed mutool CLI documented in
/// <see cref="MutoolReferenceRenderer"/>.
///
/// All methods return null (or false, for boolean queries) when qpdf isn't
/// available, so tests can degrade to Skipped rather than fail in
/// environments without it — matching every other tool in this namespace.
/// </summary>
internal static class QpdfReferenceTool
{
    private static readonly Lazy<bool> _available = new(() => ReferenceProcess.ExitsZero("qpdf", 5000, "--version"));

    /// <summary>True when the <c>qpdf</c> CLI is launchable on PATH.</summary>
    public static bool IsAvailable => _available.Value;

    /// <summary>
    /// Runs <c>qpdf --show-encryption</c> and returns its raw stdout: R/V,
    /// key length, permission bits (allowed/disallowed per capability),
    /// and stream/string/file encryption method (e.g. AESv3), all read by
    /// qpdf's own independent parser of the <c>/Encrypt</c> dictionary —
    /// not excise's. Returns null when qpdf is unavailable, the process
    /// doesn't exit within <paramref name="timeoutMs"/>, or it can't open
    /// the file at all (a wrong password on a file that still HAS a
    /// non-empty user password produces "Incorrect password supplied" on
    /// stderr but qpdf still reports what it can from the dictionary
    /// itself — that partial info is still returned, not treated as
    /// failure, since it's independently useful. Pass the correct
    /// password when you need qpdf to fully open the file rather than
    /// just parse the dictionary).
    /// </summary>
    public static string? ShowEncryption(string pdfPath, string? password = null, int timeoutMs = 15_000)
        => Run(BuildArgs("--show-encryption", pdfPath, password), timeoutMs)?.Output;

    /// <summary>
    /// Runs <c>qpdf --check</c> (structural validity, including
    /// encryption-aware checks) and returns (success, combined output).
    /// <paramref name="password"/> is required to fully check an
    /// encrypted file's cross-reference/object streams; without it qpdf
    /// can only confirm the file parses as encrypted.
    /// </summary>
    public static (bool Success, string Output)? Check(string pdfPath, string? password = null, int timeoutMs = 30_000)
    {
        var result = Run(BuildArgs("--check", pdfPath, password), timeoutMs);
        if (result == null) return null;
        // qpdf --check exits non-zero on warnings too, not just hard
        // errors — treat "no error-looking line" as the practical signal,
        // matching how callers actually want to use this (a stray warning
        // about, say, a non-standard xref stream shouldn't read as
        // "encryption is broken").
        var success = result.ExitCode == 0 || !result.Output.Contains("error:", StringComparison.OrdinalIgnoreCase);
        return (success, result.Output);
    }

    /// <summary>
    /// Page count according to qpdf's own parser (<c>--show-npages</c>).
    /// Returns null when qpdf is unavailable, times out, or the output is not
    /// a bare integer.
    ///
    /// This is the ONLY trustworthy independent page-count signal we have, and
    /// the reason it exists: <c>mutool draw</c> CLAMPS an out-of-range page to
    /// the last page and exits 0 (verified — asking for page 99999 of a 2-page
    /// file renders page 2 and succeeds). So "render pages until one fails" can
    /// never establish how many pages a file has, and any page-organization
    /// test built on that idea silently over-counts. Use this instead.
    /// </summary>
    public static int? PageCount(string pdfPath, string? password = null, int timeoutMs = 15_000)
    {
        var result = Run(BuildArgs("--show-npages", pdfPath, password), timeoutMs);
        if (result == null || result.ExitCode != 0) return null;
        return int.TryParse(result.Output.Trim(), out var n) ? n : null;
    }

    /// <summary>
    /// Silently tests whether qpdf's independent parser considers the file
    /// encrypted at all (<c>--is-encrypted</c>, exit code only — no
    /// stdout to parse). Returns null when qpdf is unavailable.
    /// </summary>
    public static bool? IsEncrypted(string pdfPath, int timeoutMs = 10_000)
    {
        var result = Run(new[] { "--is-encrypted", pdfPath }, timeoutMs);
        return result?.ExitCode == 0;
    }

    /// <summary>
    /// Runs <c>qpdf --requires-password</c> and maps its documented exit
    /// codes onto <see cref="QpdfPasswordStatus"/>. This — not
    /// <see cref="Check"/> — is the right primitive for asserting a wrong
    /// or missing password is REJECTED: qpdf 12's <c>--check</c> reports a
    /// wrong password as <c>"invalid password"</c> with no
    /// <c>"error:"</c> substring, so <see cref="Check"/>'s warning-tolerant
    /// success heuristic would read the rejection as success (verified
    /// against qpdf 12.3.2 while building the #644 gate).
    /// Returns null when qpdf is unavailable, times out, or exits with a
    /// code outside its documented 0/2/3 set.
    /// </summary>
    public static QpdfPasswordStatus? RequiresPassword(string pdfPath, string? password = null, int timeoutMs = 10_000)
    {
        var result = Run(BuildArgs("--requires-password", pdfPath, password), timeoutMs);
        return result?.ExitCode switch
        {
            0 => QpdfPasswordStatus.PasswordRequired,
            2 => QpdfPasswordStatus.NotEncrypted,
            3 => QpdfPasswordStatus.PasswordCorrect,
            _ => null,
        };
    }

    /// <summary>
    /// Decrypts <paramref name="pdfPath"/> to <paramref name="outputPath"/>
    /// using qpdf's own independent AES/RC4 implementation and key
    /// derivation — a successful decrypt is direct evidence the
    /// <c>/Encrypt</c> dictionary and per-object encryption excise wrote are
    /// spec-correct enough for a reader that isn't excise to derive the same
    /// key and recover the original bytes. Returns false (not an
    /// exception) on any failure so callers can assert on it directly.
    /// </summary>
    /// <param name="uncompressStreams">
    /// Also pass <c>--stream-data=uncompress</c> so every stream in the
    /// output is stored raw. Redaction-leak byte scans need this: without it
    /// a Flate-compressed content stream would hide a leaked secret from a
    /// substring search over the decrypted bytes (#643).
    /// </param>
    public static bool Decrypt(string pdfPath, string outputPath, string? password = null, int timeoutMs = 30_000,
        bool uncompressStreams = false)
    {
        var args = new System.Collections.Generic.List<string> { "--decrypt" };
        if (uncompressStreams) args.Add("--stream-data=uncompress");
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);
        args.Add(outputPath);

        var result = Run(args.ToArray(), timeoutMs);
        return result?.ExitCode == 0;
    }

    /// <summary>
    /// Uses qpdf's own (non-excise) writer to produce a V=4 R=4 AES-128
    /// encrypted file — the reverse-direction oracle for excise's R=4 reader.
    /// Where every other method in this class asks qpdf to validate
    /// something excise wrote, this asks excise to open something qpdf wrote:
    /// the only check that actually exercises excise's shared key-derivation
    /// helpers (<c>PdfStandardSecurityHandler.DeriveFileKey</c>,
    /// <c>ComputeObjectKey</c>, the R&gt;=3 RC4 chain) against an /O, /U,
    /// and per-object ciphertext excise had zero part in producing — a bug
    /// shared between excise's own encrypt and decrypt implementations of
    /// those helpers would not be caught by excise round-tripping its own
    /// output, but would be caught here. Returns false (not an exception)
    /// on any failure so callers can assert on it directly.
    /// </summary>
    public static bool EncryptR4(
        string inputPath, string outputPath, string userPassword, string ownerPassword, int timeoutMs = 30_000)
        => EncryptAes(inputPath, outputPath, userPassword, ownerPassword, keyBits: 128, cleartextMetadata: false, timeoutMs);

    /// <summary>
    /// qpdf's own writer with AES encryption: <paramref name="keyBits"/> 128 gives
    /// V=4 R=4 AESV2, 256 gives V=5 R=6 AESV3. <paramref name="cleartextMetadata"/>
    /// writes <c>/EncryptMetadata false</c> (#2085), so a test gets that flag from a
    /// producer that is not excise. False on any failure.
    /// </summary>
    public static bool EncryptAes(
        string inputPath, string outputPath, string userPassword, string ownerPassword,
        int keyBits, bool cleartextMetadata, int timeoutMs = 30_000)
    {
        var args = new System.Collections.Generic.List<string>
        {
            "--encrypt", userPassword, ownerPassword, keyBits.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        if (keyBits == 128) args.Add("--use-aes=y");
        if (cleartextMetadata) args.Add("--cleartext-metadata");
        args.AddRange(new[] { "--", inputPath, outputPath });
        var result = Run(args.ToArray(), timeoutMs);
        return result?.ExitCode == 0 && System.IO.File.Exists(outputPath);
    }

    /// <summary>
    /// The <c>/EncryptMetadata</c> value of the file's /Encrypt dictionary as qpdf
    /// reads it (#2085): <c>--show-object=trailer</c> for the /Encrypt reference, then
    /// <c>--show-object</c> on it. An absent key is <c>true</c>, the ISO 32000-2
    /// Table 21 default. <c>null</c> when qpdf fails or the file has no /Encrypt.
    /// <c>--show-encryption</c> and the JSON encrypt key do not report this flag.
    /// </summary>
    public static bool? EncryptMetadata(string pdfPath, string? password = null, int timeoutMs = 15_000)
    {
        var trailer = Run(BuildArgs("--show-object=trailer", pdfPath, password), timeoutMs);
        if (trailer is not { ExitCode: 0 or 3 }) return null;
        var reference = System.Text.RegularExpressions.Regex.Match(trailer.Output, @"/Encrypt\s+(\d+)\s+(\d+)\s+R");
        if (!reference.Success) return null;

        var objectArg = $"--show-object={reference.Groups[1].Value},{reference.Groups[2].Value}";
        var dict = Run(BuildArgs(objectArg, pdfPath, password), timeoutMs);
        if (dict is not { ExitCode: 0 or 3 }) return null;
        var flag = System.Text.RegularExpressions.Regex.Match(dict.Output, @"/EncryptMetadata\s+(true|false)");
        return !flag.Success || flag.Groups[1].Value == "true";
    }

    /// <summary>
    /// qpdf's own writer with <c>--object-streams=generate</c>: every non-stream object it can
    /// compress goes into an <c>/ObjStm</c>, behind a cross-reference stream. An input variant
    /// built by a tool that is not excise, so a test can check that excise reads (and redacts)
    /// dictionaries it finds only inside object streams. False on any failure.
    /// </summary>
    public static bool GenerateObjectStreams(string inputPath, string outputPath, int timeoutMs = 30_000)
    {
        var result = Run(new[] { "--object-streams=generate", inputPath, outputPath }, timeoutMs);
        return result?.ExitCode == 0 && System.IO.File.Exists(outputPath);
    }

    /// <summary>
    /// Every annotation qpdf's OWN parser finds in the file, with the fields a
    /// structural check needs (#933).
    ///
    /// THE POINT OF THIS METHOD: everything else that verifies an annotation in
    /// this repo asks excise what excise wrote. That proves the writer and the
    /// reader agree, which they would even if both were wrong in the same way —
    /// they share a codebase. qpdf parses the bytes independently, so agreement
    /// here is evidence about the FILE rather than about excise's internal
    /// consistency. CLAUDE.md's rule, applied to structure instead of pixels:
    /// a tool must not be its own oracle for the property it exists to
    /// guarantee.
    ///
    /// Returns null when qpdf is unavailable, times out, or emits JSON this
    /// cannot read — never an empty list for those cases, because "qpdf found
    /// no annotations" and "qpdf could not be asked" must not look the same to
    /// a caller. An empty list means qpdf genuinely found none.
    /// </summary>
    public static IReadOnlyList<QpdfAnnotation>? ListAnnotations(
        string pdfPath, string? password = null, int timeoutMs = 30_000)
    {
        // --json=1 is required: the "objects" key qpdf exposes the raw object
        // graph through is only valid for JSON version 1. Later versions
        // report pages and acroform but not the annotation dictionaries.
        var args = new List<string> { "--json=1", "--json-key=objects" };
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);

        var result = Run(args.ToArray(), timeoutMs);
        if (result == null || result.ExitCode != 0) return null;

        try
        {
            using var doc = JsonDocument.Parse(result.Output);
            if (!doc.RootElement.TryGetProperty("objects", out var objects))
                return null;

            // Indirect references appear as "5 0 R" strings whose target is
            // keyed by that same string, so one pass gives both the objects to
            // scan and the table needed to follow /AP into its Form XObject.
            var byReference = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var entry in objects.EnumerateObject())
                byReference[entry.Name] = entry.Value;

            var found = new List<QpdfAnnotation>();
            foreach (var entry in objects.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                if (!entry.Value.TryGetProperty("/Subtype", out var subtypeEl)) continue;

                // /Type is absent on some conforming annotations, so key off
                // the presence of /Rect + /Subtype rather than requiring it.
                if (!entry.Value.TryGetProperty("/Rect", out var rectEl)) continue;
                if (rectEl.ValueKind != JsonValueKind.Array || rectEl.GetArrayLength() < 4) continue;

                var subtype = (subtypeEl.GetString() ?? "").TrimStart('/');
                if (subtype.Length == 0) continue;

                var r = new double[4];
                var ok = true;
                for (var i = 0; i < 4; i++)
                {
                    if (!rectEl[i].TryGetDouble(out r[i])) { ok = false; break; }
                }
                if (!ok) continue;

                int? vertexCount = null;
                if (entry.Value.TryGetProperty("/Vertices", out var vEl) &&
                    vEl.ValueKind == JsonValueKind.Array)
                {
                    vertexCount = vEl.GetArrayLength() / 2;
                }

                int? inkStrokeCount = null;
                if (entry.Value.TryGetProperty("/InkList", out var iEl) &&
                    iEl.ValueKind == JsonValueKind.Array)
                {
                    inkStrokeCount = iEl.GetArrayLength();
                }

                string? lineEnding = null;
                if (entry.Value.TryGetProperty("/LE", out var leEl) &&
                    leEl.ValueKind == JsonValueKind.Array && leEl.GetArrayLength() >= 2)
                {
                    lineEnding = (leEl[1].GetString() ?? "").TrimStart('/');
                }

                // qpdf decodes PDF text strings (including the UTF-16BE-with-BOM
                // form excise writes for non-ASCII) into JSON strings, so what
                // lands here is the reader's decoded view — not raw bytes.
                string? contents = null;
                if (entry.Value.TryGetProperty("/Contents", out var contentsEl) &&
                    contentsEl.ValueKind == JsonValueKind.String)
                {
                    contents = contentsEl.GetString();
                }

                found.Add(new QpdfAnnotation(
                    subtype,
                    Math.Min(r[0], r[2]), Math.Min(r[1], r[3]),
                    Math.Max(r[0], r[2]), Math.Max(r[1], r[3]),
                    vertexCount, inkStrokeCount, lineEnding,
                    ReadNumberArray(entry.Value, "/QuadPoints"),
                    contents,
                    ReadNumberArray(entry.Value, "/Vertices"),
                    ReadNestedNumberArrays(entry.Value, "/InkList"),
                    ReadNumberArray(entry.Value, "/L"),
                    ReadNormalAppearance(entry.Value, byReference)));
            }

            return found;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A flat array of numbers under <paramref name="key"/>, or null when the
    /// key is absent, is not an array, or holds anything that is not a number.
    ///
    /// A NON-NUMBER MEMBER YIELDS NULL rather than a shorter list: a caller
    /// counting quadpoints or vertices would read a silently-truncated array as
    /// "excise wrote fewer points", which is a different (and wrong) finding.
    /// </summary>
    private static IReadOnlyList<double>? ReadNumberArray(JsonElement dict, string key)
    {
        if (!dict.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Array)
            return null;

        var values = new List<double>(el.GetArrayLength());
        foreach (var item in el.EnumerateArray())
        {
            if (!item.TryGetDouble(out var v)) return null;
            values.Add(v);
        }
        return values;
    }

    /// <summary>
    /// An array of number arrays under <paramref name="key"/> — the shape
    /// <c>/InkList</c> uses, one inner array per pen-down..pen-up stroke.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<double>>? ReadNestedNumberArrays(JsonElement dict, string key)
    {
        if (!dict.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Array)
            return null;

        var strokes = new List<IReadOnlyList<double>>(el.GetArrayLength());
        foreach (var inner in el.EnumerateArray())
        {
            if (inner.ValueKind != JsonValueKind.Array) return null;

            var points = new List<double>(inner.GetArrayLength());
            foreach (var item in inner.EnumerateArray())
            {
                if (!item.TryGetDouble(out var v)) return null;
                points.Add(v);
            }
            strokes.Add(points);
        }
        return strokes;
    }

    /// <summary>
    /// Follows <c>/AP</c> → <c>/N</c> to the Form XObject and reports its
    /// <c>/BBox</c> and <c>/Matrix</c>, resolving indirect references through
    /// <paramref name="byReference"/>.
    ///
    /// Returns null when there is no normal appearance, when <c>/N</c> is a
    /// sub-dictionary of named appearance states (§12.5.5 — widgets use that
    /// form and no single BBox describes it), or when the target carries no
    /// readable <c>/BBox</c>. A caller therefore cannot tell "no /AP" from
    /// "an /AP this could not read"; the tests that need the distinction assert
    /// on subtypes whose authoring path is known to write the simple form.
    /// </summary>
    private static QpdfAppearance? ReadNormalAppearance(
        JsonElement annot, IReadOnlyDictionary<string, JsonElement> byReference)
    {
        if (!annot.TryGetProperty("/AP", out var apEl)) return null;
        if (Resolve(apEl, byReference) is not { } ap) return null;
        if (!ap.TryGetProperty("/N", out var nEl)) return null;
        if (Resolve(nEl, byReference) is not { } form) return null;

        var bbox = ReadNumberArray(form, "/BBox");
        if (bbox is not { Count: >= 4 }) return null;

        return new QpdfAppearance(
            Math.Min(bbox[0], bbox[2]), Math.Min(bbox[1], bbox[3]),
            Math.Max(bbox[0], bbox[2]), Math.Max(bbox[1], bbox[3]),
            ReadNumberArray(form, "/Matrix"));
    }

    /// <summary>
    /// A dictionary value that may be an indirect reference. qpdf's JSON v1
    /// renders those as the bare <c>"5 0 R"</c> string that also keys the
    /// target object, so following one is a lookup.
    /// </summary>
    private static JsonElement? Resolve(JsonElement value, IReadOnlyDictionary<string, JsonElement> byReference)
    {
        if (value.ValueKind == JsonValueKind.Object) return value;
        if (value.ValueKind != JsonValueKind.String) return null;

        var reference = value.GetString();
        if (reference == null || !byReference.TryGetValue(reference, out var target)) return null;
        return target.ValueKind == JsonValueKind.Object ? target : null;
    }

    /// <summary>
    /// The bytes of stream object <paramref name="objectNumber"/> after
    /// QPDF'S OWN filter chain has decoded them
    /// (<c>--show-object=N --filtered-stream-data</c>) — an independent
    /// DECODER, where every other method on this class is an independent
    /// parser or validator.
    ///
    /// THE POINT OF THIS METHOD: excise's own tests for FlateDecode, LZWDecode,
    /// the PNG/TIFF predictors and the rest encode a fixture with excise (or
    /// with .NET's zlib) and then decode it with excise. That proves the two
    /// halves agree, which a shared misreading of the spec would not disturb.
    /// qpdf implements those filters from the same specification and shares no
    /// code with excise, so a byte-for-byte match here is evidence about the
    /// FILTER, not about excise's internal consistency — CLAUDE.md's
    /// no-self-oracle rule applied to decoding instead of to pixels.
    ///
    /// ⚠️ SCOPE, measured against qpdf 12.3.2 rather than assumed: the
    /// generalized filters (ASCIIHexDecode, ASCII85Decode, FlateDecode and
    /// LZWDecode with or without predictors, RunLengthDecode, /Crypt /Identity,
    /// and arrays of those) decode, and so does DCTDecode (qpdf links libjpeg,
    /// so the result is a decoded raster, lossy — compare with a tolerance, not
    /// byte-exactly). CCITTFaxDecode, JBIG2Decode and JPXDecode are REFUSED;
    /// those capabilities need a different oracle, and a test that asks for
    /// them here gets <see cref="QpdfStreamDataStatus.Refused"/> and should
    /// fail rather than skip.
    ///
    /// Unlike the text-returning methods on this class, stdout is copied as
    /// RAW BYTES: the line-oriented pump they share would mangle any decoded
    /// byte that is not valid text, and silently rewrite CR/LF.
    /// </summary>
    public static QpdfFilteredStream FilteredStreamData(
        string pdfPath, int objectNumber, string? password = null, int timeoutMs = 30_000)
    {
        var args = new List<string> { $"--show-object={objectNumber}", "--filtered-stream-data" };
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);

        var result = RunBinary(args.ToArray(), timeoutMs);
        if (result == null)
            return new QpdfFilteredStream(QpdfStreamDataStatus.ToolUnavailable, Array.Empty<byte>(),
                IsAvailable ? $"qpdf did not exit within {timeoutMs} ms" : "qpdf is not installed");

        // qpdf reports "unable to filter stream data" as a warning on stderr
        // and exits 2 with nothing on stdout. Exit code alone is not enough —
        // it also uses 2 for warnings it recovered from — so require both a
        // clean exit AND bytes before calling the decode a success.
        if (result.ExitCode != 0 || result.Output.Length == 0)
            return new QpdfFilteredStream(QpdfStreamDataStatus.Refused, Array.Empty<byte>(),
                $"qpdf exit {result.ExitCode}, {result.Output.Length} bytes: {result.Diagnostics.Trim()}");

        return new QpdfFilteredStream(QpdfStreamDataStatus.Ok, result.Output, result.Diagnostics.Trim());
    }

    /// <summary>
    /// The object number of each <c>/AcroForm /XFA</c> packet stream, by packet
    /// name, as qpdf's own parser follows trailer → <c>/Root</c> →
    /// <c>/AcroForm</c> → <c>/XFA</c> (JSON v2). A single-stream <c>/XFA</c>
    /// comes back as the one key <c>"xdp"</c>. Pair it with
    /// <see cref="FilteredStreamData"/> to read a packet without excise's
    /// parser, decoder or decryption (#2013). Null when qpdf is unavailable,
    /// fails, or the file has no <c>/XFA</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, int>? XfaPacketObjects(
        string pdfPath, string? password = null, int timeoutMs = 30_000)
    {
        var args = new List<string> { "--json=2", "--json-key=qpdf" };
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);
        var result = Run(args.ToArray(), timeoutMs);
        if (result == null || result.ExitCode is not (0 or 3)) return null;

        try
        {
            using var doc = JsonDocument.Parse(result.Output);
            var objects = doc.RootElement.GetProperty("qpdf")[1];

            JsonElement? Value(JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.String
                    && element.GetString() is { } text && text.EndsWith(" R", StringComparison.Ordinal)
                    && objects.TryGetProperty("obj:" + text, out var target))
                {
                    if (target.TryGetProperty("value", out var value)) return value;
                    if (target.TryGetProperty("stream", out var stream)) return stream.GetProperty("dict");
                    return null;
                }
                return element;
            }

            static int ObjectNumber(JsonElement reference)
                => int.Parse(reference.GetString()!.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);

            var trailer = objects.GetProperty("trailer").GetProperty("value");
            if (Value(trailer.GetProperty("/Root")) is not { } catalog
                || !catalog.TryGetProperty("/AcroForm", out var acroFormEntry)
                || Value(acroFormEntry) is not { } acroForm
                || !acroForm.TryGetProperty("/XFA", out var xfa))
            {
                return null;
            }

            var packets = new Dictionary<string, int>(StringComparer.Ordinal);
            if (xfa.ValueKind == JsonValueKind.String)
            {
                packets["xdp"] = ObjectNumber(xfa);
                return packets;
            }
            for (int i = 0; i + 1 < xfa.GetArrayLength(); i += 2)
            {
                var name = xfa[i].GetString() ?? string.Empty;
                packets[name.StartsWith("u:", StringComparison.Ordinal) ? name[2..] : name] = ObjectNumber(xfa[i + 1]);
            }
            return packets;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                       or FormatException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// What a file still says about signatures and certification, read by qpdf's own parser (JSON v2
    /// <c>qpdf</c> key, every object the file holds, referenced or not; #2024): the keys of the
    /// catalog's <c>/Perms</c> (empty when there is none), whether the catalog has <c>/Legal</c>, the
    /// AcroForm <c>/SigFlags</c> (null when absent), and every object that is or holds a dictionary
    /// with <c>/ByteRange</c>, which only a signature or document time-stamp dictionary has
    /// (ISO 32000-2 Table 255), by its qpdf key. Null when qpdf cannot be asked.
    /// </summary>
    public static QpdfCertificationView? CertificationView(
        string pdfPath, string? password = null, int timeoutMs = 60_000)
    {
        var args = new List<string> { "--json=2", "--json-key=qpdf" };
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);
        var result = Run(args.ToArray(), timeoutMs);
        if (result == null || result.ExitCode is not (0 or 3)) return null;

        try
        {
            var json = result.Output;
            var end = json.LastIndexOf('}');
            using var doc = JsonDocument.Parse(end >= 0 ? json[..(end + 1)] : json);
            var objects = doc.RootElement.GetProperty("qpdf")[1];

            JsonElement? Value(JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.String
                    && element.GetString() is { } text && text.EndsWith(" R", StringComparison.Ordinal))
                {
                    if (!objects.TryGetProperty("obj:" + text, out var target)) return null;
                    if (target.TryGetProperty("value", out var value)) return value;
                    if (target.TryGetProperty("stream", out var stream)) return stream.GetProperty("dict");
                    return null;
                }
                return element;
            }

            static bool HoldsByteRange(JsonElement element) => element.ValueKind switch
            {
                JsonValueKind.Object => element.TryGetProperty("/ByteRange", out _)
                    || element.EnumerateObject().Any(p => HoldsByteRange(p.Value)),
                JsonValueKind.Array => element.EnumerateArray().Any(HoldsByteRange),
                _ => false,
            };

            var signatures = objects.EnumerateObject()
                .Where(o => o.Name.StartsWith("obj:", StringComparison.Ordinal) && HoldsByteRange(o.Value))
                .Select(o => o.Name)
                .ToList();

            var catalog = Value(objects.GetProperty("trailer").GetProperty("value").GetProperty("/Root"))!.Value;
            var perms = catalog.TryGetProperty("/Perms", out var permsEntry) && Value(permsEntry) is { ValueKind: JsonValueKind.Object } p
                ? p.EnumerateObject().Select(e => e.Name).ToList()
                : new List<string>();
            int? sigFlags = null;
            if (catalog.TryGetProperty("/AcroForm", out var acroFormEntry)
                && Value(acroFormEntry) is { ValueKind: JsonValueKind.Object } acroForm
                && acroForm.TryGetProperty("/SigFlags", out var flags)
                && Value(flags) is { ValueKind: JsonValueKind.Number } number)
            {
                sigFlags = number.GetInt32();
            }
            return new QpdfCertificationView(perms, catalog.TryGetProperty("/Legal", out _), sigFlags, signatures);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                       or FormatException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// The terminal field dictionaries under each fully qualified name, walking
    /// <c>/Root /AcroForm /Fields</c> and <c>/Kids</c> in qpdf's object table (JSON v2 <c>qpdf</c>
    /// key; #2024). Unlike qpdf's <c>acroform</c> view, which starts from page annotations, this sees a
    /// field whose widget no page lists. A partial name joins the parent's with a period (ISO 32000-2
    /// §12.7.4.2); a kid without <c>/T</c> is a widget of its field. A name held by two terminal field
    /// dictionaries maps to two objects. Null when qpdf cannot be asked.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>>? FieldObjectsByName(
        string pdfPath, string? password = null, int timeoutMs = 60_000)
    {
        var args = new List<string> { "--json=2", "--json-key=qpdf" };
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);
        var result = Run(args.ToArray(), timeoutMs);
        if (result == null || result.ExitCode is not (0 or 3)) return null;

        try
        {
            var json = result.Output;
            var end = json.LastIndexOf('}');
            using var doc = JsonDocument.Parse(end >= 0 ? json[..(end + 1)] : json);
            var objects = doc.RootElement.GetProperty("qpdf")[1];

            JsonElement? Value(JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.String
                    && element.GetString() is { } text && text.EndsWith(" R", StringComparison.Ordinal))
                {
                    if (!objects.TryGetProperty("obj:" + text, out var target)) return null;
                    return target.TryGetProperty("value", out var value) ? value : null;
                }
                return element;
            }

            static string? Text(JsonElement dict)
                => dict.TryGetProperty("/T", out var t) && t.GetString() is { } s
                    ? s.StartsWith("u:", StringComparison.Ordinal) || s.StartsWith("b:", StringComparison.Ordinal) ? s[2..] : s
                    : null;

            var byName = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            void Walk(JsonElement node, string prefix, int depth)
            {
                if (depth > 64 || node.ValueKind != JsonValueKind.String || !visited.Add(node.GetString()!)
                    || Value(node) is not { ValueKind: JsonValueKind.Object } dict)
                    return;
                var partial = Text(dict);
                var name = partial == null ? prefix : prefix.Length == 0 ? partial : prefix + "." + partial;
                var kids = dict.TryGetProperty("/Kids", out var k) && Value(k) is { ValueKind: JsonValueKind.Array } array
                    ? array.EnumerateArray().ToList()
                    : new List<JsonElement>();
                var fieldKids = kids.Where(kid => Value(kid) is { ValueKind: JsonValueKind.Object } d && Text(d) != null).ToList();
                if (fieldKids.Count == 0)
                {
                    if (!byName.TryGetValue(name, out var set))
                        byName[name] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(node.GetString()!);
                    return;
                }
                foreach (var kid in fieldKids)
                    Walk(kid, name, depth + 1);
            }

            var catalog = Value(objects.GetProperty("trailer").GetProperty("value").GetProperty("/Root"))!.Value;
            if (catalog.TryGetProperty("/AcroForm", out var acroFormEntry)
                && Value(acroFormEntry) is { ValueKind: JsonValueKind.Object } acroForm
                && acroForm.TryGetProperty("/Fields", out var fieldsEntry)
                && Value(fieldsEntry) is { ValueKind: JsonValueKind.Array } fields)
            {
                foreach (var field in fields.EnumerateArray())
                    Walk(field, string.Empty, 0);
            }
            return byName.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// One top-level key of qpdf's JSON v2 view of the file (<c>--json=2 --json-key=KEY</c>), e.g.
    /// <c>outlines</c>, <c>pagelabels</c> or <c>attachments</c>, as a detached element. Null when
    /// qpdf cannot be asked or the output does not parse.
    /// </summary>
    public static JsonElement? JsonKey(string pdfPath, string key, string? password = null, int timeoutMs = 30_000)
    {
        var args = new List<string> { "--json=2", $"--json-key={key}" };
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);
        var result = Run(args.ToArray(), timeoutMs);
        if (result == null || result.ExitCode is not (0 or 3)) return null;
        try
        {
            using var doc = JsonDocument.Parse(result.Output);
            return doc.RootElement.TryGetProperty(key, out var value) ? value.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Every AcroForm field's value as qpdf reads it (JSON v2 <c>acroform</c>
    /// key), by fully qualified name: a text string decoded (qpdf's
    /// <c>u:</c> prefix removed), a name with its slash (<c>/Off</c>), or null
    /// when the field has no <c>/V</c>. Null when qpdf cannot be asked.
    /// </summary>
    public static IReadOnlyDictionary<string, string?>? AcroFormFieldValues(
        string pdfPath, string? password = null, int timeoutMs = 30_000)
    {
        var args = new List<string> { "--json=2", "--json-key=acroform" };
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);
        var result = Run(args.ToArray(), timeoutMs);
        if (result == null || result.ExitCode is not (0 or 3)) return null;

        try
        {
            using var doc = JsonDocument.Parse(result.Output);
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var field in doc.RootElement.GetProperty("acroform").GetProperty("fields").EnumerateArray())
            {
                var name = field.GetProperty("fullname").GetString() ?? string.Empty;
                var value = field.GetProperty("value");
                values[name] = value.ValueKind == JsonValueKind.String
                    ? value.GetString() is { } text && text.StartsWith("u:", StringComparison.Ordinal) ? text[2..] : value.GetString()
                    : null;
            }
            return values;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Every AcroForm field widget as qpdf reads it (JSON v2 <c>acroform</c>, with the annotation
    /// dictionary looked up in the <c>qpdf</c> object table): full name, field type, inherited field
    /// flags, value (text decoded, a name with its slash), page, annotation flags, <c>/Rect</c>, and
    /// whether the widget carries <c>/A</c> or <c>/AA</c> (#2028). Null when qpdf cannot be asked.
    /// </summary>
    public static IReadOnlyList<QpdfFieldWidget>? AcroFormWidgets(
        string pdfPath, string? password = null, int timeoutMs = 60_000)
    {
        var args = new List<string> { "--json=2", "--json-key=acroform", "--json-key=qpdf" };
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);
        var result = Run(args.ToArray(), timeoutMs);
        if (result == null || result.ExitCode is not (0 or 3)) return null;

        try
        {
            using var doc = JsonDocument.Parse(result.Output);
            var objects = doc.RootElement.GetProperty("qpdf")[1];
            var widgets = new List<QpdfFieldWidget>();
            foreach (var field in doc.RootElement.GetProperty("acroform").GetProperty("fields").EnumerateArray())
            {
                var value = field.GetProperty("value");
                string? text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                if (text != null && text.StartsWith("u:", StringComparison.Ordinal))
                    text = text[2..];

                var annotation = field.GetProperty("annotation");
                var objectKey = "obj:" + annotation.GetProperty("object").GetString();
                double[] rect = Array.Empty<double>();
                bool hasA = false, hasAA = false;
                if (objects.TryGetProperty(objectKey, out var entry) && entry.TryGetProperty("value", out var dict))
                {
                    if (dict.TryGetProperty("/Rect", out var r) && r.ValueKind == JsonValueKind.Array)
                        rect = r.EnumerateArray().Select(n => n.GetDouble()).ToArray();
                    hasA = dict.TryGetProperty("/A", out _);
                    hasAA = dict.TryGetProperty("/AA", out _);
                }

                widgets.Add(new QpdfFieldWidget(
                    field.GetProperty("fullname").GetString() ?? string.Empty,
                    field.GetProperty("fieldtype").GetString() ?? string.Empty,
                    field.GetProperty("fieldflags").GetInt32(),
                    text,
                    field.GetProperty("pageposfrom1").GetInt32(),
                    annotation.GetProperty("annotationflags").GetInt32(),
                    rect,
                    hasA,
                    hasAA));
            }
            return widgets;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                       or FormatException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// qpdf's own full rewrite with every stream decoded and no object streams
    /// (<c>--qdf --object-streams=disable --decode-level=all</c>): every object the file holds,
    /// reachable or not, as bytes a caller can search. Null when qpdf cannot be asked.
    /// </summary>
    public static byte[]? DecodedObjectDump(string pdfPath, string? password = null, int timeoutMs = 60_000)
    {
        var output = Path.Combine(Excise.Objects.IO.PrivateTemp.Root, $"excise-qpdf-dump-{Guid.NewGuid():N}.pdf");
        try
        {
            var args = new List<string> { "--qdf", "--object-streams=disable", "--decode-level=all", "--preserve-unreferenced" };
            if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
            args.Add(pdfPath);
            args.Add(output);
            var result = Run(args.ToArray(), timeoutMs);
            if (result == null || result.ExitCode is not (0 or 3) || !File.Exists(output)) return null;
            return File.ReadAllBytes(output);
        }
        finally
        {
            try { File.Delete(output); } catch (IOException) { /* best-effort cleanup */ }
        }
    }

    private sealed record BinaryProcessResult(int ExitCode, byte[] Output, string Diagnostics);

    /// <summary>
    /// Runs qpdf and returns stdout as raw bytes. Deliberately NOT sharing
    /// <see cref="ReferenceProcess.Run"/>, which decodes stdout to a string:
    /// that puts every byte of a stream through a text decoding.
    ///
    /// stdout is drained on a pump task while stderr uses the line-based
    /// event pump, then both are joined before the bytes are read:
    /// <c>WaitForExit(int)</c> alone does not wait for already-buffered
    /// output to be delivered (a well-known .NET Process race).
    /// </summary>
    private static BinaryProcessResult? RunBinary(string[] args, int timeoutMs)
    {
        if (!IsAvailable) return null;

        try
        {
            using var p = ReferenceProcess.Start("qpdf", args);
            if (p == null) return null;

            var buffer = new System.IO.MemoryStream();
            var pump = p.StandardOutput.BaseStream.CopyToAsync(buffer);

            var stderr = new StringBuilder();
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };
            p.BeginErrorReadLine();

            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* already exited */ }
                return null;
            }

            // Kill-free path only: the process has exited, so the pipe is
            // closed and the copy completes promptly. Bounded anyway, so a
            // wedged pump cannot hang the suite.
            if (!pump.Wait(timeoutMs)) return null;
            p.WaitForExit();

            return new BinaryProcessResult(p.ExitCode, buffer.ToArray(), stderr.ToString());
        }
        catch
        {
            return null;
        }
    }

    private static string[] BuildArgs(string command, string pdfPath, string? password)
    {
        var args = new System.Collections.Generic.List<string> { command };
        if (!string.IsNullOrEmpty(password)) args.Add($"--password={password}");
        args.Add(pdfPath);
        return args.ToArray();
    }

    private sealed record ProcessResult(int ExitCode, string Output);

    private static ProcessResult? Run(string[] args, int timeoutMs)
    {
        if (!IsAvailable) return null;

        try
        {
            var run = ReferenceProcess.Run("qpdf", args, timeoutMs);
            // qpdf writes --show-encryption's actual info to stdout and
            // warnings ("Incorrect password supplied") to stderr — combine
            // so callers see both without having to know which stream
            // qpdf chose for a given message.
            return run is { Started: true, TimedOut: false }
                ? new ProcessResult(run.ExitCode, run.Stdout + run.Stderr)
                : null;
        }
        catch
        {
            return null;
        }
    }
}
