# Benchmarks

The last measured numbers are in [`docs/performance.md`](../docs/performance.md).

Benchmarks grade quality and speed. They are not tests: `test-all.sh` never
run them, and a number from one machine never fails a build. Run one by name when you want
the grade. Benchmark runs use the NativeAOT bundle unless a run says otherwise, and every
reported number names its build shape (`bench_build_shape.py`).

**Ask before running the ones marked *screen*:** they drive live GUI apps and take the
keyboard, mouse and display.

## Speed and memory

| Run | Measures |
|---|---|
| `run-benchmarks.sh` | BenchmarkDotNet hot paths (`Excise.Benchmarks`) and the RenderTools benchmark suite; `--help` lists the modes |
| `run-reference-performance-bench.sh` | excise-cli against mutool and other renderers, a fresh process per timing |
| `profile-render.sh <pdf> [page] [dpi]` | where one page's render time goes (dotnet-trace, analysed by `profile_render_analyze.py`) |
| `reader_bench.py` *screen* | memory and CPU against Preview, Chrome and Acrobat on the same documents |
| `reader_speed_bench.py` *screen* | what the user sees: input to first and last changed frame, scroll smoothness, against the same readers |
| `run-gui-perf-scenarios.sh` *screen* | scripted GUI scenarios (launch, scroll, close) sampled from outside the app |
| `run-gui-perf-linux.sh` | the same scenarios on Linux, in a podman container |
| `run-windows-page-turns.ps1` *screen* | Page Down key to composed and rendered frame on Windows, from the `EXCISE_TURN_PROBE=1` probe (`summarize-turn-probe.py`) |

The JBIG2, fax and CMYK JPEG decoders alone, one Letter page at 300 dpi each:

```bash
bench/run-benchmarks.sh benchmarkdotnet --filter '*Decoder*'
```

In-test benchmarks, gated by an environment variable:

```bash
EXCISE_BENCH=1 dotnet test --project Excise.Rendering.Tests --filter-class '*PerformanceBenchmarkTests'
```

## Rendering quality

