# Local tests

Run these only when Marc asks. Nothing runs before a commit, merge or push, which are plain git.
Everything else in `scripts/` is a tool you run by name.

| Command | Runs |
|---|---|
| `dotnet build excise.sln && dotnet test --solution excise.fast.slnf --no-build && dotnet test --project Excise.Rendering.Tests --no-build --filter-trait "Kind=Unit" && dotnet test --project Excise.Copy.Tests --no-build --filter-trait "Kind=Unit"` | the build (warnings are errors, from `Directory.Build.props`); Core, Cli, Avalonia, Redaction and Pages tests; the Rendering tests tagged `Kind=Unit` (no external tool or corpus, ~20 s); the Copy tests tagged `Kind=Unit` (scorer and constructed copy path, no corpus or LibreOffice) |
| `scripts/test-release.sh` | one Debug build, the fast set without `RenderingContractCoverageTests`, then Rendering `Kind=Unit`, then Copy `Kind=Unit`. `--app`, `--print`, or `--encryption` add that suite. `--app` and `--print` cannot run together. Does not run `test-all.sh`, a corpus scan, Copy `Kind=Corpus`, or `release.yml`. A Copy corpus skip is not a full copy pass |
| `scripts/test-all.sh` | every test project (Rendering in two halves, Copy as Unit then Corpus/Oracle, App serially); the redaction floors and their selftests; extraction, copy-whitespace and advance parity; PDF 2.0 conformance. A Copy corpus skip is not a full copy pass |

Checks on the repository's own files (the redaction pipeline's architecture, an independent oracle
for every redaction leak assertion, XAML resource keys, chrome colour literals, standard-14 width
sync, gitignored sources, the shared fixture locator) are xunit tests in
`Excise.Core.Tests/Repository/`, so they run with the fast set.

Ownership measurements (file, type and function length, partial-file spread, mixed
feature areas) are xunit tests in `Excise.Repository.Tests`. Run them by name:
`dotnet test --project Excise.Repository.Tests --output Detailed`. They advise: the output
lists what is new or larger than recorded, and no finding fails the suite. A long file that
is still one job is reported, not treated as an automatic split. `CoreFolderLinksTests` there is the
exception: it fails on a new link between two folders of `Excise.Core`.

Opening every kind of file that File > Open offers is one class, `OpenEveryFileTypeTests` in `Excise.App.Tests`
(about 45 seconds). Its files and their list are in [`tests/file-types/`](tests/file-types/README.md).

Function, type and module metrics (lines, cyclomatic complexity, nesting depth,
parameter count, outside types, Halstead measures, maintainability index) come from
`tools/Excise.Metrics`. Run `dotnet run --project tools/Excise.Metrics`. The command
prints every function and type. The repository suite lists the same worst rows.
Current findings do not fail the build. Agents: `skills/excise-code-metrics/SKILL.md`.

The .NET SDK's own code-metrics rules (CA1502, CA1505, CA1506) list what is past their limits with
`dotnet build excise.sln --no-incremental -p:CodeMetrics=true`. See `docs/code-metrics.md`.

Tests run on Microsoft.Testing.Platform, opted in by `global.json`; each test project is an
executable. `dotnet test` shows live progress and ends with the failures and a summary.
Select tests with `--filter-class`, `--filter-method` or `--filter-namespace` (wildcard `*`,
case-insensitive, repeat to OR; `--filter-not-*` excludes). A filter that matches nothing
exits 8. `--output Detailed` prints a line per test; `--report-xunit-trx` writes a trx.

`test-all.sh` logs to `logs/test-all_*`, prints one line per step, keeps going after a
failure and lists every failed step at the end.

## Where files go

| Kind of file | Place |
|---|---|
| Throwaway output of a test or a CLI run | A folder or file of its own in the system temp folder, deleted when the test ends |
| Results worth keeping | `logs/`, which git ignores. `scripts/clean-test-artifacts.sh` keeps the newest `test-all` runs |
| Builds that `bench/run-render-step-compare.sh` keeps | `logs/render-step-cache/`, the four used last |
| Downloaded test PDFs | A folder in `test-pdfs/` that git ignores, listed in `tests/corpora.tsv` |
| Packaged builds | `dist/` |
| Settings of an app that a test starts | A temporary home folder, never the user's own |

