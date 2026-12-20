# Excise.Fuzz

Coverage-guided fuzzing of `Excise.Core` with SharpFuzz and libFuzzer (#2115). Nothing runs
it automatically; it is not in `excise.fast.slnf` or any gate.

## How to run

Needs Homebrew LLVM (`brew install llvm`); Apple's clang has no libFuzzer runtime. Corpora
come from the main checkout's `test-pdfs/` (`scripts/download-test-pdfs.sh` and friends).

```bash
scripts/fuzz.sh build              # publish, instrument Excise.Core, build the driver
scripts/fuzz.sh seed               # copy and minimise seeds for every target
scripts/fuzz.sh parser 20          # fuzz one target for 20 minutes
scripts/fuzz.sh repro parser .fuzz/findings/parser/exception-1a2b3c4d5e6f
scripts/fuzz.sh minimize parser .fuzz/findings/parser/exception-1a2b3c4d5e6f
```

Targets: `parser`, `xref`, `content`, `text` (`scripts/fuzz.sh` with no arguments lists
them; `FuzzTargets.cs` defines them). Logs go to `logs/fuzz-*.log`. Run at most three
targets at once: macOS allows about 4 MB of System V shared memory and each driver takes 1 MB.

## What is where

Everything generated is under `.fuzz/` (gitignored):

| Path | Contents |
|---|---|
| `bin/` | the published harness with `Excise.Core.dll` instrumented; runs only under the driver |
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
| `timeout-<sha1>` | the input ran past the target's time limit (libFuzzer `-timeout`) | restarted |
| `crash-<sha1>` | the .NET process died: stack overflow, fail-fast | restarted |

Each target's time and memory limits are constants in `FuzzTargets.cs` (#2122).

To turn a finding into a regression test (#2121), take these steps:

1. `minimize` it, then `repro` the `.min` file to confirm it still has the same class.
2. File a `bug` issue, with the `security` label for a crash on untrusted input.
3. Add the minimised bytes inline to a test in the matching test project, asserting
   `AdversarialInputContract.AssertGraceful` under `WithinBudget`.
