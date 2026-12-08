#!/usr/bin/env bash
# Run before every push. Builds, runs the fast test projects and the redaction
# checks. If it passes on a checkout with nothing uncommitted, it records the
# tree in logs/check-pass/ and the pre-push hook accepts a push of that tree.
#
#   scripts/check.sh && git push origin HEAD:develop
#
# The slow suites (App, Rendering) and the redaction floors are in
# scripts/test-all.sh. Benchmarks are not tests; run them by name.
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
step build dotnet build excise.sln -warnaserror
# excise.fast.slnf: Core, Cli, Avalonia and Ocr tests, run side by side.
step tests dotnet test excise.fast.slnf --no-build

# Redaction (CLAUDE.md "Redaction is security-critical"): the oracle and
# architecture checks and the selftest that proves the oracle check can fail.
# An oracle test whose tool is missing fails by itself (OracleTools.Require).
step redaction-architecture scripts/verify-true-redaction.sh
step redaction-oracles scripts/check-redaction-oracles.sh
step redaction-oracles-selftest scripts/test-check-redaction-oracles.sh

echo "passed in $(( $(date +%s) - start ))s"
if [ "$key" = dirty ] || [ "$(scripts/tree-key.sh)" != "$key" ]; then
    echo "not recorded: the checkout has uncommitted or untracked files; commit them and run again to push"
else
    mkdir -p logs/check-pass
    printf 'finished=%s\nlog=%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$out" > "logs/check-pass/$key"
    echo "recorded: git push will accept this tree"
fi