Nothing goes in the home, Desktop, Documents or Downloads folder.

## Native ABI

There is no `Excise.Native.Tests` project. `scripts/test-all.sh` runs `scripts/test-native-lib.sh`
when `clang` is on the path. That script builds the shared library and drives it from outside .NET:
`Excise.Native/tests/api_test.c`, `smoke.c`, and `test_ctypes.py`. If `clang` is missing, `test-all.sh`
prints `skip  native-lib (no clang)` and continues. A skip there is not a native ABI pass.
The fast set and `scripts/test-release.sh` do not run this suite. See `docs/native-api.md`.

## Skips

The test sources have 764 skip sites (`Assert.Skip`, `Assert.SkipWhen`, `Assert.SkipUnless`).
559 name a missing corpus or fixture. 81 name a missing oracle or tool. Every skip has a reason;
`SkipReasonTests` checks that. A missing corpus still skips, so a green fast run or release run
can hide a suite that never ran. A run that skipped the corpus is not a full pass.
`test-all.sh` keeps floors that fail when oracle or redaction results drop.

## Oracle tools and the redaction floors

An oracle test checks excise against an independent tool (mutool, Ghostscript,
pdftocairo, pdftotext, qpdf). If the tool is missing the test **fails**
(`Excise.TestSupport/TestSupport/OracleTools.cs`). The macOS runner installs the tools the
fast set needs; the Linux and Windows runners set `EXCISE_ALLOW_MISSING_ORACLES=1` to
skip instead. A missing corpus still skips, so
`test-all.sh` keeps two floors that fail when the number of oracle or redaction results
drops: `check-oracle-floor.sh` and `check-redaction-suite-floor.sh`. Test corpora:
`scripts/check-test-prereqs.sh`.

## Printing

`scripts/run-print-tests.sh` (Linux, Mac) and `scripts/run-print-tests.ps1` (Windows) print through the
system's real print path and check what the printer received: pages, range, paper, orientation, copies,
the look of each sheet against excise's own drawing, and planted hidden content. On Linux and a Mac the
printer is a pretend network printer on a queue that is removed afterwards; on Windows it is
"Microsoft Print to PDF". Nothing goes to a real printer and the default printer stays as it is.

They skip the system's print dialog and give its answers instead. On Windows, `-Dialog` also works the
real dialog and its preview, which takes the mouse and keyboard. `windows-printing.yml` runs both on
GitHub when started by hand.

## Benchmarks

Benchmarks measure quality and speed. They are not tests and nothing runs them
automatically. They live in `bench/`; [`bench/README.md`](bench/README.md) lists each one
and how to run it, including the two in-test benchmarks (`REDACTION_BENCH=1`,
`EXCISE_BENCH=1`).

Corpus scans that hunt crashes and conformance gaps on real PDFs are also run on request:
`scripts/run-exploratory-corpus.sh --corpus test-pdfs/pdfjs …`, `scripts/run-deep-fuzz-sweep.sh`
and `scripts/run-image-conformance-suite.sh`. So is the comparison with other tools on 440 damaged and
hostile files (`EXCISE_DAMAGED_FILES=1`, three minutes): [`tests/damaged-files/README.md`](tests/damaged-files/README.md).

GUI benchmarks and GUI smokes take the screen; ask before running them.

## GitHub runners

`linux.yml`, `windows.yml`, `windows-printing.yml` and `macos.yml` in `.github/workflows/` start only by hand, never on a
push. The first two run excise on platforms the dev box cannot
(Windows printing, the Unix-socket single-instance channel, Linux with no Microsoft
fonts). `release.yml` builds, checks and
packages every platform on a `v*` tag. Do not dispatch it before the tag: the tag is the one package build.
