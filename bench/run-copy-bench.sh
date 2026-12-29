#!/usr/bin/env bash
# Copying benchmark (#2767, #2768): how much of a document survives copying it out of a PDF and pasting
# it into a word processor, scored against the document the PDF was made from. Run by hand; nothing calls
# it. No window opens and the clipboard is not touched.
#
#   bench/run-copy-bench.sh
#   bench/run-copy-bench.sh --earlier tests/copy-benchmark/first-results.tsv   # show what changed since then
#   bench/run-copy-bench.sh --readers <dir>   # also score what other readers put on the clipboard (#2323)
#   bench/run-copy-bench.sh --pages           # also open the copies in Pages, hidden (macOS)
#   bench/run-copy-bench.sh --held-out        # score the documents that no fix may be tuned on, instead
#   bench/run-copy-bench.sh --keep            # keep the PDFs, the copies and the pasted files
#
# Writes logs/copy-bench/<stamp>/: summary.md; results.tsv, every score; faults.tsv, what was wrong.
#
# Sources      tests/copy-benchmark/sources, and office.md of containers/corpus-generator. The statutes are
#              real: tests/copy-benchmark/statutes has the published PDF and the published HTML as its answer.
#              So are the court opinions, the scan and the tax publication in tests/copy-benchmark/official; their
#              answers were checked by hand against the page.
# --held-out   tests/copy-benchmark/held-out: federal contract clauses, US Code sections and EU acts, real too.
#              They show how copying does on documents nobody looked at while fixing it. Fix faults with the other
#              documents; a fix tuned on these makes them useless.
# PDFs         made here by LibreOffice, with and without tags, and by Chrome where it is installed; also
#              the office-*.pdf in test-pdfs/generated-producers (see containers/corpus-generator), and
#              tests/copy-benchmark/exports/<source>.<program>.pdf, for programs that cannot run here.
# --readers    <dir>/<reader>/<source>.<program>.<selection>.{html,rtf,txt}, copied from the PDFs of a
#              --keep run. The selection is "all" or a name from tests/copy-benchmark/selections.tsv.
#              bench/copy_from_readers.py and bench/copy-from-preview.swift make them on a Mac, and
#              bench/paste_into_apps.py adds real pastes, <...>.paste-<app>.docx. A reader that copies plain
#              text only scores nothing for lists, tables, bold text and links, because a paste has none.
#              Pastes of Excise's own copies go in <dir>/excise. The tables by kind of document compare the
#              copies that every reader has.
#
# LibreOffice does the pasting: it opens the copied HTML or RTF and saves it as .docx, and pandoc reads
# that the same way as the source. The reader "source" is the control: the source's own HTML and RTF, as
# LibreOffice writes them, pasted the same way. What it loses is the fault of the method, not of Excise.
# With --pages, Pages opens the RTF as well: the format "rtf-pages". See bench/paste-into-pages.sh.
# LibreOffice also restarts some numbered lists when it opens HTML, so for lists the RTF scores say more.
set -euo pipefail
cd "$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

EARLIER=""; READERS=""; PAGES=0; KEEP=0; CASES="tests/copy-benchmark"
while [[ $# -gt 0 ]]; do
  case "$1" in
    --earlier) EARLIER="$2"; shift 2 ;;
    --readers) READERS="$2"; shift 2 ;;
    --pages) PAGES=1; shift ;;
    --held-out) CASES="tests/copy-benchmark/held-out"; shift ;;
    --keep) KEEP=1; shift ;;
    -h|--help) awk 'NR > 1 { if (!/^#/) exit; sub(/^# ?/, ""); print }' "$0"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

find_program() { # find_program <name or path>...: the first one that exists
  local p; for p in "$@"; do command -v "$p" 2>/dev/null && return; done; return 1
}
SOFFICE="$(find_program soffice /Applications/LibreOffice.app/Contents/MacOS/soffice)" || { echo "need LibreOffice" >&2; exit 2; }
PANDOC="$(find_program pandoc)" || { echo "need pandoc" >&2; exit 2; }
CHROME="$(find_program google-chrome chromium "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome")" || echo "no Chrome: its PDFs are left out"

OUT="logs/copy-bench/$(date +%Y%m%d-%H%M%S)"; WORK="$OUT/work"
mkdir -p "$WORK"/{original,docx,sources,pdf,copies/excise,copies/source}
trap '[[ $KEEP = 1 ]] || rm -rf "$WORK"' EXIT

office() { # office <filter> <out dir> <file>...: a profile of its own, so that an open LibreOffice is left alone
  "$SOFFICE" "-env:UserInstallation=file://$PWD/$WORK/profile" --headless --convert-to "$1" --outdir "$2" "${@:3}" >>"$WORK/office.log" 2>&1
}
DOCX="docx:MS Word 2007 XML"

