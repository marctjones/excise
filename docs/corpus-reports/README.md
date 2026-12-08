# Rendering Quality Reports

The preferred rendering gate is the contract-driven quality scanner. It runs
real-world corpus PDFs through excise plus reference oracles (`mutool draw`,
`pdftocairo`, Ghostscript/GhostPDF, Apache PDFBox, and PDFium
where configured), then evaluates the result against per-PDF JSON contracts in
`test-pdfs/rendering-contracts/`.

```bash
./bench/run-render-quality-scan.sh --page-mode all --oracles all
```

The quality report deliberately separates raw pixel comparison from the release
decision:

| Column | Meaning |
|---|---|
| `rawStatus` | Mechanical oracle comparison: `PASS`, `PASS_ONE`, `DIFF`, or a non-rendering status. |
| `releaseStatus` | Release gate result: `PASS`, `BLOCKED`, or `NEEDS_REVIEW`. |
| `qualityStatus` | Rendering-quality judgment: `PIXEL_EXACT`, `TARGET_MATCH`, `MATCHES_ACCEPTED_REFERENCE`, `REFERENCE_REFUSAL_ACCEPTED`, `EXCISE_BETTER_THAN_REFS`, `ACCEPTED_LIMITATION`, `NON_RENDERABLE_ACCEPTED`, `FAIL`, or `NEEDS_REVIEW`. |
| `pixelAgreement` | Whether excise matched all required references, the chosen target, some references, no references, or the page is not comparable. |
| `referenceSituation` | Whether references agree, disagree, refuse, are incomplete, are known lossy/wrong, or are not applicable. |
| `targetBasis` | Why the page is judged this way: reference renderer, reference consensus, PDF spec, semantic quality standard, resource policy, or malformed-input policy. |
| `targetRenderer` | Chosen reference renderer when one renderer is the documented target. |
| `rootCause` | Improvement cluster such as JPX alpha, color management, font/text, page box, transparency, image oracle disagreement, malformed input, or resource policy. |
| `improvementPriority` | Follow-up priority: `P0`, `P1`, `P2`, or `NONE`. |
| `confidence` | Classification confidence: `HIGH`, `MEDIUM`, or `LOW`. |

This avoids the old ambiguity where `PASS_ONE` could mean “good enough,”
“matches the intended reference,” “references disagree,” or “accepted for
release but still lower quality than the best renderer.”

## Password-Protected PDFs

Known corpus passwords belong in the per-PDF rendering contract as the top-level
`Password` field. The contract-driven scanner loads those values into an
in-memory password manifest before opening the PDF, then passes the same user
password to excise and each configured reference oracle. This keeps encrypted
fixtures in normal page-rendering comparison instead of classifying them as
`PASSWORD_REQUIRED`.

Current documented password fixtures:

| PDF | User password |
|---|---|
| `pdfjs/bug1782186.pdf` | `Hello` |
| `pdfjs/issue15893_reduced.pdf` | `test` |
| `pdfjs/issue3371.pdf` | `ELXRTQWS` |
| `poppler/unittestcases/Gday garçon - open.pdf` | `garçon` |
| `poppler/unittestcases/PasswordEncrypted.pdf` | `password` |
| `poppler/unittestcases/PasswordEncryptedReconstructed.pdf` | `test` |
| `poppler/unittestcases/encrypted-256.pdf` | `user-secret` |

Legacy raw scans can still use `--password-manifest path/to/passwords.tsv`,
but new rendering-quality work should prefer the JSON contract `Password`
field so page selection, expectations, password handling, and release
classification stay together.

## Legacy Raw Scanner

`excise corpus-scan` and `scripts/run-exploratory-corpus.sh` still exist for raw
oracle exploration and sharded long runs. They can emit `PASS` / `PASS_ONE` /
`DIFF` reports, and the shell driver still supports TSV page, password, and
expectation manifests for compatibility. New release-quality rendering status
should use `render-quality-scan` and JSON contracts instead.

Each raw scanner entry records excise's render result for one page, plus the
per-oracle diff metrics and oracle statuses. Page-1 reports therefore have one
entry per PDF; sampled and exhaustive reports have multiple entries per PDF.

