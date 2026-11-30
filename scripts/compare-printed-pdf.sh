#!/usr/bin/env bash
# Compare a PDF produced by the macOS print panel ("Save as PDF") against the
# original it was printed from. Independent tools only (qpdf, mutool,
# pdftotext), so excise is not its own oracle.
# Usage: scripts/compare-printed-pdf.sh ORIGINAL.pdf PRINTED.pdf [OUTDIR]
set -euo pipefail
orig="$1"; printed="$2"; out="${3:-$(mktemp -d)}"
mkdir -p "$out"
echo "== structure =="
for f in "$orig" "$printed"; do
  echo "$f: $(qpdf --show-npages "$f") page(s); qpdf --check: $(qpdf --check "$f" 2>&1 | tail -1)"
  mutool info "$f" 2>/dev/null | rg -i "Mediabox|Producer|Creator" | head -3 || true
done
echo "== text =="
pdftotext -layout "$orig" "$out/orig.txt"; pdftotext -layout "$printed" "$out/printed.txt"
if diff -q <(tr -s ' \n' ' ' <"$out/orig.txt") <(tr -s ' \n' ' ' <"$out/printed.txt") >/dev/null; then
  echo "text identical (whitespace-normalised)"; else echo "TEXT DIFFERS"; diff "$out/orig.txt" "$out/printed.txt" | head -20; fi
echo "== pixels (mutool, 100 dpi) =="
mutool draw -r 100 -o "$out/orig.png" "$orig" 1 2>/dev/null
mutool draw -r 100 -o "$out/printed.png" "$printed" 1 2>/dev/null
if command -v compare >/dev/null; then compare -metric RMSE "$out/orig.png" "$out/printed.png" null: 2>&1 || true; fi
python3 - "$out/orig.png" "$out/printed.png" <<'PY'
import sys
try:
    from PIL import Image, ImageChops
except ImportError:
    print("PIL missing; skipping pixel diff"); sys.exit(0)
a=Image.open(sys.argv[1]).convert("L"); b=Image.open(sys.argv[2]).convert("L")
print("sizes", a.size, b.size)
if a.size!=b.size: b=b.resize(a.size)
d=ImageChops.difference(a,b); h=d.histogram()
diff=sum(h[32:]); print("pixels differing >32/255: %d of %d (%.3f%%)"%(diff,a.size[0]*a.size[1],100*diff/(a.size[0]*a.size[1])))
PY
echo "artifacts in $out"
