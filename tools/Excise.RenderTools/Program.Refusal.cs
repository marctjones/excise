using System.CommandLine;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Filters.Jbig2;
using Excise.Core.Graphics;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using Excise.ImageInspection;
using Excise.Rendering;
using Excise.ReferenceTools;
using SkiaSharp;

namespace Excise.RenderTools;

partial class Program
{
    private static bool TryComputeResourceSafeDpi(PdfPage page, int requestedDpi, out int dpi)
    {
        dpi = requestedDpi;
        if (requestedDpi <= 1)
            return false;

        var rotation = ((page.Rotation % 360) + 360) % 360;
        var quarterTurn = rotation is 90 or 270;
        var widthPoints = Math.Max(1.0, quarterTurn ? page.Height : page.Width);
        var heightPoints = Math.Max(1.0, quarterTurn ? page.Width : page.Height);
        var pageAreaPoints = widthPoints * heightPoints;
        if (!double.IsFinite(pageAreaPoints) || pageAreaPoints <= 0)
            return false;

        var maxDpi = (int)Math.Floor(72.0 * Math.Sqrt(CorpusFallbackMaxPixelCount / pageAreaPoints));
        dpi = Math.Clamp(maxDpi, 1, requestedDpi - 1);
        return dpi < requestedDpi;
    }

    /// <summary>
    /// Resize the first bitmap to match the second (if dimensions
    /// disagree) and compute the diff metrics. Returns
    /// (differingPixelFraction, meanAbsoluteError).
    /// </summary>
    /// <summary>
    /// Number of tiles per axis for the ink-locality comparison (#883).
    /// 32 gives ~1500 tiles on a letter page — small enough that a word lands
    /// inside one or two, large enough that antialiasing never fills one alone.
    /// </summary>
    /// <summary>
    /// Ask the primary oracles whether THEY can render a page excise refused
    /// (#882).
    ///
    /// Without this the scan never invoked an oracle on any failure path —
    /// MALFORMED_PDF, DECODE_ERROR, EMPTY_DOC and the encryption statuses all
    /// returned before the comparison block. Every refusal therefore carried
    /// five null oracle statuses, and null is indistinguishable from "tried and
    /// failed" unless you look for it. The agreement classifier read that as
    /// "nobody else could render it either" and counted 64 of 65 PDFium
    /// refusals as correct behaviour on evidence that was never gathered.
    ///
    /// That is the project's own rule being broken in the harness: excise
    /// refusing, and excise being the only thing consulted about whether
    /// refusing was right.
    ///
    /// Only the two primaries run. They are independent engines (MuPDF and
    /// Poppler), which is enough to tell "corroborated refusal" from
    /// "excise-only failure", and a refusal is cheap for them too — these are
    /// files that fail fast.
    /// </summary>
    /// <summary>
    /// True when this entry records a refusal that no oracle has been asked
    /// about. `renderMs == null` means excise produced no bitmap; null primary
    /// statuses mean the comparison block was never reached.
    /// </summary>
    private static bool NeedsRefusalProbe(CorpusScanEntry e)
        => e.renderMs == null && e.mutoolStatus == null && e.cairoStatus == null;

    private static void ProbeOraclesForRefusal(
        CorpusScanEntry entry,
        string pdfPath,
        int pageNumber,
        int dpi,
        int oracleTimeoutMs,
        string? userPassword,
        OracleRenderCache? oracleCache)
    {
        // Page 0 is the document-level failure sentinel; probe page 1 instead.
        var probePage = pageNumber <= 0 ? 1 : pageNumber;
        try
        {
            var mutool = RenderOracleWithCache(
                oracleCache, "mutool", pdfPath, probePage, dpi, userPassword,
                MutoolReferenceRenderer.InvocationSignature,
                () => MutoolReferenceRenderer.TryRenderPage(
                    pdfPath, probePage, dpi, oracleTimeoutMs, userPassword));
            entry.mutoolStatus = mutool.Result.Status;
            entry.mutoolMs = mutool.Result.ElapsedMs;
            entry.mutoolError = TruncNullable(mutool.Result.ErrorMessage, 200);
            mutool.Result.Bitmap?.Dispose();

            var cairo = RenderOracleWithCache(
                oracleCache, "pdftocairo", pdfPath, probePage, dpi, userPassword,
                PdftocairoReferenceRenderer.InvocationSignature,
                () => PdftocairoReferenceRenderer.TryRenderPage(
                    pdfPath, probePage, dpi, oracleTimeoutMs, userPassword));
            entry.cairoStatus = cairo.Result.Status;
            entry.cairoMs = cairo.Result.ElapsedMs;
            entry.cairoError = TruncNullable(cairo.Result.ErrorMessage, 200);
            cairo.Result.Bitmap?.Dispose();
        }
        catch (Exception ex)
        {
            // Probing is best-effort: it exists to add evidence to a page that
            // already failed, and must never turn that into a different error.
            entry.diagnostic = AppendDiagnostic(entry.diagnostic,
                $"oracle refusal-probe failed: {Trunc(ex.Message, 120)}");
        }
    }

    /// <summary>
    /// Every per-oracle status field, in the order the report writes them.
    /// A null means that oracle was never invoked, which is NOT the same as
    /// invoked-and-failed — see <see cref="ApplyRefusalCorroboration"/>.
    /// </summary>
    private static IEnumerable<string?> OracleStatuses(CorpusScanEntry e)
    {
        yield return e.mutoolStatus;
        yield return e.cairoStatus;
        yield return e.ghostscriptStatus;
        yield return e.appleStatus;
        yield return e.pdfboxStatus;
        yield return e.pdfiumStatus;
    }

