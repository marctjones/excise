#!/usr/bin/env bash
# Before/after comparison for one step of a renderer change (#2386): builds the excise CLI at
# two commits and runs `Excise.RenderTools render-step-compare` on them.
#
#   - pixel diff of every contracted corpus page (test-pdfs/rendering-contracts), base vs head
#   - each changed page judged against mutool, pdftocairo and PDFium: did its changed region
#     move toward or away from each of them
#   - render time and peak RSS of both builds on tests/reference-performance/fixtures.json,
#     interleaved fresh processes
#
# Usage:
#   bench/run-render-step-compare.sh                      # parent of HEAD -> working tree
#   bench/run-render-step-compare.sh --base develop       # develop -> working tree
#   bench/run-render-step-compare.sh --base A --head B    # two commits, neither checked out
#   bench/run-render-step-compare.sh --contract-path-contains ghent --skip-timing   # quick loop
#   Any other option goes to render-step-compare (see `--help` there): --dpi, --oracles,
#   --max-pages-per-pdf, --runs, --include-heavy, --parallel, --keep-images.
#
# Output: logs/render-step/<base>-<head>/render-step.{md,json} and images/ (base, head and
# diff PNGs of the changed pages, the ones needing review first). Commit builds are cached
# under ${EXCISE_RENDER_STEP_CACHE:-logs/render-step-cache}, the four newest only.

set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

BASE="HEAD~1"
HEAD_REF=""          # empty = the working tree, uncommitted changes included
PASS=()
while [[ $# -gt 0 ]]; do
    case "$1" in
        --base) BASE="$2"; shift 2 ;;
        --base=*) BASE="${1#*=}"; shift ;;
        --head) HEAD_REF="$2"; shift 2 ;;
        --head=*) HEAD_REF="${1#*=}"; shift ;;
        --help|-h) sed -n '2,22p' "$0"; exit 0 ;;
        *) PASS+=("$1"); shift ;;
    esac
done

CACHE="${EXCISE_RENDER_STEP_CACHE:-$ROOT/logs/render-step-cache}"
mkdir -p "$CACHE" logs/render-step

# The CLI assembly, run with the same `dotnet` as this script: the apphost finds only a
# system-wide .NET, not one under ~/.dotnet without DOTNET_ROOT.
cli_in() { echo "$1/excise.dll"; }

# Build Excise.Cli (Release) at a commit, in a detached worktree outside the repository.
build_commit() {
    local sha out tree
    sha="$(git rev-parse --verify "$1^{commit}")"
    out="$CACHE/build-$sha"
    if [[ ! -f "$out/.complete" ]]; then
        tree="$CACHE/tree-$sha"
        [[ -d "$tree" ]] || git worktree add --detach "$tree" "$sha" >&2
        dotnet build "$tree/Excise.Cli/Excise.Cli.csproj" -c Release --nologo -v quiet -o "$out" >&2
        touch "$out/.complete"
        git worktree remove --force "$tree" >&2
    fi
    touch "$out"
    cli_in "$out"
}

BASE_SHA="$(git rev-parse --short "$BASE^{commit}")"
echo "Building base $BASE ($BASE_SHA)..." >&2
BASE_CLI="$(build_commit "$BASE")"
if [[ -z "$HEAD_REF" ]]; then
    HEAD_LABEL="$(git rev-parse --short HEAD)$(git diff --quiet HEAD -- . ':!logs' && echo "" || echo "+dirty")"
    echo "Building head from the working tree ($HEAD_LABEL)..." >&2
    dotnet build Excise.Cli/Excise.Cli.csproj -c Release --nologo -v quiet -o "$CACHE/build-worktree" >&2
    HEAD_CLI="$(cli_in "$CACHE/build-worktree")"
else
    HEAD_LABEL="$(git rev-parse --short "$HEAD_REF^{commit}")"
    echo "Building head $HEAD_REF ($HEAD_LABEL)..." >&2
    HEAD_CLI="$(build_commit "$HEAD_REF")"
fi

dotnet build tools/Excise.RenderTools/Excise.RenderTools.csproj -c Release --nologo -v quiet >&2

OUT="logs/render-step/${BASE_SHA}-${HEAD_LABEL}"
LOG="logs/render-step/${BASE_SHA}-${HEAD_LABEL}.log"
dotnet tools/Excise.RenderTools/bin/Release/net10.0/Excise.RenderTools.dll render-step-compare \
    --base-cli "$BASE_CLI" --head-cli "$HEAD_CLI" \
    --base-label "$BASE_SHA" --head-label "$HEAD_LABEL" \
    --output-dir "$OUT" ${PASS[@]+"${PASS[@]}"} 2>&1 | tee "$LOG"

# Keep the four builds used last (#2645).
ls -dt "$CACHE"/build-[0-9a-f]* 2>/dev/null | tail -n +5 | while IFS= read -r old; do rm -rf "$old"; done
