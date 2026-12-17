# Producer-sampled real-world corpus, first scan, 2026-12-17 (#2198 step 1)

222 public PDFs (1,212 pages) sampled by `/Producer` family from two research corpora, judged by the
perceptual verdict (#2189) against the reference renderers.

- Commit: `b880c6e3` (develop). macOS arm64, 150 dpi, a private Release build of `Excise.RenderTools`,
  references mutool, pdftocairo, Ghostscript, PDFBox 3.0.3, PDFium (out of process).
- Command: `render-quality-scan test-pdfs --contract-path-contains producer-sample/ --parallel 2 --page-mode all
  --oracle-cache-dir logs/render-quality/cache/oracle --excise-render-cache-dir logs/render-quality/cache/excise`
  (23 minutes). Raw report: `logs/render-quality/producer-sample-20261217.raw-corpus-scan.json` (not tracked).
- Fetch: `scripts/download-producer-sample.sh` from `test-pdfs/manifests/producer-sample.tsv`.

## The corpus

| Source | Licence | Files | Pages |
|---|---|---:|---:|
| GovDocs1 (.gov/.mil, 5 zips sampled: 000, 250, 500, 750, 950) | US public domain | 64 | 495 |
| SafeDocs CC-MAIN-2021-31 (zips 0000–0192, by the corpus's `pdfinfo` table) | Common Crawl Terms of Use, research | 158 | 717 |

Sampling:

- SafeDocs files were chosen from the corpus's own `pdfinfo` metadata, spread across producer strings and
  creation decades.
- GovDocs1 has no producer index, so 450 PDFs of 3 MB or less were fetched and classified with Poppler `pdfinfo`.
- Only zip members were fetched (HTTP range reads of the zip directory and of single members), never a whole
  archive. Total download was 388 MB; 136 MB was kept.
- Files were limited to 1–20 pages, not password-protected.
- First-page text was screened, with OCR for image-only files, and 12 personal-looking documents were dropped:
  a CV, a questionnaire naming a property owner, a private email, a VIN record, a probate notice, name-listing
  results tables, a land-registry extract, a home listing and a birth chart.

Creation decades: 1990s 74 pages, 2000s 550, 2010s 209, 2020s 259, unknown 120.

## Headline

| | Pages | Flagged | % |
|---|---:|---:|---:|
| Producer sample | 1,212 | **72** (37 colour, 16 ink, 19 both) | 5.9 |
| 12-16 baseline, `local-real-world` | 732 | 11 | 1.5 |
| 12-16 baseline, `federal` | 313 | 18 | 5.8 |

- Old rule: 1,201 PASS, 6 PASS_ONE, 4 DIFF, 1 MISSING_CONTENT.
- Not judged: 2 blank pages.
- `scripts/triage-corpus-nonpass.sh`: 0 excise-side gaps (excise rendered every page an oracle rendered),
  0 corroborated refusals.

By source: GovDocs1 36 flagged of 495 pages, SafeDocs 36 of 717. By decade, 2000s files carry 37 of the 72.

## By producer family

Families with no flagged page:

| Family | Files | Pages |
|---|---:|---:|
| libreoffice | 7 | 28 |
| corel | 6 | 56 |
| excel | 6 | 26 |
| chrome-skia | 5 | 27 |
| quartz | 5 | 19 |
| 30 more families (unclassified "other", fop, aspose, canva, crystal, dompdf, foxit, framemaker, ilovepdf, mpdf, nitro, pdf-xchange, pdfium, prince, publisher, reportlab, tcpdf, wkhtmltopdf, mupdf, poppler, pdfbox, …) | 2–7 each | 405 |

Families with flagged pages:

| Family | Files | Pages | Flagged pages | Flagged files |
|---|---:|---:|---:|---:|
| ghostscript (dvips / Aladdin) | 7 | 46 | 27 | 2 |
| scanner | 11 | 49 | 15 | 3 |
| acrobat (PDFWriter, Paper Capture, Pro DC) | 9 | 83 | 9 | 3 |
| word | 20 | 146 | 7 | 1 |
| quarkxpress | 6 | 30 | 3 | 2 |
| indesign | 11 | 54 | 2 | 2 |
| pdftex | 10 | 40 | 2 | 2 |
| fpdf | 2 | 6 | 2 | 1 |
| distiller | 10 | 51 | 1 | 1 |
| pagemaker | 7 | 55 | 1 | 1 |
| powerpoint | 7 | 70 | 1 | 1 |
| acrobat-pdfmaker | 2 | 6 | 1 | 1 |
| none | 4 | 15 | 1 | 1 |

Modern office and web producers came through clean. The defects come from old producers (Ghostscript bitmap
fonts, PDFWriter) and from scanners.

## Flagged groups

Each group was checked by eye against mutool and Ghostscript renders. Extracted text was compared against
mutool and pdftotext.

| Group | Pages | What a reader sees | Issue |
|---|---:|---|---|
| Large images drawn small: 300 dpi CCITT/JBIG2/JPEG scans, and dvips/Ghostscript **Type 3 bitmap fonts** whose glyphs are image masks | 50 | Scan text and TeX-era body text broken up and faint at reading zoom; mutool area-averages (checked 0085134 p2, 0162132 p4, 500284 p5) | #2228 (evidence added) |
| Non-embedded `Verdana` / `Tahoma,Bold` TrueType (Acrobat PDFWriter 4.05) | 7 | Gaps inside words ("im proved", "GAI N"); bold lost (checked 000270 p6) | **#2241** new |
| DeviceN `[/Yellow /Black]` with Acrobat's Type 4 tint transform (Acrobat Pro DC magazine) | 2 | Sidebar drawn solid black, its text hidden (checked p1; minimal repro in the issue) | **#2239** new |
| CCITT stencil masks with `/BlackIs1 true` (Samsung scanner MRC) | 1 | Every text block a dark box with light text (checked) | **#2240** new |
| Mis-numbered xref section (`xref 1 7` starting with object 0's free entry) | 1 | Page blank, reported PASS (checked) | #2233 (sighting added) |
| pdfTeX 0.14h page (render flag: small colour difference) | 1 | Render not examined; **extraction** fuses words in this file (below) | none for the render; #2242 for the text |
| Minor, not examined: CMYK/JPX photo tone (Quark p1 opened: photo slightly warmer than mutool), single small colour or font-substitution blocks (PowerPoint, PageMaker, Distiller/Applixware), a low-resolution indexed image enlarged without `/Interpolate` (excise nearest-neighbour, mutool smooths; spec permits both, see #2227) | 10 | Not examined beyond the Quark page and the enlarged image | none; recheck after the ICC intent work (#2224) |

Flagged by the font-aware verdict only (#2189 phase 2), perceptual OK: 23 more pages.

- 8 are #2241: the rest of `000270`, plus `0133844` p2, a PageMaker flyer with non-embedded `Verdana,Bold`
  ("VI LDBJERG", bold lost).
- `250033` p8, `0181983` p1 (ReportLab) and `0067301` p3 (dompdf) were opened and match mutool to the pixel
  by eye.
- The remaining 12 were not examined.
- All 23 are `NEEDS_REVIEW` in the contracts, not pinned.

### Text against the references (#2198 rule; CLAUDE.md rule 5)

Method: for every flagged page, the words that mutool **and** pdftotext both extract were compared with
`excise text`. Excise's `=== Page N ===` header was stripped.

- **Fused words, confirmed redaction miss (#2242).** On `500018.pdf` (pdfTeX 0.14h) excise drops the word
  spaces where TJ gaps are about 0.235 em ("andDEXaredoingO(k)workinthisstage"); 615 of 2,176 agreed words are
  missing. `excise redact … "DEX are doing"` reports `Redacted 0 occurrence(s)` and exits 0. pdftotext and
  mutool still find the phrase in the output.
- **Split words (#2242).**
  - "k u m u l a t i f" in an Acrobat Paper Capture OCR layer (`0028057`, `950225`).
  - "T E X A S C O - O P" in letter-spaced InDesign caps (`0082167`).
  - "Fr om", "concer ned" (`500844`).
  - 1,042 stray single letters in `0126272`.
  - Redact-by-search still removes "kumulatif" and "From the Administrator" (checked with pdftotext
    afterwards), so search tolerates the inserted spaces. Copy and export do not.
- **Ligatures.** Excise emits `ﬁ` (U+FB01) where both references decompose to "fi" (`500018`, `500024`).
  Noted in #2242.
- The Type 3 bitmap-font files (`500976`, `0085134`) extract as junk in excise, mutool **and** pdftotext: the
  fonts have no Unicode mapping. This is not an excise-specific gap.
- The other flagged pages agree with the references to within a few words, or have no text layer.

## Contracts

`test-pdfs/rendering-contracts/producer-sample/` has one contract per file, covering every page by excise's
page count, with ranges.

- Pages that both verdicts pass, and that the old rule passes, carry the reference-agreement baseline (PASS,
  PIXEL_EXACT or MATCHES_ACCEPTED_REFERENCE), like the 12-13 contracts.
- 100 pages are `NEEDS_REVIEW` with **no** `ExpectedRawStatus` pin: 72 perceptual, 23 font-aware only, and
  5 PASS_ONE pages. The sixth PASS_ONE page, `950225` p2, is already perceptual. Pages in a filed group carry
  the issue number.
- Every contract's page set equals `excise info`'s page count, checked for all 222 files.
  `RenderingContractCoverageTests` cannot check this from a worktree because it reads the main checkout.
- Strict `render-quality-classify` over the raw report with only these contracts: PASS, 0 departures,
  0 unscanned or uncontracted pages.

## Left open

- #2198 step 2 (government forms, open books and reports) and step 3 (generator container) were not started.
- Not examined: the 10 minor perceptual pages, 12 font-aware-only pages, and the render flags on `500018`.
- 5 PASS_ONE pages of `safedocs/0126272.pdf` (non-embedded NewBaskerville; references disagree) are unreviewed.
- The scan took 23 minutes at `--parallel 2`, about 20 s per 22 pages at the start and slower on the heavy
  SafeDocs files. An all-contracts strict scan grows by about that much.
- Until `scripts/download-producer-sample.sh` is run in the main checkout, a hand-run all-contracts strict
  scan (`bench/run-render-quality-scan.sh --strict-contracts`) reports these 1,212 contract pages as never
  scanned. `RenderQualityStrictScanTests` scans a fixed corpus list, so it is unaffected.
- Scans run on macOS only. Non-embedded fonts use the system's substitutes (#2191), so #2241 may look different
  on Windows and Linux.
