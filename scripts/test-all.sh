#!/usr/bin/env bash
# Every test project, plus the redaction floors and parity checks. Run it only when
# Marc asks. A release runs scripts/test-release.sh instead. The short local set is:
#   dotnet build excise.sln && dotnet test --solution excise.fast.slnf --no-build && dotnet test --project Excise.Rendering.Tests --no-build --filter-trait "Kind=Unit" && dotnet test --project Excise.Copy.Tests --no-build --filter-trait "Kind=Unit"
# Expect 30-40 minutes on an idle machine. It keeps going after a failure and
# lists every failed step at the end.
#
# Benchmarks are not tests and are not run here. Run them by name when wanted,
# e.g. bench/run-benchmarks.sh, bench/run-annotation-bench.sh,
# REDACTION_BENCH=1 dotnet test --project Excise.Rendering.Tests --filter-class '*RedactionBenchmarkRunner',
# EXCISE_BENCH=1 dotnet test --project Excise.Rendering.Tests --filter-class '*PerformanceBenchmarkTests'.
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
        { grep -E -A12 '^failed |: error ' "$out/$name.log" || tail -15 "$out/$name.log"; } | head -80
        failed+=("$name")
    fi
}
# t <name> <project> [filters]: one test run, its trx at $out/<name>.trx. --timeout
# ends a hung run; a filter that matches nothing exits 8, a failure.
t() {
    local name="$1" proj="$2"; shift 2
    step "$name" dotnet test --project "$proj/$proj.csproj" --no-build --timeout 60m --output Detailed \
        --results-directory "$out" --report-xunit-trx --report-xunit-trx-filename "$name.trx" "$@"
}
trx() { echo "--trx $out/$1.trx"; }

step build dotnet build excise.sln
if [ "${failed[*]:-}" = build ]; then echo "build failed; nothing else can run"; exit 1; fi
# An oracle test whose reference tool is missing fails by itself
# (Excise.TestSupport/TestSupport/OracleTools.cs).

t Excise.Core.Tests Excise.Core.Tests
t core-oracles Excise.Core.Tests --filter-method '*_WhenAvailable*'
t Excise.Cli.Tests Excise.Cli.Tests
t Excise.Avalonia.Tests Excise.Avalonia.Tests
t Excise.Redaction.Tests Excise.Redaction.Tests
# The libraries that were folders of Excise.Core until 3.53.0 to 3.57.0.
for library in Commands Signatures Interchange Validation Authoring Assembly HiddenContent Unredact Safety Objects Fonts Content Drawing Annotations Forms Attachments Xfa; do
    t "Excise.$library.Tests" "Excise.$library.Tests"
done
t Excise.Pages.Tests Excise.Pages.Tests
t Excise.XfaJavaScript.Tests Excise.XfaJavaScript.Tests
t Excise.Formats.Tests Excise.Formats.Tests
# Rendering in three parts, split by the Kind trait every test class carries (#2162): the unit half
# needs no external tool; the oracle half needs mutool, Ghostscript and the corpora. Soak joins the
# unit half. The strict render-quality scan (smoke + federal pages against their rendering contracts,
# about 6.5 min with warm render caches, 10 min cold) runs alone. The four groups add up to the project
# (1,270 Unit + 6,552 Oracle|Corpus + 5 Soak + 1 RenderQualityScan = 7,828 tests), so the parts cover
# it without a name glob that a rename can empty.
t rendering-deterministic Excise.Rendering.Tests --filter-trait "Kind=Unit" --filter-trait "Kind=Soak"
t rendering-oracles Excise.Rendering.Tests --filter-trait "Kind=Oracle" --filter-trait "Kind=Corpus"
t render-quality-strict Excise.Rendering.Tests --filter-trait "Kind=RenderQualityScan"
# Copy: unit half needs no corpus or LibreOffice; corpus and oracle halves skip when those are absent.
# A skip is not a full copy pass (LOCAL_GATES.md).
t copy-unit Excise.Copy.Tests --filter-trait "Kind=Unit"
t copy-corpus Excise.Copy.Tests --filter-trait "Kind=Corpus" --filter-trait "Kind=Oracle"
# App.Tests is serial by design (#363): nothing else may run beside it.
t app-oracles Excise.App.Tests --filter-method '*IndependentExtractor*' --filter-method '*IndependentRenderer*' \
    --filter-method '*IndependentTools*' --filter-method '*IndependentPdftotextOracle*' \
    --filter-method '*PdfsigReportsValidUntrustedSignature*' \
    --filter-method '*RealWorldForm_RemoveThenSaveAs_DropsThePageAndKeepsTheAcroFormIntact*'
