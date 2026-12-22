#!/usr/bin/env bash
# Runs in the container: writes /out/<text>-<tool>.pdf. One failure does not stop the rest.
set -uo pipefail
export SOURCE_DATE_EPOCH=1766361600 HOME=/tmp/home
mkdir -p "$HOME" /tmp/work /tmp/stub; cd /tmp/work
# Pandoc loads selnolig (a rule for English ligatures), which crashes on Arabic and Devanagari.
echo '\ProvidesPackage{selnolig}' > /tmp/stub/selnolig.sty
failed=()

make() { # make <name> <command…>: the command writes $name.pdf here
    local name=$1; shift
    if "$@" >"$name.log" 2>&1 && [ -s "$name.pdf" ]; then mv "$name.pdf" /out/; echo "✓ $name"
    else failed+=("$name"); echo "✗ $name"; tail -5 "$name.log"; fi
}
office() { soffice --headless --convert-to pdf "$1" && mv "$(basename "${1%.*}").pdf" "$2.pdf"; }
word() { pandoc "/src/$1.md" "${@:3}" -o "$1.docx" && office "$1.docx" "$2"; }
distill() { pdftops "/out/$1.pdf" "$1.ps" && ps2pdf "$1.ps" "$2.pdf"; }

for text in office alice federalist; do
    for tex in pdflatex xelatex lualatex; do
        make "$text-$tex" pandoc "/src/$text.md" --pdf-engine="$tex" -V geometry:margin=1in -V colorlinks -o "$text-$tex.pdf"
    done
    make "$text-typst" pandoc "/src/$text.md" --pdf-engine=typst -o "$text-typst.pdf"
    make "$text-weasyprint" pandoc "/src/$text.md" --pdf-engine=weasyprint --mathml -o "$text-weasyprint.pdf"
    make "$text-libreoffice" word "$text" "$text-libreoffice"
    make "$text-ps2pdf" distill "$text-pdflatex" "$text-ps2pdf"
done

while read -r key lang dir font; do
    text=udhr-$key; font=${font//_/ }
    vars=(-M "lang=$lang" -M "dir=$dir")
    tex=(-V geometry:margin=1in -V "mainfont=$font")
    case $key in cmn-hans|jpn|kor) tex+=(-V "CJKmainfont=$font") ;; esac
    make "$text-xelatex" pandoc "/src/$text.md" "${vars[@]}" "${tex[@]}" --pdf-engine=xelatex -o "$text-xelatex.pdf"
    make "$text-lualatex" env TEXINPUTS=/tmp/stub: pandoc "/src/$text.md" "${vars[@]}" "${tex[@]}" --pdf-engine=lualatex -o "$text-lualatex.pdf"
    make "$text-typst" pandoc "/src/$text.md" "${vars[@]}" -V "mainfont=$font" --pdf-engine=typst -o "$text-typst.pdf"
    make "$text-weasyprint" pandoc "/src/$text.md" "${vars[@]}" -V "mainfont=$font" --pdf-engine=weasyprint -o "$text-weasyprint.pdf"
    make "$text-libreoffice" word "$text" "$text-libreoffice" "${vars[@]}"
    make "$text-ps2pdf" distill "$text-xelatex" "$text-ps2pdf"
done <<'LANGS'
arb ar rtl Noto_Naskh_Arabic
heb he rtl Noto_Serif_Hebrew
hin hi ltr Noto_Serif_Devanagari
cmn-hans zh-Hans ltr Noto_Serif_CJK_SC
jpn ja ltr Noto_Serif_CJK_JP
kor ko ltr Noto_Serif_CJK_KR
LANGS

pandoc /src/slides.md -o slides.pptx && make slides-libreoffice office slides.pptx slides-libreoffice
make ledger-libreoffice office /src/ledger.csv ledger-libreoffice

echo "$(find /out -name '*.pdf' | wc -l) PDFs, ${#failed[@]} failed: ${failed[*]:-none}"
[ ${#failed[@]} = 0 ]
