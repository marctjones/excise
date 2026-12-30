# Test corpora

Every external corpus excise can use, why it is here, and how to get it.

**The data is never in git.** `test-pdfs/` and `tools/vendor/` are
gitignored; the *scripts* and the *registry* are tracked. A clean checkout can
rebuild every corpus it needs and store none of them. `scripts/corpus.sh
verify` enforces that — it fails if any registered destination is committable,
and runs in `t0`.

```bash
scripts/corpus.sh list                 # what exists, and what is here
scripts/corpus.sh fetch --tier core    # what the local suite needs
scripts/corpus.sh fetch pdfjs pdfium   # named
scripts/corpus.sh fetch --all          # core + extended + tool
scripts/corpus.sh du                   # disk used, and free space
scripts/corpus.sh remove <name> --yes  # guarded delete
```

The registry is [`tests/corpora.tsv`](../tests/corpora.tsv). Adding a row is
how a corpus becomes visible to the tool; there is no second list to update.

## Tiers

| tier | meaning |
|---|---|
| `core` | fetch these to run the suite as CI would |
| `extended` | larger or narrower; fetch when you need them |
| `tool` | oracle binaries and payloads, not PDFs |
| `planned` | recommended, no download script yet — the row cites the issue |

`planned` is deliberately an *error* to fetch, not a silent skip. A benchmark
that proceeds without the corpus it asked for reports coverage it does not
have.

## What we have