| Run | Measures |
|---|---|
| `run-render-quality-scan.sh` | rendering against the reference renderers over the contracted corpus |
| `run-render-step-compare.sh [--base <ref>] [--head <ref>]` | one renderer step (#2386): pixel diff of every contracted page between two commits, each changed page's distance to mutool, pdftocairo and PDFium before and after, and render time and RSS of both builds on the reference-performance fixtures |
| `run-annotation-bench.sh` | annotation rendering against every available reference renderer; opens encrypted fixtures with `tests/corpus-passwords.tsv` and lists any it cannot open as `NOT OPENED` |

## Copying text

| Run | Measures |
|---|---|
| `run-copy-bench.sh` | how much of a document survives copying it out of a PDF and pasting it: words, reading order, paragraphs, list numbers and levels, table cells, bold and italic, and links, each scored against the document the PDF was made from; whole documents and partial selections, as HTML, RTF and plain text. LibreOffice does the pasting, and with `--pages` also Pages, hidden. Needs LibreOffice and pandoc, and uses Chrome where it is installed; takes under a minute and no screen. `--help` says how it works and how to score other readers |
| `copy_from_readers.py` *screen* | copies the same PDFs out of Acrobat, Preview, Chrome and Firefox with real keystrokes, for `run-copy-bench.sh --readers`; with `--selections`, the partial selections out of Acrobat |
| `copy-from-preview.swift` | the partial selections as Preview copies them, from PDFKit, without a screen |
| `paste_into_apps.py` *screen* | pastes saved copies into LibreOffice and Pages with a real Paste, to check what opening the files shows |

`bench/copy_by_hand.py` copies the way a person does: it drags the mouse over the page or presses Cmd+A, then pastes the
live clipboard into LibreOffice and Pages. It takes over the screen, the mouse and the clipboard, about 25 seconds a copy.
A selection that runs over a page break doesn't work in Acrobat yet.

The sources and the partial selections are in `tests/copy-benchmark/`. `first-results.tsv` there is the run of
2026-12-25 on Linux (LibreOffice 24.2, pandoc 3.1.3, Chrome 159). The court opinions, the scan and the IRS publication
came later: their rows are from 2026-12-30, with 3.56.0. Other versions lay pages out differently, so compare two builds
of Excise on one machine: run the older one first, then the newer one with `--earlier`. A score is F1: it falls both for
what the copy lost and for what it made up. Missing words count under Words only.

"Whole" is stricter: the share of paragraphs that paste as exactly one paragraph, neither split nor joined to another.
It counts paragraphs of at least 15 words, because shorter ones hardly ever wrap.

The statutes in `tests/copy-benchmark/statutes/` are real: the official PDF, scored against the official HTML.
`tests/copy-benchmark/official/` has real pages for which there is no official text to score against (#2769): a Supreme
Court opinion, a district court order with line numbers and footnotes, a scan of a 1927 opinion with hidden text, and an
IRS publication in three columns. All are works of the U.S. Government; the comment at the top of each `.html` says
where the PDF came from and how the answer was checked. It is what is printed, never what Excise copied. A footnote stands
after the paragraph that has its number, as `<div class="footnote" data-number="1">`. The summary names each kind of
document "real" or "made", so the documents made for this benchmark are never mixed with published ones.

`--held-out` scores `tests/copy-benchmark/held-out/` instead: eight more official documents, two of them federal
contract clauses. Do not tune copying on them; they are there to show whether a fix works on documents it has not seen.
`first-results.tsv` there is the run of 3.29.0, and `readers-2026-12-25.tsv` is what Acrobat 26, Preview, Chrome and
Firefox gave for the same PDFs, copied by mouse and keyboard. `acrobat-script` is Acrobat driven by its own scripting;
it scores the same.

`readers-2026-12-25.tsv` is what Acrobat 26, Preview, Chrome and Firefox gave for the same PDFs on macOS 27, and what
real pastes of all of them, and of Excise's copies, gave in LibreOffice 26.8 and Pages 14.4. Pages got the PDFs that
LibreOffice made and the statutes. The tables by kind of document compare only the copies that every reader has.

The `rtf-pages` rows are the same copies opened in Pages 14.4 on a Mac, which is close to a paste but not one: the
clipboard is not used. Read them against the `source` rows, because Pages has losses of its own. It numbers the
headings of LibreOffice's RTF, drops its footnotes, and takes the plus off "+3.0%" in a table cell.

Decided for every document: running headers, page numbers and the line numbers of court papers count as added words, because the person who pastes has to
delete them; `(a)` left as typed text counts as right words but as a lost list item; a footnote's number may be there or
not; what stands in place of a formula is not scored; bold and italic in headings and captions are not scored, because
their style sets them. A word that a line end divides is whole in the answer; small capitals are capitals.

## Redaction

| Run | Measures |
|---|---|
| `REDACTION_BENCH=1 dotnet test --project Excise.Rendering.Tests --filter-class '*RedactionBenchmarkRunner'` | the redaction security grade, with the competitor redactors |
| [`redaction-quality/`](redaction-quality/README.md) | Excise, iText pdfSweep and PyMuPDF on the same 45 tasks with planted secrets, scored for leaks, clues and damage by readers that are not Excise's; also scores files made by hand in Acrobat Pro or Foxit |
| `bench-width-policy.py` | what a redaction's width policy does to the page and what it leaves behind |
| `archive-bench-run.sh`, `show-bench-history.sh` | keep and show the history of redaction bench runs |

Population change, 2026-12-18 (#1936): from this commit excise opens the encrypted fixtures that have a key in
`tests/corpus-passwords.tsv`, including the five itext `PdfEncryptingTest__cmp_encryptWithPassword*`, which earlier
runs recorded as `open:` errors. The oracles read a qpdf-decrypted copy; the competitor adapters take no password and
record "password-protected; adapter takes no password". History lines before and after this commit are not like for like.

## The code itself

| Run | Measures |
|---|---|
| `run-benchmarks.sh code-metrics` | complexity and coupling of the shipping code, from the .NET SDK's own rules, against the last recorded version |

A plain `run-benchmarks.sh` does this too, after the timings, and adds it to its report. It says which methods and types
got better or worse, matched by name, and never fails on a number. The records are in `bench/code-metrics/`, one for each
version. Add one after a release:

```bash
bench/run-benchmarks.sh code-metrics --record 3.38.0
```

`docs/code-metrics.md` says what the numbers mean.

## Inputs and helpers

| File | Does |
|---|---|
| `build-bench-tiers.py`, `verify-bench-tiers.sh` | build and check the tier manifests in `tests/bench-tiers/` (see `docs/BENCH_TIERS.md`) |
| `gen-redaction-weird-corpus.py` | the layout corpus `bench-width-policy.py` reads |
| `mine-hard-redaction-cases.py` | candidate rows for `tests/redaction-hard-cases.tsv` |
| `make-reader-bench-plans.sh`, `make-reader-bench-scan.py` | the reader bench's generated documents (`tests/reader-bench/bench.json`) |
| `build-screen-probe.sh` | builds the screen probe `reader_speed_bench.py` uses |
| `bench_build_shape.py` | reports whether a bundle is NativeAOT, ReadyToRun or JIT |
| `summarize-gui-perf.py`, `archive-gui-perf-run.sh` | summarise and keep GUI perf runs |
| `displaylink-preflight.py` | checks a display is available before a GUI run (Avalonia -6661) |
| `watch-excise-memory.sh` | kills an excise process whose memory crosses a threshold during a long run |

Corpus scans that hunt crashes rather than grade (`run-exploratory-corpus.sh`,
`run-deep-fuzz-sweep.sh`, `run-image-conformance-suite.sh`) stay in `scripts/` with the
corpus downloads they need.