echo "sources ..."
if [[ -d "$CASES/sources" ]]; then
  cp "$CASES"/sources/*.fodt "$WORK/original/"
  "$PANDOC" containers/corpus-generator/office.md -M title= -M author= -M date= -o "$WORK/original/office.docx"
  office "$DOCX" "$WORK/docx" "$WORK"/original/*.fodt
  cp "$WORK/original/office.docx" "$WORK/docx/"
  for docx in "$WORK"/docx/*.docx; do "$PANDOC" "$docx" -f docx+styles -t json -o "$WORK/sources/$(basename "$docx" .docx).json"; done
fi
for html in "$CASES"/{statutes,official}/*.html; do
  [[ -f "$html" ]] || continue
  "$PANDOC" "$html" -t json -o "$WORK/sources/$(basename "$html" .html).json"; cp "$html" "$WORK/original/"
done

echo "PDFs ..."
if [[ -d "$CASES/sources" ]]; then
  for tagged in true false; do
    office "pdf:writer_pdf_Export:{\"UseTaggedPDF\":{\"type\":\"boolean\",\"value\":\"$tagged\"}}" "$WORK/pdf-$tagged" "$WORK"/original/*.{fodt,docx}
    program=libreoffice; [[ $tagged = true ]] || program=libreoffice-untagged
    for pdf in "$WORK/pdf-$tagged"/*.pdf; do mv "$pdf" "$WORK/pdf/$(basename "$pdf" .pdf).$program.pdf"; done
  done
  if [[ -n "$CHROME" ]]; then
    for docx in "$WORK"/docx/*.docx; do
      name="$(basename "$docx" .docx)"; css=(--css print.css); cp "$CASES"/sources/*.css "$WORK/"
      [[ ! -f "$CASES/sources/$name.css" ]] || css+=(--css "$name.css")
      "$PANDOC" "$docx" --to html-task_lists --standalone --mathml --metadata title=" " "${css[@]}" -o "$WORK/$name.html"
      "$CHROME" --headless --no-sandbox --disable-gpu --disable-background-networking "--user-data-dir=$PWD/$WORK/chrome" --no-pdf-header-footer \
        "--print-to-pdf=$PWD/$WORK/pdf/$name.chrome.pdf" "file://$PWD/$WORK/$name.html" >>"$WORK/chrome.log" 2>&1
    done
  fi
  for pdf in test-pdfs/generated-producers/office-*.pdf; do
    [[ ! -f "$pdf" || "$pdf" = *-libreoffice.pdf ]] || cp "$pdf" "$WORK/pdf/office.$(basename "${pdf#*office-}")"
  done
fi
for pdf in "$CASES"/{exports,statutes,official}/*.pdf; do [[ ! -f "$pdf" ]] || cp "$pdf" "$WORK/pdf/"; done

echo "copying ..."
dotnet build tools/Excise.RenderTools -c Release --nologo -v q
TOOL="tools/Excise.RenderTools/bin/Release/net10.0/Excise.RenderTools.dll"
dotnet "$TOOL" copy-bench copy --pdfs "$WORK/pdf" --selections "$CASES/selections.tsv" --out "$WORK/copies/excise"
if [[ -d "$CASES/sources" ]]; then
  office "html:HTML (StarWriter)" "$WORK/control" "$WORK"/original/*.{fodt,docx}
  office "rtf:Rich Text Format" "$WORK/control" "$WORK"/original/*.{fodt,docx}
fi
office "rtf:Rich Text Format" "$WORK/control" "--infilter=HTML (StarWriter)" "$WORK"/original/*.html
for file in "$WORK"/control/*.{html,rtf}; do [[ -f "$file" ]] || continue; name="$(basename "$file")"; cp "$file" "$WORK/copies/source/${name%.*}.original.all.${name##*.}"; done
if [[ -n "$READERS" ]]; then
  for reader in "$READERS"/*/; do
    name="$(basename "$reader")"; mkdir -p "$WORK/copies/$name"; cp -R "$reader/." "$WORK/copies/$name/"
    # A reader that copies plain text only: a part of a page is that part of the whole copy.
    compgen -G "$WORK/copies/$name/*.rtf" >/dev/null || compgen -G "$WORK/copies/$name/*.html" >/dev/null ||
      dotnet "$TOOL" copy-bench cut --selections "$CASES/selections.tsv" "$WORK/copies/$name"
  done
fi

echo "pasting ..."
for reader in "$WORK"/copies/*/; do
  for format in html rtf; do
    compgen -G "$reader*.$format" >/dev/null || continue
    # "HTML (StarWriter)" opens a page as a text document; without it LibreOffice opens its web page editor.
    filter=(); [[ $format = rtf ]] || filter=("--infilter=HTML (StarWriter)")
    office "$DOCX" "$WORK/pasted" ${filter[@]+"${filter[@]}"} "$reader"*."$format"
    for docx in "$WORK"/pasted/*.docx; do "$PANDOC" "$docx" -t json -o "$reader$(basename "$docx" .docx).$format.json"; done
    rm -r "$WORK/pasted"
  done
  if [[ $PAGES = 1 ]] && compgen -G "$reader*.rtf" >/dev/null; then
    bench/paste-into-pages.sh "$reader" "$WORK/pages"
    dotnet "$TOOL" copy-bench number "$WORK/pages"
    for docx in "$WORK"/pages/*.docx; do "$PANDOC" "$docx" -t json -o "$reader$(basename "$docx" .docx).rtf-pages.json"; done
    rm -r "$WORK/pages"
  fi
  # What bench/paste_into_apps.py saved: a real paste.
  for docx in "$reader"*.paste-*.docx; do
    [[ -f "$docx" ]] || continue
    mkdir -p "$WORK/one"; mv "$docx" "$WORK/one/"; name="$(basename "$docx")"
    [[ "$name" != *.paste-pages.docx ]] || dotnet "$TOOL" copy-bench number "$WORK/one"
    "$PANDOC" "$WORK/one/$name" -t json -o "$reader${name%.docx}.json"; rm -r "$WORK/one"
  done
done

dotnet "$TOOL" copy-bench score --sources "$WORK/sources" --copies "$WORK/copies" --selections "$CASES/selections.tsv" \
  --documents "$CASES/documents.tsv" --out "$OUT" ${EARLIER:+--earlier "$EARLIER"}
{ echo; echo "Made with $("$SOFFICE" --version | tr -d '\n'), $("$PANDOC" --version | head -1), ${CHROME:+$("$CHROME" --version), }commit $(git rev-parse --short HEAD)."; } >>"$OUT/summary.md"
sed -n '1,/^## Whole documents, one/p' "$OUT/summary.md" | sed '$d'
echo "$OUT/summary.md, results.tsv, faults.tsv"
