# Local tests

Two scripts run the tests. Everything else in `scripts/` is a tool you run by name.

| Script | Runs | When |
|---|---|---|
| `scripts/check.sh` | build with `-warnaserror`; Core, Cli, Avalonia, Ocr tests; the redaction architecture and oracle checks | before every push |
| `scripts/test-all.sh` | every test project (Rendering in two halves, App serially); the redaction floors and their selftests; extraction, copy-whitespace and advance parity; PDF 2.0 conformance; XAML resource keys and colour literals | before merging a big change or a release |

Both write logs to `logs/check_*` or `logs/test-all_*` and print one line per step.
`test-all.sh` keeps going after a failure and lists every failed step at the end.

## Pushing

```bash
scripts/check.sh && git push origin HEAD:develop
```

`check.sh` records a pass for the committed tree in `logs/check-pass/<tree id>` when
nothing is uncommitted. The pre-push hook (`scripts/pre-push-hook.sh`, called by the
stub in `.git/hooks/pre-push`) runs no tests: it accepts a commit whose tree has a
recorded pass, and refuses a push to `main` that is not a fast-forward to a `v*` tag,
and a `v*` tag whose version differs from the tree.

A slow run is usually a busy machine. Check `uptime` before blaming the tests.

## Why the redaction floors exist

A test whose reference tool (mutool, Ghostscript, pdftotext, qpdf…) is missing
skips, and `dotnet test` reports green. `test-all.sh` guards against that three ways:
`check-oracle-tools.sh` fails when a tool is missing, `check-oracle-tool-skips.sh`
fails when a Core oracle test skipped for a missing tool, and the floor scripts
(`check-oracle-floor.sh`, `check-redaction-suite-floor.sh`) fail when the number of
oracle or redaction results drops. Test corpora: `scripts/check-test-prereqs.sh`.

## Benchmarks

Benchmarks measure quality and speed. They are not tests and nothing runs them
automatically. Run one by name when wanted, for example:

- `scripts/run-benchmarks.sh suite` — rendering against reference renderers
- `scripts/run-reference-performance-bench.sh` — speed and memory against mutool and others
- `REDACTION_BENCH=1 dotnet test Excise.Rendering.Tests --filter FullyQualifiedName~RedactionBenchmarkRunner` — redaction security grade
- `scripts/run-annotation-bench.sh`, `scripts/run-image-conformance-suite.sh`, `scripts/run-render-quality-scan.sh`
- `scripts/reader_bench.py` — reader workflow grade against other PDF readers
- `scripts/run-exploratory-corpus.sh --corpus test-pdfs/pdfjs …` and `scripts/run-deep-fuzz-sweep.sh` — crash and conformance hunting on real PDFs

GUI benchmarks and GUI smokes take the screen; ask before running them.

## GitHub runners

`.github/workflows/linux.yml` and `windows.yml` run on a push to `develop`. They are
advisory, not required checks: they run excise on platforms the dev box cannot
(Windows printing, the Unix-socket single-instance channel, Linux with no Microsoft
fonts). `macos.yml` builds and tests on macOS. `release.yml` builds, checks and
packages every platform on a `v*` tag; `workflow_dispatch` is a dry run.
