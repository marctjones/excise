#!/usr/bin/env bash
# Verify the default Release package keeps heavy optional subsystems out of the
# normal startup path (#341): Roslyn scripting is not shipped, repo-local
# tessdata is not bundled unless requested, and building the view model, opening
# a document and the structural hidden-text reveal do not load Excise.Ocr before
# the user asks for the rasterized scan, which does (#1780).

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PUBLISH_DIR="${1:-/tmp/excise-release-lazy-startup}"

cd "$ROOT"
rm -rf "$PUBLISH_DIR"
mkdir -p "$PUBLISH_DIR"

echo "==> Publishing default Release GUI to $PUBLISH_DIR"
dotnet publish Excise.App/Excise.App.csproj \
    -c Release \
    -o "$PUBLISH_DIR" \
    -p:DebugType=None \
    -p:DebugSymbols=false

# Both checks below assert an ABSENCE, and an absence is trivially true of an
# empty directory. If the publish ever lands somewhere other than $PUBLISH_DIR,
# every "is X absent?" check passes having inspected nothing (#941). Prove the
# output is really here before concluding anything from what is not.
if [[ ! -f "$PUBLISH_DIR/Excise.App.dll" ]]; then
    echo "ERROR: no Excise.App.dll in $PUBLISH_DIR — the publish produced nothing here," >&2
    echo "       so the absence checks below would pass over an empty directory." >&2
    exit 1
fi

echo "==> Checking Roslyn scripting is absent from default Release output"
if find "$PUBLISH_DIR" -name 'Microsoft.CodeAnalysis*.dll' -print -quit | grep -q .; then
    echo "ERROR: Microsoft.CodeAnalysis assemblies were published unexpectedly" >&2
    find "$PUBLISH_DIR" -name 'Microsoft.CodeAnalysis*.dll' >&2
    exit 1
fi

deps="$PUBLISH_DIR/Excise.App.deps.json"
if [[ -f "$deps" ]] && grep -q 'Microsoft.CodeAnalysis.CSharp.Scripting' "$deps"; then
    echo "ERROR: Excise.App.deps.json contains Microsoft.CodeAnalysis.CSharp.Scripting" >&2
    exit 1
fi

echo "==> Checking tessdata is absent from default Release output"
if find "$PUBLISH_DIR" \( -path '*/tessdata/*' -o -name '*.traineddata' \) -print -quit | grep -q .; then
    echo "ERROR: tessdata/traineddata files were published unexpectedly" >&2
    find "$PUBLISH_DIR" \( -path '*/tessdata/*' -o -name '*.traineddata' \) >&2
    exit 1
fi

echo "==> Checking startup and the structural reveal do not load Excise.Ocr, and the rasterized scan does"
# A filter that matches nothing exits 8 (Microsoft.Testing.Platform), so renaming
# this test fails here instead of passing having asserted nothing (#941). The test
# skips when Excise.Ocr is already loaded in its process, which alone in a fresh
# process means startup itself loaded it: --fail-skips makes that skip red.
# `tee`, not capture-and-echo: Excise.App.Tests is serial and slow to start, so
# a silent gate reads as a hung one.
RUN_LOG="$(mktemp)"
trap 'rm -f "$RUN_LOG"' EXIT
set +e
dotnet test --project Excise.App.Tests/Excise.App.Tests.csproj \
    --filter-method "*OcrStack_IsNotLoadedByStartupOrStructuralReveal_ButIsByTheRasterizedScan" \
    --fail-skips on --minimum-expected-tests 1 2>&1 | tee "$RUN_LOG"
run_status=${PIPESTATUS[0]}
set -e
if [[ $run_status -ne 0 ]]; then
    echo
    echo "ERROR: the OCR lazy-load test failed, skipped or did not run (exit $run_status)." >&2
    echo "       Alone in a fresh process a skip means Excise.Ocr was already loaded" >&2
    echo "       before the test began (#1780)." >&2
    exit 1
fi

echo "OK: lazy-startup verification passed"
