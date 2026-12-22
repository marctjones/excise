#!/usr/bin/env bash
# Government forms, publications and openly licensed papers (#2198 step 2).
#
# About 50 public PDFs of the kinds an office opens: tax, court and agency
# forms, slip opinions, GovInfo, GAO, NASA and NIST publications, CC BY journal
# articles and Internet Archive scans.
#
# Manifest: test-pdfs/manifests/gov-and-books.tsv (tracked: sources and licences)
# Output:   test-pdfs/gov-and-books/<name>.pdf (gitignored, never committed)
#
# Agencies replace current forms in place, so a different sha256 is reported
# and the new file is kept. These are untrusted files.
#
# Usage: scripts/download-gov-and-books.sh
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
MANIFEST="$ROOT/test-pdfs/manifests/gov-and-books.tsv"
OUT="$ROOT/test-pdfs/gov-and-books"
mkdir -p "$OUT"

if command -v shasum >/dev/null; then sha256_of() { shasum -a 256 "$1" | cut -d' ' -f1; }
else sha256_of() { sha256sum "$1" | cut -d' ' -f1; }; fi

fetched=0; present=0; changed=0; failed=0
while IFS=$'\t' read -r name _ _ sha url; do
    case "$name" in ''|'#'*|name) continue ;; esac
    out="$OUT/$name.pdf"
    if [ -f "$out" ]; then present=$((present + 1)); continue; fi
    if curl -fsSL --proto '=https' --max-time 240 --max-filesize 60000000 \
            -A 'Mozilla/5.0 (pdf-corpus-fetch)' -o "$out.part" "$url" \
        && head -c 1024 "$out.part" | grep -q '%PDF'; then
        mv "$out.part" "$out"; fetched=$((fetched + 1))
        if [ "$(sha256_of "$out")" != "$sha" ]; then
            echo "note: $name differs from the scanned copy" >&2; changed=$((changed + 1))
        fi
    else
        rm -f "$out.part"; echo "✗ $name: not fetched" >&2; failed=$((failed + 1))
    fi
done < "$MANIFEST"

echo "gov-and-books: $fetched fetched ($changed changed), $present already present, $failed failed"
[ "$failed" = 0 ]