Entries also include timing diagnostics when produced by current tooling:
`elapsedMs` for the page, `pdfElapsedMs` for the whole PDF, and per-phase
`renderMs`, `mutoolMs`, `cairoMs`, `ghostscriptMs`, `pdfboxMs`, and
`pdfiumMs` when those oracles run. Failures include `errorPhase`
(`open`, `render`, `oracle`, `compare`, or `scan`) and may
include a `diagnostic` snapshot for wall-clock timeouts. The merge script
prints the slowest pages and failure diagnostics into the run log.

Use aggregate hotspot reports when deciding what to optimize. Slow PDF/page
names are reproduction evidence, not the priority list. The corpus hotspot
command rolls raw scan entries up by shared code path: excise render/cache read,
reference render/cache read, and compare/classify overhead. For release
benchmarking, the `benchmark-suite` command also emits speed, reference
fidelity, text extraction, RMSE/SSIM, and redaction-completeness reports while
keeping MuPDF, Poppler, Ghostscript, PDFBox, and PDFium as external subprocess
tools only.

For the newest local raw scan and GUI display reports, use the benchmark
wrapper:

```bash
bench/run-benchmarks.sh
```

To run only the release-grade benchmark report:

```bash
bench/run-benchmarks.sh suite \
    --output-dir logs/benchmarks/latest-suite \
    --page-limit 8 \
    --oracles all \
    --fail-on-regression
```

The suite writes `benchmark-report.json`, `benchmark-pages.csv`,
`benchmark-hotpaths.json`, and `benchmark-report.md`. The default wrapper also
writes `latest-performance-baseline.json` and
`latest-performance-baseline.md`, which index the suite, corpus, and GUI
display/workflow hotspot artifacts for release evidence. In CI, `--oracles
none` is used for the deterministic synthetic gate; local release runs use
installed reference CLIs when present.

```bash
dotnet run --project tools/Excise.RenderTools/Excise.RenderTools.csproj -c Debug -- \
    corpus-hotspots logs/render-quality/local-real-world-books.raw-corpus-scan.json \
    --output logs/render-quality/local-real-world-corpus-codepath-hotspots.json
```

The GUI display harness records per-page phase timings in its incremental JSON
reports. Use `gui-display-hotspots` to rank GUI/test-display phases such as
viewer render/capture, image-source diff, opacity checks, and visual-surface
checks across all pages.

```bash
dotnet run --project tools/Excise.RenderTools/Excise.RenderTools.csproj -c Debug -- \
    gui-display-hotspots Excise.App.Tests/bin/Debug/net10.0/UI/test-output/gui-display-suite-*.json \
    --output logs/render-quality/gui-display-codepath-hotspots.json
```

The GUI workflow performance test records interaction timings such as document
open, navigation, zoom, thumbnail loading, search, and redaction preview state
publication in `gui-workflow-suite-*.json`. The same phase-hotspot aggregator
can rank those workflow phases.

```bash
dotnet run --project tools/Excise.RenderTools/Excise.RenderTools.csproj -c Debug -- \
    gui-display-hotspots Excise.App.Tests/bin/Debug/net10.0/UI/test-output/gui-workflow-suite-*.json \
    --output logs/render-quality/gui-workflow-codepath-hotspots.json
```

| Status | Meaning |
|---|---|
| `PASS` | excise matches both mutool and pdftocairo within thresholds |
| `PASS_ONE` | excise matches at least one available oracle, but not both primary oracles (engine-specific quirk or unsettled reference split, not a clear excise bug) |
| `DIFF` | excise disagrees with every available rendered oracle |
| `PARSE_ERROR` | excise can't open the PDF (parser limitation) |
| `DECODE_ERROR` | excise opened the PDF but a stream, image, or content decode path failed during rendering |
| `TIMEOUT` | per-PDF wall-clock budget exceeded |
| `ALL_ORACLES_REFUSED` | reference engines cannot render the page |
| `RECOVERED_MALFORMED_CONTENT` | excise rendered bounded valid content after skipping malformed page-content streams; tracked as robustness coverage, not focused visual-fidelity work |
| `EMPTY_DOC` | 0 pages |
| `COMPARE_ERROR` | bitmap-comparison crashed |
| `SCANNER_CRASH` | a one-PDF recovery subprocess exited before writing a report |

