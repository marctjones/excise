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
    private static CorpusScanEntry ScanOnePage(
        string relPath, string pdfPath, PdfDocument doc, SkiaRenderer renderer,
        int pageNumber, int dpi,
        double maxDiffFraction, double maxMae, int oracleTimeoutMs,
        CorpusExtraOracles extraOracles,
        CorpusScanProgress? progress = null,
        string? userPassword = null,
        OracleRenderCache? oracleCache = null,
        ExciseRenderCache? exciseRenderCache = null)
    {
        var pageStopwatch = Stopwatch.StartNew();
        var entry = new CorpusScanEntry
        {
            path = relPath,
            pageNumber = pageNumber,
            pageCount = doc.PageCount,
        };

        SkiaSharp.SKBitmap? exciseBmp = null;
        SkiaSharp.SKBitmap? mutoolBmp = null;
        SkiaSharp.SKBitmap? cairoBmp = null;
        SkiaSharp.SKBitmap? ghostscriptBmp = null;
        SkiaSharp.SKBitmap? pdfboxBmp = null;
        SkiaSharp.SKBitmap? pdfiumBmp = null;
        SkiaSharp.SKBitmap? appleBmp = null;
        var comparisonDpi = dpi;
        var renderDiagnostics = new List<string>();
        try
        {
            try
            {
                progress?.Update("render", pageNumber, $"excise render page {pageNumber}/{doc.PageCount}");
                renderDiagnostics.Clear();
                var exciseOutcome = RenderExciseWithCache(
                    exciseRenderCache, pdfPath, pageNumber, dpi, userPassword,
                    () =>
                    {
                        var renderStopwatch = Stopwatch.StartNew();
                        var bitmap = renderer.RenderPage(
                            doc.GetPage(pageNumber),
                            new RenderOptions { Dpi = dpi, Diagnostics = renderDiagnostics });
                        renderStopwatch.Stop();
                        return new ExciseRenderResult(
                            bitmap,
                            "OK",
                            null,
                            renderStopwatch.ElapsedMilliseconds,
                            renderDiagnostics.ToArray());
                    });
                exciseBmp = exciseOutcome.Result.Bitmap;
                entry.renderMs = exciseOutcome.Result.ElapsedMs;
                ApplyExciseCacheFields(entry, exciseOutcome);
                ApplyRenderDiagnostics(entry, exciseOutcome.Result.Diagnostics);
            }
            catch (Exception ex)
            {
                if (ex is Excise.Rendering.RenderResourceLimitException
                    && TryComputeResourceSafeDpi(doc.GetPage(pageNumber), dpi, out var fallbackDpi))
                {
                    progress?.Update("render", pageNumber,
                        $"excise render page {pageNumber}/{doc.PageCount} at fallback {fallbackDpi} DPI");
                    try
                    {
                        renderDiagnostics.Clear();
                        var fallbackOutcome = RenderExciseWithCache(
                            exciseRenderCache, pdfPath, pageNumber, fallbackDpi, userPassword,
                            () =>
                            {
                                var fallbackStopwatch = Stopwatch.StartNew();
                                var bitmap = renderer.RenderPage(
                                    doc.GetPage(pageNumber),
                                    new RenderOptions { Dpi = fallbackDpi, Diagnostics = renderDiagnostics });
                                fallbackStopwatch.Stop();
                                return new ExciseRenderResult(
                                    bitmap,
                                    "OK",
                                    null,
                                    fallbackStopwatch.ElapsedMilliseconds,
                                    renderDiagnostics.ToArray());
                            });
                        exciseBmp = fallbackOutcome.Result.Bitmap;
                        entry.renderMs = fallbackOutcome.Result.ElapsedMs;
                        ApplyExciseCacheFields(entry, fallbackOutcome);
                        entry.effectiveDpi = fallbackDpi;
                        entry.diagnostic =
                            $"Requested {dpi} DPI exceeded the render pixel cap; compared at {fallbackDpi} DPI.";
                        ApplyRenderDiagnostics(entry, fallbackOutcome.Result.Diagnostics);
                        comparisonDpi = fallbackDpi;
                    }
                    catch (Exception fallbackEx)
                    {
                        pageStopwatch.Stop();
                        entry.status = ClassifyCorpusFailure(fallbackEx, CorpusFailurePhase.Render);
                        entry.errorPhase = "render";
                        entry.errorType = fallbackEx.GetType().Name;
                        entry.errorMessage = Trunc(fallbackEx.Message, 200);
                        entry.elapsedMs = pageStopwatch.ElapsedMilliseconds;
                        return entry;
                    }
                }
                else
                {
                    pageStopwatch.Stop();
                    entry.status = ClassifyCorpusFailure(ex, CorpusFailurePhase.Render);
                    entry.errorPhase = "render";
                    entry.errorType = ex.GetType().Name;
                    entry.errorMessage = Trunc(ex.Message, 200);
                    entry.elapsedMs = pageStopwatch.ElapsedMilliseconds;
                    return entry;
                }
            }

            if (exciseBmp == null)
            {
                pageStopwatch.Stop();
                entry.status = "RENDER_NULL";
                entry.elapsedMs = pageStopwatch.ElapsedMilliseconds;
                return entry;
            }

            if (TryApplyRecoveredMalformedContentShortCircuit(entry, pageStopwatch))
                return entry;

            // Primary oracles: mutool (MuPDF) and pdftocairo (Poppler).
            // Optional escalation oracles run only when the primary pair
            // does not both agree, keeping passing pages cheap while giving
            // remaining DIFFs more evidence.
            progress?.Update("mutool", pageNumber, $"mutool render page {pageNumber}/{doc.PageCount}");
            var mutoolOutcome = RenderOracleWithCache(
                oracleCache, "mutool", pdfPath, pageNumber, comparisonDpi, userPassword,
                MutoolReferenceRenderer.InvocationSignature,
                () => MutoolReferenceRenderer.TryRenderPage(
                    pdfPath, pageNumber, comparisonDpi, oracleTimeoutMs, userPassword));
            var mutoolResult = mutoolOutcome.Result;
            mutoolBmp = mutoolResult.Bitmap;
            entry.mutoolMs = mutoolResult.ElapsedMs;
            entry.mutoolStatus = mutoolResult.Status;
            entry.mutoolError = TruncNullable(mutoolResult.ErrorMessage, 200);
            ApplyOracleCacheFields(entry, "mutool", mutoolOutcome);

            progress?.Update("pdftocairo", pageNumber, $"pdftocairo render page {pageNumber}/{doc.PageCount}");
            var cairoOutcome = RenderOracleWithCache(
                oracleCache, "pdftocairo", pdfPath, pageNumber, comparisonDpi, userPassword,
                PdftocairoReferenceRenderer.InvocationSignature,
                () => PdftocairoReferenceRenderer.TryRenderPage(
                    pdfPath, pageNumber, comparisonDpi, oracleTimeoutMs, userPassword));
            var cairoResult = cairoOutcome.Result;
            cairoBmp = cairoResult.Bitmap;
            entry.cairoMs = cairoResult.ElapsedMs;
            entry.cairoStatus = cairoResult.Status;
            entry.cairoError = TruncNullable(cairoResult.ErrorMessage, 200);
            ApplyOracleCacheFields(entry, "pdftocairo", cairoOutcome);


            var metrics = new List<(string Name, double Diff, double Mae)>();

            (double diff, double mae)? mutoolMetrics = null;
            (double diff, double mae)? cairoMetrics = null;
            (double diff, double mae)? ghostscriptMetrics = null;
            (double diff, double mae)? pdfboxMetrics = null;
            (double diff, double mae)? pdfiumMetrics = null;

            if (mutoolBmp != null)
            {
                progress?.Update("compare", pageNumber, $"compare excise vs mutool page {pageNumber}/{doc.PageCount}");
                var (a, b) = MatchAndCompare(exciseBmp, mutoolBmp);
                mutoolMetrics = (a, b);
                entry.diffFractionMutool = a;
                entry.maeMutool = b;
                metrics.Add(("mutool", a, b));
            }
            if (cairoBmp != null)
            {
                progress?.Update("compare", pageNumber, $"compare excise vs pdftocairo page {pageNumber}/{doc.PageCount}");
                var (a, b) = MatchAndCompare(exciseBmp, cairoBmp);
                cairoMetrics = (a, b);
                entry.diffFractionCairo = a;
                entry.maeCairo = b;
                metrics.Add(("pdftocairo", a, b));
            }

            // THIRD PRIMARY (promoted from escalation).
            //
            // mutool (MuPDF) and pdftocairo (Poppler) are two independent
            // engines, but a majority of two is 2-of-2: any shared blind spot
            // between them passes unchallenged, and 91.8% of PASS verdicts
            // rested on exactly that pair. PDFium is a third lineage entirely
            // (Chrome/Foxit) and costs ~13ms mean — it is IN-PROCESS via
            // P/Invoke, unlike Ghostscript (59ms, subprocess) and PDFBox (80ms,
            // JVM launch), which stay on escalation.
            //
            // So the majority rule becomes 2-of-3 for the price of the cheapest
            // oracle available. Measured first: forcing all five on every page
            // changed ZERO of 616 two-oracle PASS verdicts, so this is not
            // expected to move results — it removes a structural single point
            // of agreement rather than fixing an observed error.
            //
            // Runs regardless of --extra-oracles, like the other primaries.
            // When the libpdfium binary is absent it reports UNAVAILABLE and is
            // simply not counted, exactly as before.

            progress?.Update("pdfium", pageNumber, $"pdfium render page {pageNumber}/{doc.PageCount}");
            // The library renderer: no one distributes pdfium_test (#857).
            var pdfiumOutcome = RenderOracleWithCache(
                oracleCache, "pdfium", pdfPath, pageNumber, comparisonDpi, userPassword,
                PdfiumNativeReferenceRenderer.InvocationSignature(renderAnnotations: true),
                // #1020: renderAnnotations TRUE. excise draws annotations
                // unconditionally and so do mutool, pdftocairo,
                // Ghostscript and PDFBox by default — pdfium was the only
                // oracle rendering with FPDF_ANNOT unset, so on a page whose
                // content is annotation-borne its zero was a STRUCTURAL
                // ABSTENTION being counted as a "blank" vote. Same error as
                // #1009 (pdfbox excluded by a blocker that did not exist) and
                // #987 (Ghostscript's zero on a non-printable fixture). The
                // bias had a knowable direction: it made excise look like it
                // was ADDING ink nobody else drew, on exactly the pages where
                // excise was right.
                () => PdfiumNativeReferenceRenderer.TryRenderPage(
                    pdfPath, pageNumber, comparisonDpi, userPassword,
                    renderAnnotations: true));
            var pdfiumResult = pdfiumOutcome.Result;
            pdfiumBmp = pdfiumResult.Bitmap;
            entry.pdfiumMs = pdfiumResult.ElapsedMs;
            entry.pdfiumStatus = pdfiumResult.Status;
            entry.pdfiumError = TruncNullable(pdfiumResult.ErrorMessage, 200);
            ApplyOracleCacheFields(entry, "pdfium", pdfiumOutcome);
            if (pdfiumBmp != null)
            {
                progress?.Update("compare", pageNumber, $"compare excise vs pdfium page {pageNumber}/{doc.PageCount}");
                var (a, b) = MatchAndCompare(exciseBmp, pdfiumBmp);
                pdfiumMetrics = (a, b);
                entry.diffFractionPdfium = a;
                entry.maePdfium = b;
                metrics.Add(("pdfium", a, b));
            }


            bool passMutool = IsPassing(mutoolMetrics, maxDiffFraction, maxMae);
            bool passCairo = IsPassing(cairoMetrics, maxDiffFraction, maxMae);
            bool passPdfiumPrimary = IsPassing(pdfiumMetrics, maxDiffFraction, maxMae);

            // Escalate to Ghostscript/PDFBox unless all THREE primaries agree.
            // pdfium joined the primaries above, so a page that needed the
            // expensive oracles because one of two disagreed may now be settled
            // 3-of-3 for ~13ms instead — the promotion should, if anything,
            // reduce how often the 59ms and 80ms oracles run.
            //
            // A primary that could not run at all (pdfium UNAVAILABLE when the
            // library is absent) yields false here and therefore still
            // escalates, which is the safe direction: fewer oracles available
            // means MORE corroboration is wanted, not less.
            //
            // ALSO escalate when the LOCALITY pool is starved (#976), even
            // though the page-wide metrics are content. Two filters shrink the
            // pool the MISSING_CONTENT majority is computed over: escalation
            // (three primaries, normally) and page geometry (an oracle that
            // rasterized a different page box gets no vote, because its tiles
            // address a different part of the page). When both bite the pool
            // falls to two, a 1-1 split is not a majority, and the check
            // returns no verdict at all — silently, on a page that may be
            // genuinely blank. Adding oracles is the only thing that lets a
            // majority form, so add them exactly where it cannot.
            var comparablePrimaries = CountComparableLocalityOracles(
                exciseBmp,
                new[] { mutoolBmp, cairoBmp, pdfiumBmp });

            // #1460(c): the page-wide passX booleans above can be vacuously
            // true -- huge-image-dimensions.pdf's mutool/pdfium both fabricate
            // a solid fill from a truncated buffer, and that fill is small
            // enough (~4% of the page) to land under maxDiffFraction/maxMae
            // against excise's correct blank, so "primaries agree" reads true
            // while two of the three are wrong. This is escalation-scoped ONLY
            // -- it must NOT feed entry.agreeingOracles / the PASS verdict,
            // which stays on passMutool/passCairo/passPdfiumPrimary exactly as
            // before; it only decides whether Ghostscript/PDFBox get a vote.
            var escalationMutoolDisagrees = PrimaryDisagreesWithExciseByLocality(exciseBmp, mutoolBmp);
            var escalationCairoDisagrees = PrimaryDisagreesWithExciseByLocality(exciseBmp, cairoBmp);
            var escalationPdfiumDisagrees = PrimaryDisagreesWithExciseByLocality(exciseBmp, pdfiumBmp);
            var primariesAgreeForEscalation =
                passMutool && passCairo && passPdfiumPrimary
                && !escalationMutoolDisagrees && !escalationCairoDisagrees && !escalationPdfiumDisagrees;

            var shouldEscalate = extraOracles != CorpusExtraOracles.None &&
                ShouldEscalateOracles(
                    primariesAgree: primariesAgreeForEscalation,
                    comparableLocalityOracles: comparablePrimaries,
                    alwaysRunAllOracles: AlwaysRunAllOracles);

            if (shouldEscalate && extraOracles.HasFlag(CorpusExtraOracles.Ghostscript))
            {
                progress?.Update("ghostscript", pageNumber, $"ghostscript render page {pageNumber}/{doc.PageCount}");
                var ghostscriptOutcome = RenderOracleWithCache(
                    oracleCache, "ghostscript", pdfPath, pageNumber, comparisonDpi, userPassword,
                    GhostscriptReferenceRenderer.InvocationSignature(overprintSimulate: false),
                    () => GhostscriptReferenceRenderer.TryRenderPage(
                        pdfPath, pageNumber, comparisonDpi, oracleTimeoutMs, userPassword));
                var ghostscriptResult = ghostscriptOutcome.Result;
                ghostscriptBmp = ghostscriptResult.Bitmap;
                entry.ghostscriptMs = ghostscriptResult.ElapsedMs;
                entry.ghostscriptStatus = ghostscriptResult.Status;
                entry.ghostscriptError = TruncNullable(ghostscriptResult.ErrorMessage, 200);
                ApplyOracleCacheFields(entry, "ghostscript", ghostscriptOutcome);
                if (ghostscriptBmp != null)
                {
                    progress?.Update("compare", pageNumber, $"compare excise vs ghostscript page {pageNumber}/{doc.PageCount}");
                    var (a, b) = MatchAndCompare(exciseBmp, ghostscriptBmp);
                    ghostscriptMetrics = (a, b);
                    entry.diffFractionGhostscript = a;
                    entry.maeGhostscript = b;
                    metrics.Add(("ghostscript", a, b));
                }
            }

            if (shouldEscalate && extraOracles.HasFlag(CorpusExtraOracles.PdfBox))
            {
                progress?.Update("pdfbox", pageNumber, $"pdfbox render page {pageNumber}/{doc.PageCount}");
                var pdfboxOutcome = RenderOracleWithCache(
                    oracleCache, "pdfbox", pdfPath, pageNumber, comparisonDpi, userPassword,
                    PdfBoxReferenceRenderer.InvocationSignature,
                    () => PdfBoxReferenceRenderer.TryRenderPage(
                        pdfPath, pageNumber, comparisonDpi, oracleTimeoutMs, userPassword));
                var pdfboxResult = pdfboxOutcome.Result;
                pdfboxBmp = pdfboxResult.Bitmap;
                entry.pdfboxMs = pdfboxResult.ElapsedMs;
                entry.pdfboxStatus = pdfboxResult.Status;
                entry.pdfboxError = TruncNullable(pdfboxResult.ErrorMessage, 200);
                ApplyOracleCacheFields(entry, "pdfbox", pdfboxOutcome);
                if (pdfboxBmp != null)
                {
                    progress?.Update("compare", pageNumber, $"compare excise vs pdfbox page {pageNumber}/{doc.PageCount}");
                    var (a, b) = MatchAndCompare(exciseBmp, pdfboxBmp);
                    pdfboxMetrics = (a, b);
                    entry.diffFractionPdfBox = a;
                    entry.maePdfBox = b;
                    metrics.Add(("pdfbox", a, b));
                }
            }

            // Apple's renderer (#2333) runs on every page when asked for by name.
            (double diff, double mae)? appleMetrics = null;
            if (extraOracles.HasFlag(CorpusExtraOracles.Apple))
            {
                progress?.Update("apple", pageNumber, $"apple render page {pageNumber}/{doc.PageCount}");
                var appleOutcome = RenderOracleWithCache(
                    oracleCache, "apple", pdfPath, pageNumber, comparisonDpi, userPassword,
                    AppleReferenceRenderer.InvocationSignature,
                    () => AppleReferenceRenderer.TryRenderPage(
                        pdfPath, pageNumber, comparisonDpi, oracleTimeoutMs, userPassword));
                var appleResult = appleOutcome.Result;
                appleBmp = appleResult.Bitmap;
                entry.appleMs = appleResult.ElapsedMs;
                entry.appleStatus = appleResult.Status;
                entry.appleError = TruncNullable(appleResult.ErrorMessage, 200);
                ApplyOracleCacheFields(entry, "apple", appleOutcome);
                if (appleBmp != null)
                {
                    var (a, b) = MatchAndCompare(exciseBmp, appleBmp);
                    appleMetrics = (a, b);
                    entry.diffFractionApple = a;
                    entry.maeApple = b;
                    metrics.Add(("apple", a, b));
                }
            }

            if (metrics.Count == 0)
            {
                pageStopwatch.Stop();
                if (HasRecoveredMalformedContentDiagnostic(entry))
                {
                    entry.status = "RECOVERED_MALFORMED_CONTENT";
                    entry.errorPhase = "render";
                    entry.errorType = "RecoveredMalformedContent";
                }
                else if (exciseBmp != null)
                {
                    // excise rendered; no oracle did. That is NOT an excise
                    // failure — it is coverage without corroboration, and
                    // filing it beside genuine failures made excise look worse
                    // than the references when it had just outperformed them
                    // (#867). issue19484_1/2 are the case in point: mutool dies
                    // with a zlib error while excise decrypts and renders them,
                    // and Excise.Core.Tests has a regression test proving it.
                    entry.status = "EXCISE_ONLY";
                    entry.errorPhase = "oracle";
                    entry.errorType = "NoOracleRendered";
                }
                else
                {
                    entry.status = "ALL_ORACLES_REFUSED";
                    entry.errorPhase = "oracle";
                    entry.errorType = "AllOraclesRefused";
                }
                entry.diagnostic = AppendDiagnostic(entry.diagnostic, BuildOracleDiagnostic(entry));
                entry.elapsedMs = pageStopwatch.ElapsedMilliseconds;
                return entry;
            }

            var renderedOracles = new (string Name, SkiaSharp.SKBitmap? Bitmap)[]
            {
                ("mutool", mutoolBmp),
                ("pdftocairo", cairoBmp),
                ("ghostscript", ghostscriptBmp),
                ("pdfbox", pdfboxBmp),
                ("pdfium", pdfiumBmp),
                ("apple", appleBmp),
            };
            ApplyOracleDisagreementMetrics(entry, renderedOracles);
            ApplyPerceptualMetrics(entry, exciseBmp, renderedOracles);
            ApplyFontAwareMetrics(entry, exciseBmp, renderedOracles,
                GlyphCellsFor(doc, pdfPath, pageNumber, userPassword, oracleCache, oracleTimeoutMs, exciseBmp));

            // #1397(a): the headline is the WORST per-oracle disagreement, not
            // the best -- a minimum is a quorum of one, exactly what #932 ruled
            // out for the verdict. best/bestOracle are kept for the gating logic
            // below that intentionally wants the closest oracle.
            var (best, worst) = SelectHeadlineOracleMetrics(metrics);
            entry.diffFraction = worst.Diff;
            entry.mae = worst.Mae;
            entry.worstOracle = worst.Name;
            entry.diffFractionBest = best.Diff;
            entry.maeBest = best.Mae;
            entry.bestOracle = best.Name;
            var bestReference = best.Name switch
            {
                "mutool" => mutoolBmp,
                "pdftocairo" => cairoBmp,
                "ghostscript" => ghostscriptBmp,
                "pdfbox" => pdfboxBmp,
                "pdfium" => pdfiumBmp,
                "apple" => appleBmp,
                _ => null,
            };
            if (bestReference != null)
                ApplyCorpusVisualDiffClassification(entry, exciseBmp, bestReference);

            var passGhostscript = IsPassing(ghostscriptMetrics, maxDiffFraction, maxMae);
            var passPdfBox = IsPassing(pdfboxMetrics, maxDiffFraction, maxMae);
            var passPdfium = IsPassing(pdfiumMetrics, maxDiffFraction, maxMae);
            entry.comparedOracles = metrics.Count;
            entry.agreeingOracles =
                (passMutool ? 1 : 0)
                + (passCairo ? 1 : 0)
                + (passGhostscript ? 1 : 0)
                + (passPdfBox ? 1 : 0)
                + (passPdfium ? 1 : 0)
                + (IsPassing(appleMetrics, maxDiffFraction, maxMae) ? 1 : 0);
            // PASS used to require mutool AND pdftocairo by name. That let a
            // single deficient oracle veto agreement: 19 JBIG2-refinement pages
            // sat at PASS_ONE with mutool at diffFraction 0.93 / MAE 237-of-255
            // (identical on all 19 — the signature of one renderer emitting the
            // same degenerate output) while excise matched BOTH pdftocairo and
            // ghostscript. No amount of excise improvement could move them
            // (#865).
            //
            // Now: PASS when excise agrees with a MAJORITY of the oracles that
            // actually rendered. A lone corroborating oracle stays PASS_ONE —
            // single-source agreement is genuinely weaker evidence, which is
            // the distinction PASS_ONE exists to carry.
            var agreeingCount = entry.agreeingOracles.GetValueOrDefault();
            var comparedCount = entry.comparedOracles.GetValueOrDefault();
            var majorityAgrees = OracleMajorityAgrees(agreeingCount, comparedCount);

            if (!majorityAgrees)
            {
                ApplyReferenceCenterMetrics(
                    entry,
                    new (string Name, SkiaSharp.SKBitmap? Bitmap)[]
                    {
                        ("excise", exciseBmp),
                        ("mutool", mutoolBmp),
                        ("pdftocairo", cairoBmp),
                        ("ghostscript", ghostscriptBmp),
                        ("pdfbox", pdfboxBmp),
                        ("pdfium", pdfiumBmp),
                        ("apple", appleBmp),
                    },
                    maxDiffFraction,
                    maxMae);
            }

            if (majorityAgrees) entry.status = "PASS";
            else if (agreeingCount > 0 ||
                     entry.referenceCenterAgreement == true) entry.status = "PASS_ONE";  // single-source agreement
            else entry.status = "DIFF";

            // Ink LOCALITY, which the page-wide averages above cannot see
            // (#883), scored by MAJORITY of the oracles that rendered (#932).
            //
            // The first implementation compared against whichever single oracle
            // was CLOSEST to excise, and that is precisely backwards: it selects
            // the oracle most likely to share excise's omission — including one
            // that rendered nothing at all, which reports zero inked tiles and
            // therefore zero missing. Measured, not theorised: running every
            // oracle on every page (--oracle-policy always) made three pages go
            // MISSING_CONTENT -> PASS purely because a blanker oracle became
            // "best" (issue20062.pdf: 115/115 tiles missing vs mutool, 0/0 vs a
            // blank ghostscript).
            //
            // The fix for that was "compare against the MOST-inked oracle",
            // which swapped one quorum of one for another — and elected the
            // outlier by construction. See CompareInkLocalityByMajority for the
            // annotation evidence that made this the wrong reference.
            //
            // A majority is immune to both: a blank oracle is outvoted, and so
            // is a lone over-drawing one.
            var localityReferences = new[] { mutoolBmp, cairoBmp, ghostscriptBmp, pdfboxBmp, pdfiumBmp, appleBmp }
                .Where(bmp => bmp != null)
                .Select(bmp => bmp!)
                .ToArray();

            if (exciseBmp != null && localityReferences.Length > 0)
            {
                var locality = CompareInkLocalityByMajority(exciseBmp, localityReferences);
                ApplyInkLocalityVerdict(
                    entry,
                    locality,
                    localityReferences.Length,
                    CountComparableLocalityOracles(exciseBmp, localityReferences));
            }
            pageStopwatch.Stop();
            entry.elapsedMs = pageStopwatch.ElapsedMilliseconds;
        }
        catch (Exception ex)
        {
            pageStopwatch.Stop();
            entry.status = "COMPARE_ERROR";
            entry.errorPhase = "compare";
            entry.errorType = ex.GetType().Name;
            entry.errorMessage = Trunc(ex.Message, 200);
            entry.elapsedMs = pageStopwatch.ElapsedMilliseconds;
        }
        finally
        {
            exciseBmp?.Dispose();
            mutoolBmp?.Dispose();
            cairoBmp?.Dispose();
            ghostscriptBmp?.Dispose();
            pdfboxBmp?.Dispose();
            pdfiumBmp?.Dispose();
            appleBmp?.Dispose();
        }
        return entry;
    }
}
