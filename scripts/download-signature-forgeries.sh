#!/usr/bin/env bash
# Published sample forgeries of signed PDFs, for SignatureForgeryTests (#2703).
#
# Manifest: test-pdfs/manifests/signature-forgeries.tsv (tracked: sources and checksums)
# Output:   test-pdfs/signature-forgeries/<name>/ (gitignored, never committed)
#
# These are untrusted files, so an archive that is not the one we looked at is not unpacked.
#
# Usage: scripts/download-signature-forgeries.sh
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
MANIFEST="$ROOT/test-pdfs/manifests/signature-forgeries.tsv"
OUT="$ROOT/test-pdfs/signature-forgeries"
mkdir -p "$OUT"
WORK="$(mktemp -d "$OUT/.part.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

if command -v shasum >/dev/null; then sha256_of() { shasum -a 256 "$1" | cut -d' ' -f1; }
else sha256_of() { sha256sum "$1" | cut -d' ' -f1; }; fi

failed=0
while IFS=$'\t' read -r name sha url; do
    case "$name" in ''|'#'*|name) continue ;; esac
    if [ -d "$OUT/$name" ]; then echo "✓ $name: already present"; continue; fi
    archive="$WORK/$name.archive"
    if ! curl -fsSL --proto '=https' --max-time 240 --max-filesize 60000000 -o "$archive" "$url"; then
        echo "✗ $name: not fetched" >&2; failed=1; continue
    fi
    if [ "$(sha256_of "$archive")" != "$sha" ]; then
        echo "✗ $name: the archive has changed, not unpacked" >&2; failed=1; continue
    fi
    mkdir "$WORK/$name"
    case "$url" in
        *.zip) unzip -q "$archive" -d "$WORK/$name" ;;
        *)     tar -xzf "$archive" -C "$WORK/$name" ;;
    esac
    mv "$WORK/$name" "$OUT/$name"
    echo "✓ $name: fetched"
done < "$MANIFEST"
[ "$failed" = 0 ]
