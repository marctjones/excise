#!/usr/bin/env bash
# Run before every push. Builds and runs the fast test projects, which include
# the redaction checks.
#
#   scripts/check.sh && git push origin HEAD:develop
#
# The slow suites (App, Rendering) and the redaction floors are in
# scripts/test-all.sh. Benchmarks are not tests; run them by name.
set -uo pipefail
cd "$(git rev-parse --show-toplevel)" || exit 1
[ -d "$HOME/.dotnet" ] && export PATH="$HOME/.dotnet:$PATH"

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
        # The log lists every test; show the failures first.
        { grep -E -A12 '^ +Failed |: error ' "$out/$name.log" || tail -30 "$out/$name.log"; } | head -80
        exit 1
    fi
}
step build dotnet build excise.sln -warnaserror
# excise.fast.slnf: Core, Cli, Avalonia and Ocr tests, run side by side.
step tests dotnet test excise.fast.slnf --no-build --logger "console;verbosity=normal"

# The redaction architecture and oracle checks are tests in that set
# (Excise.Core.Tests/Repository/), and an oracle test whose tool is missing
# fails by itself (OracleTools.Require).

echo "passed in $(( $(date +%s) - start ))s"
