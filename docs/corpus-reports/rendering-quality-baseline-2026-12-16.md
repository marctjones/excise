# Rendering quality baseline, 2026-12-16 (#2190)

The R1 baseline: the whole contract set judged by the old pass rule and by the perceptual verdict (#2189).

- Commit: `33c0cf13` (develop). macOS arm64, 150 dpi, every reference renderer (mutool, pdftocairo,
  Ghostscript, PDFBox, PDFium).
- Command: `bench/run-render-quality-scan.sh --output logs/render-quality/baseline-20261216.json
  --oracle-cache-dir logs/render-quality/cache/oracle --excise-render-cache-dir logs/render-quality/cache/excise`
  (about 75 minutes). Raw report: `logs/render-quality/baseline-20261216.raw-corpus-scan.json` (not tracked).
- Perceptual verdict: a page is flagged when excise's closest reference differs on more than 10% of the
  inked pixels, or on more than 2% of marked 8x8 blocks by ΔE76 > 10, **and** by more than twice the
  median difference between pairs of references.

## Headline

| Rule | Pages | Passing | Flagged |
|---|---:|---:|---:|
| Old rule (10% of all pixels, 64/255) | 6,749 | 6,730 PASS | 19 NEEDS_REVIEW |
| Perceptual verdict | 6,749 | 5,943 OK | **496** (462 colour, 16 ink, 18 both) |

Of the 496 flagged pages, 494 were PASS and 2 were PASS_ONE under the old rule. Not judged: 232 blank pages,
69 with no comparable render, 9 with only one comparable reference.

## By corpus

| Corpus | Pages | Flagged | % |
|---|---:|---:|---:|
| pdfjs | 1,279 | 318 | 24.9 |
| ghent | 286 | 77 | 26.9 |
| verapdf-corpus | 2,719 | 23 | 0.8 |
| federal | 313 | 18 | 5.8 |
| smoke | 306 | 17 | 5.6 |
| local-real-world | 732 | 11 | 1.5 |
| altona | 81 | 10 | 12.3 |
| pdfua | 433 | 7 | 1.6 |
| pdfium | 405 | 7 | 1.7 |
| poppler | 98 | 6 | 6.1 |
| itext | 30 | 2 | 6.7 |
| sample-pdfs, pdf20, generated-regressions, encrypted, xfa-real | 67 | 0 | 0 |

136 distinct files. One file, `pdfjs/freeculture.pdf`, holds 270 of the 496.

## What the flagged pages are

Checked by eye against mutool where noted.

| Group | Pages | What an office reader sees | Issue |
|---|---:|---|---|
| `pdfjs/freeculture.pdf` (embedded Type 1 book font) | 270 | Words broken apart and run together in justified text (checked p20) | #2195 |
| `producingoss.pdf`, `business-success…` (non-embedded Times) | 11 | Italic "f" drawn as a bar; a space after every apostrophe (checked p43) | #2196 |
| IRS 1040 instructions, Pub 509 (federal + smoke copies) | 34 | Blue link text drawn darker and more purple (checked 1040 p2) | #2193 |
| Ghent and Altona print test suites | 87 | CMYK, spot colour and ICC cases; mostly beyond the office bar | #2192, #2193 |
| veraPDF / Isartor PDF/A fixtures | 23 | Separation/DeviceN and transparency colour | #2192 |
| pdfua 7.18.1-t02 highlight | 5 | Highlight annotation drawn paler, square ends (checked pass-a) | to triage |
| Other single fixtures (pdfium, poppler, itext, pdfjs) | 66 | Not yet checked | to triage |

The two text defects (#2195, #2196) are in the renderer only: `excise text` extracts those pages correctly.

## Known limits of the verdict

- On text pages the references disagree about ink placement by 20–45% (anti-aliasing and hinting), so the
  ink measure rarely fires there. Text displacement shows up through the colour blocks instead, so a
  COLOUR_DIFF page can be a text defect (#2195). The kind label is a hint, not a diagnosis.
- Scans run on macOS only; non-embedded fonts use the system's substitutes, so Windows and Linux can differ (#2191).
- The contract set is weighted toward specification test suites; office documents are the federal, smoke,
  local-real-world and sample-pdfs corpora (1,377 pages).