## Test layers

The rendering harness deliberately has separate layers:

| Layer | Command | What it answers |
|---|---|---|
| Fast raw trend scan | `./scripts/run-exploratory-corpus.sh --page-mode first` | Broad raw oracle signal, one page per PDF |
| Contract smoke scan | `./bench/run-render-quality-scan.sh --page-mode first --oracles ghostscript` | Quality/report vocabulary over the contracted PDFs without full corpus cost |
| Focused contract scan | `./bench/run-render-quality-scan.sh --contract-root-cause ALTONA_P7 --page-mode all --oracles all` | Re-run one root-cause cluster through the normal contract/password/oracle/report pipeline |
| Sampled quality scan | `./bench/run-render-quality-scan.sh --page-mode sample --oracles all` | Common later-page regressions with target renderer/root-cause classification |
| Exhaustive release scan | `./bench/run-render-quality-scan.sh --page-mode all --oracles all --strict-contracts` | Every page of every contracted corpus PDF with release, quality, pixel-agreement, reference-situation, and root-cause summaries |

Release validation should use `sample` while investigating and `all` before
declaring rendering quality final.

`--strict-contracts` is what makes the scan a **gate** rather than a report
(#1519). It makes uncontracted pages show up as `NEEDS_REVIEW` instead of
silently inheriting default classifications, and it makes the command exit
non-zero when any of these is true:

| the command fails when | why |
|---|---|
| a page departs from its pinned `ExpectedRawStatus` | the ratchet. A change is not automatically bad — DIFF → PASS is an improvement. Triage, then re-pin |
| a scanned page has no contract | a page nobody pinned cannot depart from anything |
| a scanned page matched no expectation | the contract lookup and the expectation lookup disagreed about it |
| a contract page was never scanned | an under-downloaded corpus, a timeout, or classifying a filtered report against the whole contract tree |
| a page's raw status is `EXCISE_SIDE_GAP` | an oracle rendered what excise refused: the one unambiguous excise defect. Fails **even when a contract pins it** — re-pinning it would excuse the defect |
| `failures` is non-empty (release/quality FAIL) | a backstop, see the caveat below |
| zero pages were scanned | a scan of nothing is not a passing scan |

Unreviewed `PASS_ONE` is **reported, not gated**: it is a triage backlog rather
than a rendering defect. `scripts/report_gates.py` prints the count with a
prior-run delta on the run's IMPROVE line, but that is a number to read, not a
floor — a growing backlog does not fail the row.

⚠️ The load-bearing term is the expectation departure, **not** `failures`. A
contract's pinned `QualityStatus` / `ReleaseStatus` overwrite the
runtime-inferred ones, and every checked-in page contract pins `ReleaseStatus:
PASS` with no `QualityStatus: FAIL` — so `failures` is empty by construction for
a contracted page. The expectation comparison survives pinning because there the
pin *is* the expectation.

Before 2026-09-16 the exit code was `missingContractPages == 0` alone, so the
`render-quality-scan` row of tier `full` could not go red for any rendering
defect while its own manifest note claimed it failed on departure. That the
verdict can now fail is proven by `scripts/test-render-quality-verdict.sh`
(a `SELFTEST` row in `t0`) and `Excise.Cli.Tests/RenderQualityVerdictTests.cs`.
Without `--strict-contracts` nothing is gated, which is what keeps the
investigate-and-look-at-pages runs above usable.

Focused development should still use the contract scanner rather than temporary
TSV manifests. Use `--contract-root-cause`, `--contract-path-contains`,
`--contract-owner`, or `--contract-issue` to select a subset from the normal
contract tree while preserving contract passwords, expected raw statuses,
quality classifications, and reference-target metadata.

`--extra-oracles ghostscript` is the default. Use `--extra-oracles none` to
reproduce the older MuPDF+Poppler-only reports, or `--extra-oracles all` to add
Ghostscript, PDFBox, and PDFium where locally configured. PDFBox can be enabled
with `EXCISE_PDFBOX_JAR=/path/to/pdfbox-app.jar`; PDFium can be enabled with
`./scripts/download-pdfium.sh` (or `EXCISE_PDFIUM_LIB=/path/to/libpdfium`).

## Corpus Tiers

| Corpus | Downloader | Default path | Purpose |
|---|---|---|---|
| Smoke government corpus | `scripts/download-smoke-corpus.sh` | `test-pdfs/smoke` | Small gating set used by unit/differential tests. Keep this stable so normal test runs do not gain surprise fixtures. |
| Federal everyday corpus | `scripts/download-federal-corpus.sh` | `test-pdfs/federal` | Manifest-driven release-quality corpus with source URL, category, agency, license basis, page count, and SHA-256 for each official `.gov` PDF. |
| Optional local real-world books | `scripts/setup-local-real-world-corpus.sh` | `test-pdfs/local-real-world` | Local personal/reference reading PDFs such as OSS books. PDFs stay ignored by git; committed manifests/contracts let Marc's machine run every-page renderer and GUI display checks without redistributing the documents. |
| pdf.js corpus | `scripts/download-pdfjs-corpus.sh` | `test-pdfs/pdfjs` | Broad bug-reproduction corpus for exploratory fidelity scans. |
| Poppler corpus | `scripts/download-poppler-corpus.sh` | `test-pdfs/poppler` | Poppler's public regression test-data repository, including rendering fixtures and reference assets. |
| Generated implementation regressions | `scripts/generate-rendering-regression-fixtures.py` | `test-pdfs/generated-regressions` | Small excise-authored PDFs generated from focused debugging hypotheses. These are checked in and contract-covered so future fixes cannot regress known-good simplified cases. |
| Standards image/filter corpus set | `scripts/download-standards-image-corpora.sh` | `test-pdfs` | Meta-downloader for pdf.js, Poppler, veraPDF, Isartor, smoke/federal, and Altona print/color PDFs. Ghent is registered as a manual source because the public page does not expose a stable direct archive URL. |

The federal everyday corpus manifest lives at
`test-pdfs/manifests/federal-everyday-corpus.json`. It currently includes IRS
tax forms/publications, State Department passport forms, USCIS I-9, CMS-40B,
CDC public-health material, and SCOTUS opinions. The legal basis is recorded per
entry as official U.S. federal government work under 17 USC 105.

Download or refresh it with:

```bash
./scripts/download-federal-corpus.sh
```

Download or refresh Poppler's public regression corpus with:

```bash
./scripts/download-poppler-corpus.sh
```

Populate the optional local book corpus from already-present local files with:

```bash
./scripts/setup-local-real-world-corpus.sh
```

Run its focused every-page renderer-quality scan without kicking off the full
corpus:

```bash
./bench/run-render-quality-scan.sh \
    --corpus test-pdfs \
    --contract-root-cause LOCAL_REAL_WORLD_BOOK_BASELINE \
    --page-mode all \
    --oracles all \
    --parallel 4 \
    --large-pdf-shard-pages 64 \
    --output logs/render-quality/local-real-world-books.json
```

Run the matching GUI display check over the same local contract group. Use the
chunked wrapper for the full book set so long documents do not trip the xUnit
per-test timeout, each chunk writes its own incremental JSON report, and the
wrapper emits a final code-path hotspot summary:

```bash
scripts/run-local-real-world-gui-display.sh
```

Tune chunk size when working on slower machines or while doing other local work:

```bash
EXCISE_LOCAL_REAL_WORLD_GUI_CHUNK_SIZE=75 \
    scripts/run-local-real-world-gui-display.sh
```

For release-candidate rendering checks against this tier, run the CLI scanner
directly so the output path and timeout are explicit:

```bash
dotnet run --project Excise.Cli/Excise.Cli.csproj -c Debug -- \
    corpus-scan test-pdfs/federal \
    --output logs/federal-corpus-report.json \
    --page-mode sample \
    --dpi 72 \
    --parallel 2 \
    --pdf-timeout-ms 30000
```

## Image and Filter Conformance

Image/filter rendering coverage is driven by
`test-pdfs/manifests/pdf-image-feature-matrix.json`. The matrix lists the
required buckets for PDF image rendering: DCT/JPEG, JPX/JPEG 2000, JBIG2,
CCITT, Flate/LZW/RunLength image streams, image masks, soft masks, explicit
decode arrays, ICCBased/CMYK/Indexed/Lab/Separation/DeviceN color spaces, and
bounded resource-policy cases.

Download or refresh the current public corpus set with:

```bash
./scripts/download-standards-image-corpora.sh
```

Add the large Altona 2.0 PDF/X-4 technical pages with:

```bash
./scripts/download-standards-image-corpora.sh --include-large
```

Build an image feature inventory without running renderers:

```bash
./scripts/build-image-feature-inventory.py \
    --corpus test-pdfs \
    --matrix test-pdfs/manifests/pdf-image-feature-matrix.json \
    --output logs/image-conformance/inventory.json \
    --page-manifest logs/image-conformance/all-image-pdfs.tsv
```

Run a focused differential rendering scan for a feature bucket:

```bash
./scripts/run-image-conformance-suite.sh \
    --feature filter:JBIG2Decode \
    --page-mode all \
    --oracles all
```

Omit `--feature` to scan every PDF where the inventory found an image stream.
The runner writes raw pixel results, quality-classified results, and JBIG2
capability metadata under `logs/image-conformance/`.

## Latest snapshot

See `Excise.Rendering.Tests/bin/Debug/net10.0/exploratory-report-all.json` for
the full current data; below is the headline breakdown from the 2026-06-18
release-quality run against the current pdf.js corpus download. This snapshot
used `--page-mode all`, so the count is one result per rendered page.

Command:

```bash
scripts/run-exploratory-corpus-tmux.sh --session excise-corpus-release-20260618-cff-all -- \
    --page-mode all \
    --pdf-timeout-ms 120000 \
    --chunk-parallel 2 \
    --per-chunk-parallel 1
```

Run log: `logs/exploratory-corpus_20260618_142358/run.log`.

The run merged all 14 expected chunk reports. One native chunk process exited
with `SIGBUS` before writing its slice; serial retry reproduced the failure,
then isolated one-PDF recovery rebuilt the missing chunk and produced a complete
report with no `SCANNER_CRASH` entries.

| Status | Count | % of 1,275 pages |
|---|---|---|
| PASS | 830 | 65.1% |
| PASS_ONE | 353 | 27.7% |
| DIFF | 57 | 4.5% |
| MALFORMED_PDF | 21 | 1.6% |
| DECODE_ERROR | 6 | 0.5% |
| UNSUPPORTED_ENCRYPTED | 3 | 0.2% |
| UNSUPPORTED_COMPRESSION | 2 | 0.2% |
| RESOURCE_LIMIT | 1 | 0.1% |
| ALL_ORACLES_REFUSED | 1 | 0.1% |
| INVALID_PAGE_GEOMETRY | 1 | 0.1% |

At the PDF level, 601 of 682 files have only `PASS`/`PASS_ONE` visual results,
46 files have at least one `DIFF`, and 35 files are classified non-visual
failures only.

### Post-#503 focused validation

After the Type1C/CFF custom glyph-name fix for #503, a focused all-pages scan
over the three affected PDFs (`TAMReview.pdf`, `issue11878_reduced.pdf`, and
`freeculture.pdf`) completed 385 page results:

| Status | Before | After |
|---|---:|---:|
| PASS | 80 | 97 |
| PASS_ONE | 275 | 276 |
| DIFF | 30 | 12 |

`TAMReview.pdf` improved from 18 `DIFF` pages to 23 `PASS` pages. The remaining
12 focused `DIFF` pages are unchanged: all 10 pages of the 3x3 pt
`issue11878_reduced.pdf` fixture plus pages 171 and 255 of `freeculture.pdf`.
The full 2026-06-18 all-pages run confirmed that `TAMReview.pdf` no longer has
`DIFF` pages in the release corpus.

The 2026-06-18 sampled gate also completed after isolated recovery of native
chunk crashes:

| Status | Count | % of 753 sampled page results |
|---|---:|---:|
| PASS | 620 | 82.3% |
| PASS_ONE | 51 | 6.8% |
| DIFF | 47 | 6.2% |
| MALFORMED_PDF | 21 | 2.8% |
| DECODE_ERROR | 6 | 0.8% |
| UNSUPPORTED_ENCRYPTED | 3 | 0.4% |
| UNSUPPORTED_COMPRESSION | 2 | 0.3% |
| RESOURCE_LIMIT | 1 | 0.1% |
| TIMEOUT | 1 | 0.1% |
| INVALID_PAGE_GEOMETRY | 1 | 0.1% |

**Current `DIFF` clusters (57 pages across 46 PDFs):**

* **21 — single-page pdf.js issue repros.** Mixed isolated rendering edge cases
  from pdf.js issue fixtures; the top outliers include large color/shape misses
  such as `issue12007_reduced.pdf`, `issue10339_reduced.pdf`,
  `issue14814.pdf`, `issue13931.pdf`, and `issue15716.pdf`.
* **10 — tiny reduced fixture.** `issue11878_reduced.pdf` remains `DIFF` on all
  10 pages, but the PDF is only 3x3 pt and is not representative of ordinary
  human-readable documents.
* **7 — transparency, mask, and color residuals.** Includes `S2.pdf`,
  `alphatrans.pdf`, `160F-2019.pdf`, `issue1905.pdf`, and related color/image
  cases. The DCT/JPEG soft-mask release blocker is fixed, but this cluster still
  needs targeted follow-up before claiming high-fidelity image/transparency
  parity.
* **7 — JBIG2 refinement fixtures.** The large missing-JBIG2 bucket is gone;
  remaining JBIG2 diffs are concentrated in symbol/text refinement edge cases.
* **6 — Mozilla Bugzilla repros.** Mixed single-page PDF engine edge cases.
* **4 — forms/annotation appearance.** `issue1350.pdf`, `issue269_1.pdf`, and
  `issue269_2.pdf` remain as focused appearance/fidelity work.
* **2 — isolated `freeculture.pdf` pages.** Pages 171 and 255 remain `DIFF` out
  of 352 pages.

**Non-visual failures (35):**

* 21 `MALFORMED_PDF` — malformed headers/xrefs, invalid seek offsets,
  generation-number parsing, overflow, and fuzzed stream syntax.
* 6 `DECODE_ERROR` — render-time parser/decode limitations such as unresolved
  stream `/Length` references and malformed content streams.
* 3 `UNSUPPORTED_ENCRYPTED` — password-protected files or encryption variants
  outside current unattended rendering support.
* 2 `UNSUPPORTED_COMPRESSION` — compressed archive methods outside the current
  input reader.
* 1 each: `RESOURCE_LIMIT` and `INVALID_PAGE_GEOMETRY`. The previous
  `ALL_ORACLES_REFUSED` entry (`bomb_giant.pdf`) is now classified as
  `RECOVERED_MALFORMED_CONTENT`: excise renders the valid prefix and skips the
  malformed JBIG2 page-content streams.

**`PASS_ONE` (353) — excise sides with one oracle:**

These are **not clear excise bugs** — they're cases where the two
reference engines disagree among themselves, or one reference renderer
refuses while excise can still be compared against the other.

## Re-running

The chunked driver runs in ~3 minutes wall-clock with conservative
parallelism on a 30 GB / 8-core machine:

```bash
./scripts/run-exploratory-corpus.sh \
    --chunks 14 \
    --chunk-parallel 2 \
    --per-chunk-parallel 4 \
    --pdf-timeout-ms 15000
```

If a high-parallelism chunk exits before writing its slice JSON, the driver
retries the missing chunk serially. If the chunk still cannot complete, it
falls back to isolated one-PDF subprocesses and records deterministic per-PDF
process exits as `SCANNER_CRASH` entries instead of silently dropping the
slice.

The merge step at the end produces a fresh
`Excise.Rendering.Tests/bin/Debug/net10.0/exploratory-report-<mode>.json`.
For compatibility, `--page-mode first` also writes
`exploratory-report.json`, which can be copied here to track progress
over time.
