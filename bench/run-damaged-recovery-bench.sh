#!/usr/bin/env bash
# Damaged-file recovery benchmark (#2194): how much content excise recovers from damaged PDFs
# versus mutool, pdftocairo/pdftotext, PDFium (out of process) and qpdf. Run by hand; nothing
# calls it. Writes logs/damaged-recovery/<stamp>/{results.tsv,summary.md,run.log}.
#
#   bench/run-damaged-recovery-bench.sh                 # known-damaged corpus files + seeded copies
#   SEED=7 N_CLEAN=12 JOBS=3 bench/run-damaged-recovery-bench.sh
#
# Inputs, both copied (never symlinked) under logs/damaged-recovery/inputs/ (gitignored; NOT under test-pdfs, whose corpus tests walk every PDF there):
#   found/      files in test-pdfs/pdfium and test-pdfs/pdfjs for which `qpdf --check` reports
#               damage / reconstruction / recovery (qpdf is the independent judge, not excise)
#   synthetic/  N_CLEAN clean files, each + a clean control + one copy per seeded fault
# Corpus root defaults to this checkout's test-pdfs, else the main checkout's (worktrees have none).
set -euo pipefail
cd "$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

SEED="${SEED:-7}"; N_CLEAN="${N_CLEAN:-12}"; JOBS="${JOBS:-3}"
MAX_PAGES="${MAX_PAGES:-3}"; DPI="${DPI:-50}"; FILE_TIMEOUT="${FILE_TIMEOUT:-240}"
TMO=$(command -v timeout || command -v gtimeout || { echo "need timeout/gtimeout" >&2; exit 2; })

MAIN="$(dirname "$(git rev-parse --path-format=absolute --git-common-dir)")"
CORPUS_ROOT="test-pdfs"; [[ -d test-pdfs/pdfjs ]] || CORPUS_ROOT="$MAIN/test-pdfs"
VENDOR="tools/vendor"; [[ -d $VENDOR/pdfium ]] || VENDOR="$MAIN/tools/vendor"
# Without these PDFium (and PDFBox) silently drop out of the comparison.
export EXCISE_PDFIUM_LIB="${EXCISE_PDFIUM_LIB:-$(ls "$PWD/$VENDOR"/pdfium/lib/libpdfium.* 2>/dev/null | head -1 || true)}"
[[ -z "$EXCISE_PDFIUM_LIB" && -d $VENDOR/pdfium/lib ]] && EXCISE_PDFIUM_LIB="$(ls "$VENDOR"/pdfium/lib/libpdfium.* | head -1)"
[[ -f "${EXCISE_PDFIUM_LIB:-}" ]] || { echo "PDFium library not found under $VENDOR; set EXCISE_PDFIUM_LIB" >&2; exit 2; }
case "$EXCISE_PDFIUM_LIB" in /*) ;; *) EXCISE_PDFIUM_LIB="$PWD/$EXCISE_PDFIUM_LIB";; esac
export EXCISE_RENDERTOOLS_DLL="$PWD/tools/Excise.RenderTools/bin/Release/net10.0/Excise.RenderTools.dll"

STAMP="$(date +%Y%m%d-%H%M%S)"; OUT="logs/damaged-recovery/$STAMP"; mkdir -p "$OUT"
exec > >(tee -a "$OUT/run.log") 2>&1
echo "damaged-recovery bench $STAMP seed=$SEED corpus=$CORPUS_ROOT pdfium=$EXCISE_PDFIUM_LIB"

dotnet build tools/Excise.RenderTools -c Release --nologo -v q | tail -3

IN="logs/damaged-recovery/inputs"; mkdir -p "$IN/found" "$IN/synthetic"
if [[ -z "$(ls -A "$IN/found" 2>/dev/null)" ]]; then
  echo "selecting known-damaged files with qpdf --check ..."
  for f in "$CORPUS_ROOT"/pdfium/*.pdf "$CORPUS_ROOT"/pdfjs/*.pdf; do
    chk=$("$TMO" 20 qpdf --check "$f" 2>&1 || true)   # not `| grep -q`: SIGPIPE + pipefail
    if grep -qiE "reconstruct|damaged|recover" <<<"$chk"; then
      cp "$f" "$IN/found/$(basename "$(dirname "$f")")__$(basename "$f")"
    fi
  done
fi
if [[ -z "$(ls -A "$IN/synthetic" 2>/dev/null)" ]]; then
  python3 -I bench/make-damaged-copies.py "$IN/synthetic" "$SEED" "$N_CLEAN" "$CORPUS_ROOT/pdfjs" "$CORPUS_ROOT/pdfium"
fi
echo "found: $(ls "$IN/found" | wc -l | tr -d ' ') files, synthetic: $(ls "$IN/synthetic" | wc -l | tr -d ' ') files"

measure_one() { # one process per file: a hang or crash costs one row
  local f="$1" row rc
  row=$("$TMO" "$FILE_TIMEOUT" dotnet "$EXCISE_RENDERTOOLS_DLL" damaged-recovery --pdf "$f" \
        --max-pages "$MAX_PAGES" --dpi "$DPI" 2>/dev/null) && rc=0 || rc=$?
  if [[ $rc -eq 0 && -n "$row" ]]; then printf '%s\t%s\n' "$(basename "$(dirname "$f")")" "$row"
  else
    local why=CRASH; [[ $rc -eq 124 ]] && why=HANG
    printf '%s\t%s\t%s\t%s\t%s\tNA\n' "$(basename "$(dirname "$f")")" "$(basename "$f")" "$(wc -c <"$f" | tr -d ' ')" "0" "$why:exit$rc"
  fi
}
export -f measure_one; export TMO FILE_TIMEOUT EXCISE_RENDERTOOLS_DLL MAX_PAGES DPI

{ printf 'set\t'; dotnet "$EXCISE_RENDERTOOLS_DLL" damaged-recovery --header; } > "$OUT/results.tsv"
find "$IN/found" "$IN/synthetic" -name '*.pdf' | sort \
  | xargs -P "$JOBS" -I{} bash -c 'measure_one "$1"' _ {} | sort -t$'\t' -k1,2 >> "$OUT/results.tsv"

python3 -I bench/summarize-damaged-recovery.py "$OUT/results.tsv" > "$OUT/summary.md"
echo "done: $OUT/results.tsv $OUT/summary.md"