| corpus | size | what it catches |
|---|---:|---|
| **verapdf** | 156M | PDF/A + PDF/UA conformance; the broadest structural corpus |
| **isartor** | 8M | deliberate PDF/A-1b violations; malformed-input survival |
| **pdfjs** | 78M | Mozilla's regression history — fonts, encodings, encryption, forms |
| **pdfium** | 4M | Chrome's regression history |
| **smoke** | 11M | real government forms; the documents a user actually redacts |
| **poppler** | 14M | a fourth renderer's idea of hard |
| **federal** | 11M | everyday federal forms, AcroForm-heavy |
| **local-real-world** | 9M | long real documents |
| **xfa-forms** | 51M | real XFA forms from many authors; scripts, layout and filling |
| **xps-ofd** | 416M | Real XPS and OFD files from public test collections, and policy documents from www.gov.cn as OFD and PDF, to try [the readers](../Excise.Formats/README.md) by hand. Many OFD files hold people's data. Microsoft's own XPS tests are not fetched: they are in [Windows-driver-samples](https://github.com/microsoft/Windows-driver-samples/tree/main/print) under a license for internal tests on your own computers |
| **file-types** | 3M | XPS from Windows and Office, signed .p7m and DjVu books, for the bench that opens [every file type](../tests/file-types/README.md) |
| **altona / ghent** | 576M | print/colour and PDF/X; rendering fidelity only |
| **dlib-slovenia** | ~14M | dLib.si digitised scans with an invisible OCR text layer (render mode 3) — a redaction *leak carrier* for `HiddenTextDetector` / `audit`; Public Domain Mark only |

## What is tracked in git (excise-owned) — and what is not indexed

Three directories under `test-pdfs/` are committed rather than fetched: `pdf20/`
(25 image-filter probes), `generated-regressions/` (8 render probes) and
`sample-pdfs/` (3 real-world documents), 36 files and 2.9 MB in all. They are
**not in `tests/corpora.tsv`**, because `corpus.sh verify` requires every
registered destination to be gitignored, so the owned corpus currently has no
index, no provenance record and no per-file hashes. `redaction-adversarial/`
(generated) and `reader-bench/` are also unregistered.

Two things to know before adding to them: the `pdf20/` and
`generated-regressions/` files are render probes, not valid PDF 2.0 (all 32 lack
the trailer `/ID`; measured with the Arlington checker on 2026-09-20). The USGS
fact sheet in `sample-pdfs/` replaced a third-party report (#1731); its source
and licence basis are in that folder's `README.md`.

What belongs in git, how the corpora should be indexed and pinned, and the
conformance tooling that consumes them are in
[`CONFORMANCE.md`](CONFORMANCE.md).

## What we should add, and why

Chosen from the [PDF Association's index of 46 corpora](https://github.com/pdf-association/pdf-corpora)
by what each would catch **for a redaction tool**, not by size or fame.

**One is earned now** — it maps to an open defect with no corpus behind it:

| corpus | issue | why it matters here |
|---|---|---|
| **iText regression suite** | #1109 | ~4,000 classified PDFs including a good encrypted set — #1048 and #1095 run against nine fixtures today |

**Digital Library of Slovenia shipped** (#1108): `scripts/corpus.sh fetch
dlib-slovenia` fetches a small CURATED seed of dLib.si documents — historical
Slovenian print digitised as a page-image scan with an OCR'd text layer painted
over it in text render mode 3 (invisible), the classic redaction leak carrier
`HiddenTextDetector` / `audit` otherwise had no corpus for. Verified on the
seeds: e.g. `DOC-04EH0WRK` carries 2 invisible `3 Tr` runs over 2 scan images;
some seeds are image-only public-domain scans that exercise the OCR path
instead, and the script records which is which per file. dLib serves each PDF
from `/stream/<URN>/<UUID>/PDF` (session cookie + Referer required), and each
item's rights are re-checked at fetch — **only Public Domain Mark items are
downloaded** ([Rights.aspx?q=PDM](https://www.dlib.si/Rights.aspx?q=PDM): free
of copyright, reproduce/modify/distribute for any purpose, no permission
needed); a non-PDM seed is refused and trips the run. Not a mirror — dLib has
millions of items; extend `DLIB_SEEDS` in the script to grow the corpus.

**Two shipped** (#1112/#1113) as CURATED subsets, not mirrors — each corpus is
bulk (GovDocs1 ~1M mixed files, SafeDocs ~8M web PDFs), so the download scripts
fetch one source zip, keep only the bench-relevant subset, and drop the rest:

| corpus | fetch | the subset, and why |
|---|---|---|
| **GovDocs1** | `scripts/corpus.sh fetch govdocs1` | real .gov PDFs with extractable text, spread across distinct `/Producer`s and size-capped — redaction-*target* diversity (every producer lays glyphs out differently) plus real documents for the x-ray bad-redaction sweep. Public domain. |
| **SafeDocs** | `scripts/corpus.sh fetch safedocs` | only the PDFs `qpdf --check` flags as malformed-but-openable — removal-path *robustness*, the #1039 class (a tolerated construct that leaks and destroys text at once). Clean PDFs are dropped; GovDocs1 covers clean-and-diverse. Common Crawl ToU. |

**PDF/UA + Matterhorn shipped** (#1110): `scripts/corpus.sh fetch pdfua-matterhorn`
extracts the PDF_UA-1/PDF_UA-2 trees from the veraPDF corpus (CC BY 4.0) — 428
tagged PDFs, every one carrying `/StructTreeRoot`, `/ActualText` or `/Alt`, the
#636 carriers plus the Matterhorn structure-tree edge cases.

**One remains deferred to RC16**, with a trigger rather than a date:

| corpus | issue | trigger |
|---|---|---|
| GWG Processing Steps | #1111 | a measured optional-content leak or collateral case (and likely needs a GWG membership) |

Deliberately skipped entirely: PDF/VT, 3D, HisDoc1B, the table-recognition
sets. They test things excise does not claim to do.

## Real failed redactions

This benchmark compares what it recovers in memory and keeps only the verdict: found, guessed, missed or wrongly
reported. No recovered text goes into its results, its logs or the message of a failing test, because the documents
hold what a court or an agency withheld. **The rule is for the benchmark and its tests only, never for
`excise unredact`**, which shows everything it reads.

`scripts/download-unredaction-bench.sh` fetches public documents whose redaction failed, or that were released
twice with different redactions, into `test-pdfs/unredaction-bench/`. `tests/unredaction-bench/manifest.tsv` says
where each file comes from and why it may be used, and also lists the well-known cases that were left out, with the
reason. `tests/unredaction-bench/answers.tsv` says what was hidden, as hashes and never as text. Then
`scripts/download-unredaction-bench.sh --score` compares what `excise unredact` reads with those answers, and
saves the verdicts and the counts for each technique in `logs/unredaction-bench/`. `diff` two of those files to compare
two versions. Both commands run only when someone starts them.

## What does not exist

There is **no public PDF redaction benchmark**, and no public collection of
paired original/redacted documents. Checked: the PDF Association index has
none; the [PETS 2023 de-redaction artifact](https://github.com/maxwell-bland/deredaction)
ships one sample PDF and withholds its corpus deliberately; the
[Free Law Project's x-ray](https://github.com/freelawproject/x-ray) is a
detector with no shipped dataset; TAB is NLP text-anonymisation annotation,
a different layer entirely.

This is why we build our own — **RC13**, which scores redaction on Leak /
Collateral / Fidelity and compares excise against PyMuPDF, iText pdfSweep and a
raster baseline. **RC15** covers the other direction: what excise can read back
out of a redaction, its own or someone else's.
