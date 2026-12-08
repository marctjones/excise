#!/usr/bin/env bash
# Every test project, plus the redaction floors and parity checks. Run it before
# merging a big change and before a release; scripts/check.sh is the push check.
# Expect 20-30 minutes on an idle machine. It keeps going after a failure and
# lists every failed step at the end.
#
# Benchmarks are not tests and are not run here. Run them by name when wanted,
# e.g. scripts/run-benchmarks.sh, scripts/run-annotation-bench.sh,
# REDACTION_BENCH=1 dotnet test Excise.Rendering.Tests --filter FullyQualifiedName~RedactionBenchmarkRunner,
# dotnet test Excise.Rendering.Tests --filter 'FullyQualifiedName~PerformanceBenchmarkTests|FullyQualifiedName~MemoryBenchmarkTests'.
set -uo pipefail
cd "$(git rev-parse --show-toplevel)" || exit 1
[ -d "$HOME/.dotnet" ] && export PATH="$HOME/.dotnet:$PATH"

out="$PWD/logs/test-all_$(date +%Y%m%d_%H%M%S)"
mkdir -p "$out"
start=$(date +%s)
failed=()

step() {
    local name="$1"; shift
    local t=$(date +%s)
    if "$@" >"$out/$name.log" 2>&1; then
        echo "ok    $name ($(( $(date +%s) - t ))s)"
    else
        echo "FAIL  $name ($(( $(date +%s) - t ))s), log: $out/$name.log"
        tail -15 "$out/$name.log"
        failed+=("$name")
    fi
}
# t <name> <project> [dotnet test args]: one test run, its trx at $out/<name>.trx.
t() {
    local name="$1" proj="$2"; shift 2
    step "$name" dotnet test "$proj/$proj.csproj" --no-build --blame-hang-timeout 10m \
        --logger "trx;LogFileName=$out/$name.trx" "$@"
}
trx() { echo "--trx $out/$1.trx"; }

step build dotnet build excise.sln -warnaserror
if [ "${failed[*]:-}" = build ]; then echo "build failed; nothing else can run"; exit 1; fi
# A missing reference tool turns the oracle tests into skips; fail here instead.
step oracle-tools scripts/check-oracle-tools.sh

t Excise.Core.Tests Excise.Core.Tests
t core-oracles Excise.Core.Tests --filter 'FullyQualifiedName~_WhenAvailable'
t Excise.Cli.Tests Excise.Cli.Tests
t Excise.Avalonia.Tests Excise.Avalonia.Tests
t Excise.Ocr.Tests Excise.Ocr.Tests
# Rendering in two halves that leave out only the benchmark classes.
t rendering-deterministic Excise.Rendering.Tests \
    --filter 'FullyQualifiedName!~Corpus&FullyQualifiedName!~Differential&FullyQualifiedName!~Benchmark'
t rendering-oracles Excise.Rendering.Tests --filter 'FullyQualifiedName~Differential|FullyQualifiedName~Corpus'
# App.Tests is serial by design (#363): nothing else may run beside it.
t app-oracles Excise.App.Tests --filter 'FullyQualifiedName~IndependentExtractor|FullyQualifiedName~IndependentRenderer|FullyQualifiedName~IndependentTools|FullyQualifiedName~IndependentPdftotextOracle|FullyQualifiedName~PdfsigReportsValidUntrustedSignature|FullyQualifiedName~RevealRasterizedHidden_FindsTextHiddenByOverlayInsideImage|FullyQualifiedName~RunMakeSearchable_ThenOnCompleted_MakesScanSearchable|FullyQualifiedName~RealWorldForm_RemoveThenSaveAs_DropsThePageAndKeepsTheAcroFormIntact'
t Excise.App.Tests Excise.App.Tests

# Redaction (CLAUDE.md "Redaction is security-critical"): the oracle tests ran
# rather than skipped, and the redaction suites kept their size.
step redaction-architecture scripts/verify-true-redaction.sh
step redaction-oracles scripts/check-redaction-oracles.sh
step core-oracle-tool-skips scripts/check-oracle-tool-skips.sh --label Excise.Core.Tests $(trx Excise.Core.Tests)
step rendering-oracles-floor scripts/check-oracle-floor.sh "$out/rendering-oracles.trx" 4000 "rendering Differential+Corpus"
step app-oracles-floor scripts/check-oracle-floor.sh "$out/app-oracles.trx" 13 "App.Tests independent-oracle"
step core-oracles-floor scripts/check-oracle-floor.sh "$out/core-oracles.trx" 14 "Core.Tests tool-gated"
step redaction-suites-floor scripts/check-redaction-suite-floor.sh --label "redaction suites (trx union)" \
    --select --run-dir "$out" --sln excise.sln --discover \
    $(trx Excise.Core.Tests) $(trx Excise.Cli.Tests) $(trx Excise.Avalonia.Tests) $(trx Excise.Ocr.Tests) \
    $(trx rendering-deterministic) $(trx rendering-oracles) $(trx Excise.App.Tests) \
    --floor Excise.Core.Tests=458:458 --floor Excise.Rendering.Tests=1050:240 --floor Excise.App.Tests=131:131 \
    --floor Excise.Cli.Tests=6:6 --floor Excise.Ocr.Tests=22:22 --total-floor 1700:870 \
    --class-floor RedactionCollateralHarness=900:90 --class-floor RedactionRemoteCollateralTests=12:12 \
    --class-floor ReferenceRedactorComparisonTests=12:11
# The redaction checks' own selftests: each plants a failure and expects it caught.
step redaction-oracles-selftest scripts/test-check-redaction-oracles.sh
step oracle-tool-skips-selftest scripts/test-check-oracle-tool-skips.sh
step oracle-floor-selftest scripts/test-check-oracle-floor.sh
step redaction-suites-floor-selftest scripts/test-check-redaction-suite-floor.sh
step fixture-locators-selftest scripts/test-check-fixture-locators.sh
# Redaction cannot remove what extraction cannot read (CLAUDE.md rule 5).
step extraction-parity scripts/check-extraction-parity.sh
step extraction-parity-xfa scripts/check-extraction-parity.sh --xfa
step copy-whitespace-parity scripts/check-copy-whitespace-parity.sh
step advance-parity scripts/check-advance-parity.sh

step pdf20-conformance scripts/run-pdf20-renderer-conformance.sh
step xaml-resource-keys scripts/check-xaml-resource-keys.sh
step chrome-color-literals scripts/check-chrome-color-literals.sh
step font-width-sync scripts/check-font-width-sync.sh

echo "finished in $(( ($(date +%s) - start) / 60 ))m, logs: $out"
if [ "${#failed[@]}" -gt 0 ]; then
    echo "FAILED: ${failed[*]}"
    exit 1
fi
echo "all passed"
