#!/usr/bin/env bash
# Run before every push. Builds, runs the fast test projects and the redaction
# checks. If it passes on a checkout with nothing uncommitted, it records the
# tree in logs/check-pass/ and the pre-push hook accepts a push of that tree.
#
#   scripts/check.sh && git push origin HEAD:develop
#
# The slow suites (App, Rendering, corpora, benches) are not here; run them with
# scripts/test-tier.sh t1 or full when a change needs them.
set -uo pipefail
cd "$(git rev-parse --show-toplevel)" || exit 1
[ -d "$HOME/.dotnet" ] && export PATH="$HOME/.dotnet:$PATH"

key="$(scripts/tree-key.sh)"
out="logs/check_$(date +%Y%m%d_%H%M%S)"
mkdir -p "$out"
start=$(date +%s)

step() {
    local name="$1"; shift
    local t=$(date +%s)
    if "$@" >"$out/$name.log" 2>&1; then
        echo "ok    $name ($(( $(date +%s) - t ))s)"
    else
        echo "FAIL  $name ($(( $(date +%s) - t ))s), log: $out/$name.log"
        tail -30 "$out/$name.log"
        exit 1
    fi
}
test_project() {
    local name="$1"; shift
    step "$name" dotnet test "$name/$name.csproj" --no-build --logger "trx;LogFileName=$PWD/$out/$name.trx" "$@"
}

step build dotnet build excise.sln -warnaserror
test_project Excise.Core.Tests
test_project Excise.Cli.Tests --filter 'FullyQualifiedName!~RenderOutOfMemoryLadderTests'
test_project Excise.Avalonia.Tests
if command -v tesseract >/dev/null; then test_project Excise.Ocr.Tests; else echo "skip  Excise.Ocr.Tests (no tesseract)"; fi

# Redaction (CLAUDE.md "Redaction is security-critical"): the oracle and
# architecture checks, the selftests that prove they can fail, and no oracle
# test skipped for a missing tool.
step redaction-architecture scripts/verify-true-redaction.sh
step redaction-oracles scripts/check-redaction-oracles.sh
step redaction-oracles-selftest scripts/test-check-redaction-oracles.sh
step oracle-tool-skips scripts/check-oracle-tool-skips.sh --label Excise.Core.Tests --trx "$out/Excise.Core.Tests.trx"
step fixture-locators scripts/check-fixture-locators.sh
step no-ignored-sources scripts/check-no-ignored-sources.sh

echo "passed in $(( $(date +%s) - start ))s"
if [ "$key" = dirty ] || [ "$(scripts/tree-key.sh)" != "$key" ]; then
    echo "not recorded: the checkout has uncommitted or untracked files; commit them and run again to push"
else
    mkdir -p logs/check-pass
    printf 'finished=%s\nlog=%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$out" > "logs/check-pass/$key"
    echo "recorded: git push will accept this tree"
fi
