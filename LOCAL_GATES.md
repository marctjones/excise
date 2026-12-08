# Local tests

Two scripts run the tests. Everything else in `scripts/` is a tool you run by name.

| Script | Runs | When |
|---|---|---|
| `scripts/check.sh` | build with `-warnaserror`; `dotnet test excise.fast.slnf` (Core, Cli, Avalonia, Ocr) | before every push |
| `scripts/test-all.sh` | every test project (Rendering in two halves, App serially); the redaction floors and their selftests; extraction, copy-whitespace and advance parity; PDF 2.0 conformance | before merging a big change or a release |

Checks on the repository's own files (the redaction pipeline's architecture, an independent oracle
for every redaction leak assertion, XAML resource keys, chrome colour literals, standard-14 width
sync, gitignored sources, the shared fixture locator) are xunit tests in
`Excise.Core.Tests/Repository/`, so they run with the fast set.

Both write logs to `logs/check_*` or `logs/test-all_*` and print one line per step.
`test-all.sh` keeps going after a failure and lists every failed step at the end.

## Pushing

```bash
scripts/check.sh && git push origin HEAD:develop
```

Running `check.sh` before a push is on whoever pushes; the macOS runner repeats it, with
the oracle tools installed, on every push to `develop`. The pre-push hook
(`scripts/pre-push-hook.sh`, called by the stub in `.git/hooks/pre-push`) runs no tests:
it refuses a push to `main` that is not a fast-forward to a `v*` tag, and a `v*` tag whose
version differs from the tree.

A slow run is usually a busy machine. Check `uptime` before blaming the tests.

## Oracle tools and the redaction floors

An oracle test checks excise against an independent tool (mutool, Ghostscript,
pdftocairo, pdftoppm, pdftotext, qpdf). If the tool is missing the test **fails**
(`Excise.Core.Tests/TestSupport/OracleTools.cs`). The macOS runner installs the tools the
fast set needs; the Linux and Windows runners set `EXCISE_ALLOW_MISSING_ORACLES=1` to
skip instead. A missing corpus still skips, so
`test-all.sh` keeps two floors that fail when the number of oracle or redaction results
drops: `check-oracle-floor.sh` and `check-redaction-suite-floor.sh`. Test corpora:
`scripts/check-test-prereqs.sh`.

## Benchmarks

Benchmarks measure quality and speed. They are not tests and nothing runs them
automatically. They live in `bench/`; [`bench/README.md`](bench/README.md) lists each one
and how to run it, including the two in-test benchmarks (`REDACTION_BENCH=1`,
`EXCISE_BENCH=1`).

Corpus scans that hunt crashes and conformance gaps on real PDFs are also run on request:
`scripts/run-exploratory-corpus.sh --corpus test-pdfs/pdfjs …`, `scripts/run-deep-fuzz-sweep.sh`
and `scripts/run-image-conformance-suite.sh`.

GUI benchmarks and GUI smokes take the screen; ask before running them.

## GitHub runners

`.github/workflows/linux.yml` and `windows.yml` run on a push to `develop`. They are
advisory, not required checks: they run excise on platforms the dev box cannot
(Windows printing, the Unix-socket single-instance channel, Linux with no Microsoft
fonts). `macos.yml` builds and tests on macOS. `release.yml` builds, checks and
packages every platform on a `v*` tag; `workflow_dispatch` is a dry run.
