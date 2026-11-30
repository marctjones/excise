#!/usr/bin/env bash
# Compare a PDF produced by the macOS print path ("Save as PDF" or the
# EXCISE_PRINT_SAVE_PDF_TO hook) against the original it was printed from.
#
# macOS fits the page to the printer's printable area and, in a saved PDF,
# anchors it at the bottom-left (#2095), so the printed page is a uniformly
# scaled and shifted copy of the original. This script fits that scale and
# offset from the word boxes, checks it is a plausible uniform shrink, warps
# the printed raster back into the original's frame, and only then compares
# pixels. A real change (different text, a non-uniform stretch, a missing
# glyph) still fails. Independent tools only (qpdf, mutool, pdftotext).
#
# Usage: scripts/compare-printed-pdf.sh ORIGINAL.pdf PRINTED.pdf [OUTDIR]
# Exit 0 = equivalent up to scale+offset; 1 = real difference; 2 = bad input.
set -euo pipefail
orig="${1:?original.pdf}"; printed="${2:?printed.pdf}"; out="${3:-$(mktemp -d)}"
mkdir -p "$out"
for t in qpdf mutool pdftotext python3; do command -v "$t" >/dev/null || { echo "missing tool: $t" >&2; exit 2; }; done

echo "== structure =="
for f in "$orig" "$printed"; do
  echo "$f: $(qpdf --show-npages "$f") page(s); $(qpdf --check "$f" 2>&1 | tail -1)"
done
pdftotext -bbox "$orig" "$out/orig-bbox.html"
pdftotext -bbox "$printed" "$out/printed-bbox.html"
mutool draw -r 100 -o "$out/orig.png" "$orig" 1 2>/dev/null
mutool draw -r 100 -o "$out/printed.png" "$printed" 1 2>/dev/null

python3 - "$out/orig-bbox.html" "$out/printed-bbox.html" "$out/orig.png" "$out/printed.png" "$out" <<'PY'
import re, sys
from PIL import Image, ImageChops
ob, pb, oi, pi, out = sys.argv[1:6]

def words(path):
    t = open(path, encoding="utf-8").read()
    page = re.search(r'<page width="([\d.]+)" height="([\d.]+)"', t)
    ws = [(float(a), float(b), float(c), float(d), w) for a, b, c, d, w in
          re.findall(r'<word xMin="([\d.]+)" yMin="([\d.]+)" xMax="([\d.]+)" yMax="([\d.]+)">(.*?)</word>', t)]
    return (float(page.group(1)), float(page.group(2))), ws

(opg, ow), (ppg, pw) = words(ob), words(pb)
fail = []
print("== text ==")
if [w[4] for w in ow] != [w[4] for w in pw]:
    fail.append("words differ")
    print("WORDS DIFFER (%d vs %d words)" % (len(ow), len(pw)))
else:
    print("same %d words, in the same order" % len(ow))
if opg != ppg:
    fail.append("page size differs")
print("page size (pt): original %s printed %s" % (opg, ppg))

def fit(xs, ys):  # least squares  y = s*x + t
    n = len(xs); mx = sum(xs) / n; my = sum(ys) / n
    sxx = sum((x - mx) ** 2 for x in xs)
    s = sum((x - mx) * (y - my) for x, y in zip(xs, ys)) / sxx if sxx else 1.0
    return s, my - s * mx

sx = tx = sy = ty = None
if len(ow) == len(pw) and ow:
    sx, tx = fit([w[0] for w in ow] + [w[2] for w in ow], [w[0] for w in pw] + [w[2] for w in pw])
    sy, ty = fit([w[1] for w in ow] + [w[3] for w in ow], [w[1] for w in pw] + [w[3] for w in pw])
    res = max(max(abs(sx * a[0] + tx - b[0]), abs(sx * a[2] + tx - b[2]),
                  abs(sy * a[1] + ty - b[1]), abs(sy * a[3] + ty - b[3])) for a, b in zip(ow, pw))
    print("fitted: scale x %.4f y %.4f, offset (%.2f, %.2f) pt (top-left origin), worst word-box error %.2f pt" % (sx, sy, tx, ty, res))
    if abs(sx - sy) > 0.005 * max(sx, sy):
        fail.append("non-uniform scale (x %.4f vs y %.4f)" % (sx, sy))
    if not (0.5 <= sx <= 1.005):
        fail.append("scale %.4f is not a shrink-to-fit" % sx)
    if res > 1.0:
        fail.append("words do not follow a single scale+offset (error %.2f pt)" % res)

print("== pixels (mutool, 100 dpi; printed page warped back by the fitted scale+offset) ==")
from PIL import ImageFilter, ImageStat
a = Image.open(oi).convert("L"); b = Image.open(pi).convert("L")
if a.size != b.size:
    fail.append("raster sizes differ %s vs %s" % (a.size, b.size))
elif sx is not None:
    k = 100 / 72.0
    # output (original frame) pixel -> input (printed) pixel
    warped = b.transform(a.size, Image.AFFINE, (sx, 0, tx * k, 0, sy, ty * k), resample=Image.BICUBIC, fillcolor=255)
    ab = a.filter(ImageFilter.GaussianBlur(1.5)); wb = warped.filter(ImageFilter.GaussianBlur(1.5))
    ink = ImageStat.Stat(ImageChops.invert(ab)).mean[0] or 1.0
    blur_diff = ImageStat.Stat(ImageChops.difference(ab, wb)).mean[0] / ink
    mass = (ImageStat.Stat(ImageChops.invert(warped)).mean[0]) / ink
    print("blurred difference / ink: %.3f (limit 0.20); ink mass ratio: %.3f (limit 1 +- 0.08)" % (blur_diff, mass))
    # Calibrated on one text fixture: clean prints 0.11-0.16 and 1.06; a wiped word-sized patch 0.24 and 0.90.
    Image.merge("RGB", (a, warped, warped)).save(out + "/overlay-aligned.png")
    if blur_diff > 0.20:
        fail.append("aligned raster differs (blurred diff %.3f)" % blur_diff)
    if abs(mass - 1.0) > 0.08:
        fail.append("ink mass changed (ratio %.3f): content added or lost" % mass)

print("RESULT:", "EQUIVALENT up to scale and offset" if not fail else "DIFFERENT: " + "; ".join(fail))
sys.exit(1 if fail else 0)
PY