t Excise.App.Tests Excise.App.Tests

# Redaction (CLAUDE.md "Redaction is security-critical"): the oracle tests ran
# rather than skipped, and the redaction suites kept their size. The architecture
# and oracle checks are tests in Excise.Core.Tests/Repository/.
step rendering-oracles-floor scripts/check-oracle-floor.sh "$out/rendering-oracles.trx" 4000 "rendering Differential+Corpus"
step app-oracles-floor scripts/check-oracle-floor.sh "$out/app-oracles.trx" 11 "App.Tests independent-oracle"
step core-oracles-floor scripts/check-oracle-floor.sh "$out/core-oracles.trx" 14 "Core.Tests tool-gated"
step redaction-suites-floor scripts/check-redaction-suite-floor.sh --label "redaction suites (trx union)" \
    --select --run-dir "$out" --sln excise.sln --discover \
    $(trx Excise.Core.Tests) $(trx Excise.Cli.Tests) $(trx Excise.Avalonia.Tests) $(trx Excise.Redaction.Tests) \
    $(trx Excise.Commands.Tests) $(trx Excise.Signatures.Tests) $(trx Excise.Interchange.Tests) $(trx Excise.Validation.Tests) $(trx Excise.Authoring.Tests) \
    $(trx Excise.Assembly.Tests) $(trx Excise.HiddenContent.Tests) $(trx Excise.Unredact.Tests) $(trx Excise.Safety.Tests) \
    $(trx Excise.Objects.Tests) $(trx Excise.Fonts.Tests) $(trx Excise.Content.Tests) $(trx Excise.Drawing.Tests) $(trx Excise.Annotations.Tests) $(trx Excise.Forms.Tests) $(trx Excise.Attachments.Tests) $(trx Excise.Xfa.Tests) \
    $(trx rendering-deterministic) $(trx rendering-oracles) $(trx Excise.App.Tests) \
    --floor Excise.Core.Tests=8:8 --floor Excise.Unredact.Tests=100:100 --floor Excise.Rendering.Tests=1049:239 --floor Excise.App.Tests=130:130 \
    --floor Excise.Cli.Tests=6:6 --floor Excise.Redaction.Tests=350:350 --total-floor 1698:868 \
    --class-floor RedactionCollateralHarness=900:90 --class-floor RedactionRemoteCollateralTests=12:12 \
    --class-floor ReferenceRedactorComparisonTests=12:11
# The redaction checks' own selftests: each plants a failure and expects it caught.
step oracle-floor-selftest scripts/test-check-oracle-floor.sh
step redaction-suites-floor-selftest scripts/test-check-redaction-suite-floor.sh
# Redaction cannot remove what extraction cannot read (CLAUDE.md rule 5).
step extraction-parity scripts/check-extraction-parity.sh
step extraction-parity-xfa scripts/check-extraction-parity.sh --xfa
step copy-whitespace-parity scripts/check-copy-whitespace-parity.sh
step advance-parity scripts/check-advance-parity.sh

step pdf20-conformance scripts/run-pdf20-renderer-conformance.sh
# The C API from outside .NET (docs/native-api.md); needs clang.
if command -v clang >/dev/null; then step native-lib scripts/test-native-lib.sh; else echo "skip  native-lib (no clang)"; fi

echo "finished in $(( ($(date +%s) - start) / 60 ))m, logs: $out"
if [ "${#failed[@]}" -gt 0 ]; then
    echo "FAILED: ${failed[*]}"
    exit 1
fi
echo "all passed"