    /// <summary>
    /// Statuses excise assigns to ITSELF when it cannot render — they name a
    /// excise-side failure, so pinning one in a manifest reads as "excise is
    /// expected to fail here" (#907).
    ///
    /// The input-naming statuses (MALFORMED_PDF, EMPTY_DOC) are deliberately
    /// absent: they already say "the fixture is broken", which is what the
    /// manifest header documents them as meaning, and rewriting ~38 of them
    /// would erase the distinction the ratchet is holding.
    /// </summary>
    private static readonly HashSet<string> ExciseSideRefusalStatuses = new(StringComparer.Ordinal)
    {
        "DECODE_ERROR",
        "RENDER_ERROR",
        "PARSE_ERROR",
        "RENDER_NULL",
    };

    /// <summary>
    /// Statuses where "no oracle rendered either" proves nothing: every
    /// renderer was locked out by the same missing credential.
    /// </summary>
    private static readonly HashSet<string> CredentialBlockedStatuses = new(StringComparer.Ordinal)
    {
        "PASSWORD_REQUIRED",
        "UNSUPPORTED_ENCRYPTED",
    };

    /// <summary>
    /// Decide a refusal's status from the ORACLE evidence rather than from
    /// excise's opinion of itself (#907).
    ///
    /// The scan already gathers this evidence — <see cref="ProbeOraclesForRefusal"/>
    /// runs on every page excise refused — and run-exploratory-corpus.sh already
    /// derives AGREED_REFUSAL / EXCISE_SIDE_GAP from it for its printed summary.
    /// But that layer is explicitly additive: it never rewrites `status`, so the
    /// manifests keep pinning the pre-evidence classification. Two consequences,
    /// in opposite directions:
    ///
    ///   bug_216 / bug_544880   pinned DECODE_ERROR while mutool produces
    ///                          nothing either. A page every renderer refuses is
    ///                          CORRECTLY refused; the status said "excise bug".
    ///   bug_481363             pinned DECODE_ERROR while mutool renders it.
    ///                          Same status, opposite meaning — so the gate
    ///                          could not tell the defect from the non-defect,
    ///                          and defended the defect as expected behaviour.
    ///
    /// So: corroborated excise-side refusals become AGREED_REFUSAL, and ANY
    /// refusal an oracle contradicts becomes EXCISE_SIDE_GAP — including
    /// MALFORMED_PDF and EMPTY_DOC, because "this file is broken" is excise
    /// certifying its own refusal, and a renderer that renders it disproves the
    /// certificate.
    ///
    /// Deliberately untouched: credential-blocked refusals (nobody had the
    /// password, so agreement is meaningless), TIMEOUT (load-dependent — the
    /// manifests pin it as `*` precisely so a busy machine cannot false-red the
    /// gate, and a status that flips with CPU load must not become a verdict),
    /// and pages where no oracle was invoked at all (no evidence, no rewrite).
    /// </summary>
    internal static void ApplyRefusalCorroboration(CorpusScanEntry entry)
    {
        // renderMs is set iff excise produced a bitmap. A page excise rendered
        // is an agreement question, not a refusal.
        if (entry.renderMs != null)
            return;

        if (CredentialBlockedStatuses.Contains(entry.status))
        {
            entry.refusalCorroboration = "credential-blocked";
            return;
        }

        // Load-dependent by measurement, not by code path.
        if (string.Equals(entry.status, "TIMEOUT", StringComparison.Ordinal))
        {
            entry.refusalCorroboration = "load-dependent";
            return;
        }

        var statuses = OracleStatuses(entry).ToArray();
        if (!statuses.Any(s => s != null))
        {
            entry.refusalCorroboration = "unprobed";
            return;
        }

        var rendered = statuses
            .Where(s => string.Equals(s, "OK", StringComparison.Ordinal))
            .Count();

        if (rendered > 0)
        {
            entry.refusalCorroboration = "contradicted";
            RewriteRefusalStatus(entry, "EXCISE_SIDE_GAP",
                $"{rendered} oracle(s) rendered this page; excise did not");
            return;
        }

        entry.refusalCorroboration = "corroborated";
        if (ExciseSideRefusalStatuses.Contains(entry.status))
        {
            RewriteRefusalStatus(entry, "AGREED_REFUSAL",
                "no oracle rendered this page either — refusing it is correct");
        }
    }

    private static void RewriteRefusalStatus(CorpusScanEntry entry, string status, string why)
    {
        if (string.Equals(entry.status, status, StringComparison.Ordinal))
            return;

        entry.refusedAs = entry.status;
        entry.status = status;
        entry.diagnostic = AppendDiagnostic(entry.diagnostic,
            $"{status}: {why} (excise classified this as {entry.refusedAs})");
    }

    /// <summary>
    /// When true, every configured oracle runs on every page instead of only
    /// escalating on primary disagreement.
    ///
    /// Set once from the command line before any scanning starts and read-only
    /// afterwards, so the parallel scan sees a stable value. It exists because
    /// the default escalate-only rule is ASYMMETRIC: it consults the extra
    /// oracles only when the primaries disagree — that is, only when the
    /// verdict might IMPROVE — and never when it might worsen. 91.8% of PASS
    /// verdicts therefore rest on exactly two oracles that were never
    /// challenged.
    /// </summary>
    private static bool AlwaysRunAllOracles;
}
