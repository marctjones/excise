#!/usr/bin/env bash
# Builds test-pdfs/reader-bench/plans-x20.pdf for the reader bench (#1543): the
# 6.2 MB single-page CAD drawing (test-pdfs/pdfjs/22060_A1_01_Plans.pdf) repeated
# into 20 pages. WHY: nothing else in the bench stresses the PATH rasteriser
# (thousands of vector paths per page) rather than image decode, and a one-page
# document cannot be paged. qpdf shares the page's content stream between the
# repeats, so the file stays ~6 MB while every page is a full-cost render. Each
# page carries its number, so no two pages look the same (#2518).
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SRC="$ROOT/test-pdfs/pdfjs/22060_A1_01_Plans.pdf"
OUT="$ROOT/test-pdfs/reader-bench/plans-x20.pdf"
[ -f "$SRC" ] || { echo "missing $SRC (scripts/download-pdfjs-corpus.sh)" >&2; exit 1; }
mkdir -p "$(dirname "$OUT")"
RANGE="$(printf '1,%.0s' $(seq 20))"; RANGE="${RANGE%,}"
# Each page is stamped with its number near the top (#2518). Twenty pixel-identical
# pages made a page turn that lands at the same pixel phase look like no turn at all:
# the screen probe saw no change and counted a turn that responded as lost.
STAMP="$(mktemp -t plans-stamp.XXXXXX)"
trap 'rm -f "$STAMP" "$OUT.tmp"' EXIT
python3 - "$STAMP" <<'PY'
import sys
pages = 20
objs = ["<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [%s] /Count %d >>" % (" ".join("%d 0 R" % (4 + 2 * i) for i in range(pages)), pages),
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>"]
for i in range(pages):
    text = "BT /F1 48 Tf 40 1110 Td (Sheet %d of %d) Tj ET" % (i + 1, pages)
    objs.append("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 841.89 1190.55] "
                "/Resources << /Font << /F1 3 0 R >> >> /Contents %d 0 R >>" % (5 + 2 * i))
    objs.append("<< /Length %d >>\nstream\n%s\nendstream" % (len(text), text))
out, offsets = bytearray(b"%PDF-1.4\n"), []
for n, body in enumerate(objs, 1):
    offsets.append(len(out))
    out += b"%d 0 obj\n%s\nendobj\n" % (n, body.encode())
xref = len(out)
out += b"xref\n0 %d\n0000000000 65535 f \n" % (len(objs) + 1)
out += b"".join(b"%010d 00000 n \n" % o for o in offsets)
out += b"trailer\n<< /Size %d /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF\n" % (len(objs) + 1, xref)
open(sys.argv[1], "wb").write(out)
PY
qpdf --empty --pages "$SRC" "$RANGE" -- "$OUT.tmp"
qpdf "$OUT.tmp" --overlay "$STAMP" -- "$OUT"
echo "built $OUT: $(qpdf --show-npages "$OUT") pages, $(( $(wc -c < "$OUT") / 1024 )) KB"
