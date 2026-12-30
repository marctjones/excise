#!/usr/bin/env bash
# Verify the default Release package keeps Roslyn scripting out (#341).

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PUBLISH_DIR="${1:-/tmp/excise-release-lazy-startup}"

cd "$ROOT"
rm -rf "$PUBLISH_DIR"
mkdir -p "$PUBLISH_DIR"

echo "==> Publishing default Release GUI to $PUBLISH_DIR"
dotnet publish Excise.Desktop/Excise.Desktop.csproj \
    -c Release \
    -o "$PUBLISH_DIR" \
    -p:DebugType=None \
    -p:DebugSymbols=false

# The checks below assert an ABSENCE, and an absence is trivially true of an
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

echo "OK: lazy-startup verification passed"
