# Rendering quality rescan, 2026-12-18 (develop @06ff1445)

R1 (milestone 176) full rescan after waves 3–5 and #2157. Covers #2190's follow-up rescan and the producer-sample corpus of #2198.

## Method

- `bench/run-render-quality-scan.sh --oracles all --oracle-policy always`, Release scanner, all 4,645 work items (7,939 pages). The producer-sample contracts (222 PDFs, 1,212 pages) are included.
- References: mutool, pdftocairo, Ghostscript, PDFBox 3.0.3 and PDFium (out of process). The three `EXCISE_*` variables pointed at the main checkout's `tools/vendor`.
- Oracle cache: `logs/render-quality/cache/oracle`, with 39,003 hits and 492 misses. The excise render cache was new (`cache/excise-06ff1445`).
- Corpus: the main checkout's `test-pdfs`, read in place, with this branch's contracts (identical to develop's). The oracle cache key includes each PDF's absolute path and mtime (`Program.RenderCache.cs`, `GetCachePath`). A copied corpus therefore misses every cached reference, so a copy cannot reuse the cache.
- Baseline: `logs/render-quality/rescan-20261218-7351b3ef-allrefs.raw-corpus-scan.json`, the last full scan with all five references. On every shared page the two scans used the same reference set (`perceptualReferences`, `comparedOracles` and each reference's status are unchanged), so verdict changes come from excise.
- "Flagged" means any `perceptualStatus` or `fontAwareStatus` other than `OK`, `BLANK`, `UNKNOWN` or `NO_VERDICT`. Pages are matched by (path, page).
- Raw output: `logs/render-quality/rescan-20261218-06ff1445.{json,raw-corpus-scan.json,log}`.

## Before and after

| | pages | perceptual flagged | font-aware flagged |
|---|---|---|---|
| Contract set @7351b3ef | 6,747 | 23 | 28 |
| Contract set @06ff1445 | 6,727 | **7** | **12** |
| Producer sample @7351b3ef | 1,212 | 5 | 5 |
| Producer sample @06ff1445 | 1,212 | **4** | **4** |

- The contract set lost 20 pages to fixture changes (`acc-global-compensation-report.pdf`, 19 pages, replaced by `usgs-fs-2020-3001-…`, 4 pages; `bug_644.pdf` page 0 became page 1). None of these pages is flagged in either scan.
- Flagged on either verdict: 33 → 16. **17 pages went from flagged to OK, and 0 went from OK to flagged.**
- The brief's figures (36 contract flags after wave 4, 72 producer flags in the first scan) came from earlier scans with fewer references. The 7351b3ef five-reference baseline is the comparable one.

## Flagged → OK (17)

| page | was |
|---|---|
| ghent …/1-CMYK/Patches/GWG170_JPEG2000_compression_DeviceCMYK_X4.pdf p1 | COLOUR_DIFF |
| pdfjs/22060_A1_01_Plans.pdf p1 | COLOUR_DIFF |
| pdfjs/bug1019475_1.pdf p1 | COLOUR_DIFF |
| pdfjs/bug1703683_page2_reduced.pdf p1 | COLOUR_DIFF |
| pdfjs/bug852992_reduced.pdf p1 | COLOUR_DIFF |
| pdfjs/colorspace_atan.pdf, colorspace_cos.pdf, colorspace_sin.pdf p1 | COLOUR_DIFF |
| pdfjs/issue11279.pdf p1 | INK_AND_COLOUR_DIFF |
| pdfjs/issue12213.pdf p1 | INK_AND_COLOUR_DIFF |
| pdfjs/issue13325_reduced.pdf p1 | INK_AND_COLOUR_DIFF |
| pdfjs/issue4398.pdf p1 | COLOUR_DIFF |
| poppler/unittestcases/some-text-pgp_signed.pdf p1 | COLOUR_DIFF (+GLYPH_PLACEMENT_DIFF) |
| poppler/unittestcases/stroke-alpha-pattern.pdf p1 | COLOUR_DIFF |
| producer-sample/safedocs/0002177.pdf p1 | COLOUR_DIFF (+TEXT_COLOUR_DIFF) |
| veraPDF PDF_A-1b 6-2-3-3-t01-fail-o.pdf, -fail-p.pdf p1 | COLOUR_DIFF |

## OK → flagged

None.

## Still flagged (16), by cause

| group | pages | finding | issue |
|---|---|---|---|
| Preblended soft mask `/Matte` not handled | producer-sample/safedocs/0017129.pdf p7 | PowerPoint picture reflections drawn grey (228) where all four references draw near-white (248–250) | #2268 |
| ICCBased v2 display-RGB image colour | pdfjs/freeculture.pdf p1 | Cover title red drawn (240,1,33); mutool, pdftocairo, PDFium and Ghostscript all draw (237,64,51). Not a regression: the excise colour difference has been unchanged since 12-16, and the page became visible once five references cut the spread | #2269 |
| JPX DeviceCMYK image colour | producer-sample/govdocs1/000142.pdf p1, p4 | Photo 8–14 levels off; the four references agree within 3; vector CMYK on the page matches | #2270 |
| Partial overprint simulation, Gray/K over DeviceN | ghent …/2-SPOT/Patches/GWG030_Gray_K_black_OP_X1.pdf p1 | 4 of 12 tests show the failure X (the patch's ReadMe is the oracle); mutool shows none. pdftocairo, PDFium and Ghostscript do not simulate overprint | #2271 |
| The references disagree with each other | altona technical2_x4 p1; pdfium/bug_861842 p1; pdfjs/issue11150_reduced, issue19550, issue19695, issue20453 p1; pdfjs/annotation-line-without-appearance-empty-Rect p1; veraPDF PDF_A-4 6-2-10-5-t01-fail-g p1 | Reference spread is high (issue19695: mutool and PDFium draw nothing, pdftocairo draws Greek, excise draws Latin with accents), or the difference is glyph weight within that spread (issue11150, 6-2-10-5) | none |
| Malformed input, excise more lenient | pdfium/pixel/direct_content_stream.pdf p1 (direct `/Contents` stream); veraPDF PDF_A-4 6-2-2-t03-fail-a p1 (`/CS0 cs` with no `/CS0` resource: excise keeps black, the references use 0.7 grey) | Invalid files, not office documents | none |
| Image edge rows | producer-sample/safedocs/0042374.pdf p1 | Full-page scanned JPEG; differences are 1-px rows at the top edge (y 1–5); visually identical | none |

Extracted text on the four flagged producer pages matches mutool word for word, so none of them is redaction-relevant (the #2198 rule).

## Contracts

`scripts/triage-corpus-nonpass.sh` on the new raw output found no new excise-side gap. Its listed items (certificate-encrypted iText files, the two PDFium R5/R6 password files, PDFBOX-4352-0) were the same at 7351b3ef.

Two expectations departed. Both are improvements and are pinned on this branch:

- `altona/eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf` p7: PASS_ONE → PASS (4/5 references agree, was 2/5).
- `ghent/…/2-SPOT/Patches/GWG041_White_OP_x3.pdf` p1: PASS_ONE → PASS (5/5, already PASS at 7351b3ef).

## Issues

- Filed (R1): #2268, #2269, #2270, #2271.
- #2190 was already closed. This rescan is recorded there as a comment.
- #2198 stays open. Its "Done when" also needs step 2 (government forms and openly licensed books, about 50 files) and step 3 (the generator container). The brief called the producer-sample rescan "step 3", but in the issue's numbering the producer sample is step 1.
