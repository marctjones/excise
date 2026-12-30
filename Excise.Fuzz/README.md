# Excise.Fuzz

Coverage-guided fuzzing of `Excise.Core` and `Excise.Rendering` with SharpFuzz and libFuzzer (#2115). Nothing runs
it automatically; it is not in `excise.fast.slnf` or any gate.

## How to run

Needs Homebrew LLVM (`brew install llvm`); Apple's clang has no libFuzzer runtime. Corpora
come from the main checkout's `test-pdfs/` (`scripts/download-test-pdfs.sh` and friends).

```bash
scripts/fuzz.sh build              # publish, instrument, build the driver
scripts/fuzz.sh seed               # copy and minimise seeds for every target
scripts/fuzz.sh parser 20          # fuzz one target for 20 minutes
scripts/fuzz.sh repro parser .fuzz/findings/parser/exception-1a2b3c4d5e6f
scripts/fuzz.sh minimize parser .fuzz/findings/parser/exception-1a2b3c4d5e6f
```

`Excise.Fuzz list` names the targets; `FuzzTargets.cs` defines them. Most take a whole PDF. `content`,
`font`, `xfa` and the image decoders (`filters`, `ccitt`, `jbig2`, `dct`, `jpx`) take one payload and put
it in a fixed document, because a mutated PDF seldom gets past its own compression and offsets. `tiff` takes a
whole TIFF file; its seeds are in `Excise.Formats.Tests/Pictures/Tiff`.
`djvu` takes a whole DjVu file; its seeds are in `Excise.Formats.Tests/DjVu/Samples`.
`xps` and `ofd` take the parts of a package one after the other, because a mutated ZIP file fails at its checksums.
The target packs them first, and `Excise.Fuzz unpack <folder> <file>...` turns packages into such inputs. Their seeds are
the made files in `tests/file-types/files` and, when they are there, the small ones of `scripts/corpus.sh fetch xps-ofd`.
`redact` needs `mutool` and `pdftotext`. Logs go to `logs/fuzz-*.log`. Run at most three
targets at once: macOS allows about 4 MB of System V shared memory and each driver takes 1 MB.

## What is where

Everything generated is under `.fuzz/` (gitignored):

| Path | Contents |
|---|---|
| `bin/` | the published harness with `Excise.Core.dll`, `Excise.Rendering.dll` and the TIFF reader in `Excise.App.Shared.dll` instrumented; runs only under the driver |
| `plain/` | the same harness uninstrumented, for `repro`, limits and seed extraction |
| `libfuzzer-dotnet` | the driver, built from `native/libfuzzer-dotnet.cc` (vendored, MIT, patched for macOS) |
| `corpus/<target>/`, `corpus/<target>.manifest` | the minimised corpus and the list of what is in it |
| `findings/<target>/` | one file per finding |

## Findings

A target either returns or throws. A throw is fine when `AdversarialInputContract.IsGraceful`
accepts it; the harness compiles that same file, so the fuzzer and the regression tests agree.

| File | Meaning | Run continues? |
|---|---|---|
| `exception-<hash>` | a raw CLR exception; `<hash>` is the exception type plus the top excise frames, so each missing guard is saved once | yes |
| `oom-<hash>` | the managed heap hit the target's cap (`DOTNET_GCHeapHardLimit`) | yes |
| `leak-<hash>` | `redact` only: a clean redaction that mutool, pdftotext or the saved-file scanner still reads | yes |
| `resident-memory` | the process passed its heap cap plus 2 GB, so native memory ran away | restarted |
| `timeout-<sha1>` | the input ran past the target's time limit (libFuzzer `-timeout`) | restarted |
| `crash-<sha1>` | the .NET process died: stack overflow, fail-fast | restarted |

Targets run on a 1.5 MB stack, what a .NET pool thread has on macOS, so a recursion that would kill
the app is a crash here too. A decoder that merely throws is not a finding: `PdfDocument` catches it
and the image is skipped.

`redact` cannot see a word excise's own extraction never read, so a document that excise and mutool
read differently is not a finding; the extraction-parity tests cover those. Set `EXCISE_FUZZ_KEEP=<file>`
with `repro` to keep the redacted file and see what still reads the word. These
leaks are known and left alone; most come with no warning to the user:

- bytes of other objects swallowed by a damaged stream;
- the text of a page no reader draws, because a damaged key or reference disconnected it;
- a font whose raw codes happen to spell the word;
- a word only Poppler recovers from a damaged `/ToUnicode` stream;
- a word split by unprintable codes, which leave a gap on the page and which Poppler alone skips.

Each target's time and memory limits are constants in `FuzzTargets.cs` (#2122).

To turn a finding into a regression test (#2121), take these steps:

1. `minimize` it, then `repro` the `.min` file to confirm it still has the same class.
2. File a `bug` issue, with the `security` label for a crash on untrusted input.
3. Add the minimised bytes inline to a test in the matching test project, asserting
   `AdversarialInputContract.AssertGraceful` under `WithinBudget`.
