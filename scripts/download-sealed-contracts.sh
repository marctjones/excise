#!/usr/bin/env bash
# Public contracts sealed by DocuSign and Acrobat Sign, for SealedContractTests.
#
# Manifest: test-pdfs/manifests/sealed-contracts.tsv (tracked: sources and checksums)
# Output:   test-pdfs/sealed-contracts/<name>.pdf (gitignored, never committed)
#
# A site can take a file down or replace it. A copy that is already in place is kept, and with a folder as
# the argument the copies in it are used first, whatever they are called. Only a file with the checksum in
# the manifest is accepted. These are untrusted files.
#
# Usage: scripts/download-sealed-contracts.sh [folder with copies]
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
MANIFEST="$ROOT/test-pdfs/manifests/sealed-contracts.tsv"
OUT="$ROOT/test-pdfs/sealed-contracts"
COPIES="${1:-}"
mkdir -p "$OUT"
WORK="$(mktemp -d "$OUT/.part.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

if command -v shasum >/dev/null; then sha256_of() { shasum -a 256 "$1" | cut -d' ' -f1; }
else sha256_of() { sha256sum "$1" | cut -d' ' -f1; }; fi

failed=0
while IFS=$'\t' read -r name sha url; do
    case "$name" in ''|'#'*|name) continue ;; esac
    out="$OUT/$name.pdf"
    if [ -f "$out" ] && [ "$(sha256_of "$out")" = "$sha" ]; then echo "✓ $name: already present"; continue; fi
    if [ -n "$COPIES" ]; then
        for copy in "$COPIES"/*.pdf; do
            if [ -f "$copy" ] && [ "$(sha256_of "$copy")" = "$sha" ]; then cp "$copy" "$out"; break; fi
        done
        if [ -f "$out" ] && [ "$(sha256_of "$out")" = "$sha" ]; then echo "✓ $name: copied"; continue; fi
    fi
    if ! curl -fsSL --proto '=https' --max-time 240 --max-filesize 60000000 \
            -A 'Mozilla/5.0 (pdf-corpus-fetch)' -o "$WORK/$name.pdf" "$url"; then
        echo "✗ $name: not fetched" >&2; failed=1; continue
    fi
    if [ "$(sha256_of "$WORK/$name.pdf")" != "$sha" ]; then
        echo "✗ $name: the file at its address has changed, not used" >&2; failed=1; continue
    fi
    mv "$WORK/$name.pdf" "$out"
    echo "✓ $name: fetched"
done < "$MANIFEST"
[ "$failed" = 0 ]
