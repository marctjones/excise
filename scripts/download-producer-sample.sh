#!/usr/bin/env bash
# Producer-sampled real-world rendering corpus (#2198 step 1).
#
# About 220 public PDFs sampled by /Producer family (Word, InDesign, pdfTeX,
# Distiller, LibreOffice, Quartz, Chrome/Skia, scanners, ...) from two research
# corpora, so the render-quality scan measures documents people open rather
# than one-feature conformance files:
#   GovDocs1                 .gov/.mil files, public domain
#   SafeDocs CC-MAIN-2021-31 Common Crawl PDFs, Common Crawl Terms of Use
#                            (research use; fetched from source, never redistributed)
#
# Both corpora are distributed only as zips of 0.5-2.8 GB. This script never
# downloads a whole zip: each manifest row names the zip, the member's local
# header offset and its compressed size, so one PDF costs two HTTP range
# requests. Every file is checked against the manifest's sha256.
#
# Manifest: test-pdfs/manifests/producer-sample.tsv (tracked)
# Output:   test-pdfs/producer-sample/{govdocs1,safedocs}/<name>.pdf (gitignored)
# Contracts: test-pdfs/rendering-contracts/producer-sample/
#
# Usage: scripts/download-producer-sample.sh [--force]
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
MANIFEST="$ROOT/test-pdfs/manifests/producer-sample.tsv"
TARGET_ROOT="$ROOT/test-pdfs"
FORCE=0
case "${1:-}" in
    --force) FORCE=1 ;;
    -h|--help) sed -n '2,22p' "$0"; exit 0 ;;
    "") ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
esac

command -v curl >/dev/null || { echo "curl required" >&2; exit 1; }
command -v python3 >/dev/null || { echo "python3 required (raw-deflate inflate)" >&2; exit 1; }
[ -f "$MANIFEST" ] || { echo "manifest missing: $MANIFEST" >&2; exit 1; }

if command -v shasum >/dev/null; then sha256_of() { shasum -a 256 "$1" | cut -d' ' -f1; }
else sha256_of() { sha256sum "$1" | cut -d' ' -f1; }; fi

TMP="$(mktemp -d)"; trap 'rm -rf "$TMP"' EXIT
fetched=0; present=0; failed=0
while IFS=$'\t' read -r path source zip_url member offset csize method size sha rest; do
    case "$path" in ''|'#'*|path) continue ;; esac
    out="$TARGET_ROOT/$path"
    if [ "$FORCE" = 0 ] && [ -f "$out" ] && [ "$(sha256_of "$out")" = "$sha" ]; then
        present=$((present + 1)); continue
    fi
    mkdir -p "$(dirname "$out")"
    # Local file header: 30 fixed bytes, then name and extra fields whose
    # lengths are little-endian u16 at offsets 26 and 28.
    if ! curl -fsS --retry 3 -r "$offset-$((offset + 29))" -o "$TMP/hdr" "$zip_url"; then
        echo "✗ $path: header fetch failed" >&2; failed=$((failed + 1)); continue
    fi
    lens=$(od -An -tu2 -j26 -N4 "$TMP/hdr" | tr -s ' ')
    n=$(echo "$lens" | cut -d' ' -f2); m=$(echo "$lens" | cut -d' ' -f3)
    start=$((offset + 30 + n + m))
    if ! curl -fsS --retry 3 -r "$start-$((start + csize - 1))" -o "$TMP/data" "$zip_url"; then
        echo "✗ $path: data fetch failed" >&2; failed=$((failed + 1)); continue
    fi
    case "$method" in
        0) cp "$TMP/data" "$TMP/pdf" ;;
        8) python3 -I -c 'import sys,zlib; sys.stdout.buffer.write(zlib.decompress(sys.stdin.buffer.read(), -15))' \
               < "$TMP/data" > "$TMP/pdf" ;;
        *) echo "✗ $path: zip method $method unsupported" >&2; failed=$((failed + 1)); continue ;;
    esac
    if [ "$(sha256_of "$TMP/pdf")" != "$sha" ]; then
        echo "✗ $path: sha256 mismatch" >&2; failed=$((failed + 1)); continue
    fi
    mv "$TMP/pdf" "$out"; fetched=$((fetched + 1))
done < "$MANIFEST"

echo "producer-sample: $fetched fetched, $present already present, $failed failed"
[ "$failed" = 0 ]
