#!/usr/bin/env bash
# Opens every .rtf file of a directory in Pages, hidden and behind the other windows, and saves each as a
# .docx file in another. bench/run-copy-bench.sh --pages uses it (#2767). macOS only. The clipboard is not
# touched, so this is Pages reading what a paste would hand it, not a paste. Pages does not open HTML.
#
#   bench/paste-into-pages.sh <directory with .rtf files> <output directory>
#
# macOS asks once whether the calling program may control Pages. Only the files opened here are closed, and
# without saving; Pages is left running, because other documents may be open in it.
set -euo pipefail
[[ $# -eq 2 ]] || { echo "usage: $0 <directory with .rtf files> <output directory>" >&2; exit 2; }
mkdir -p "$2"
in="$(cd "$1" && pwd)"; out="$(cd "$2" && pwd)"

failed=0
for rtf in "$in"/*.rtf; do
  name="$(basename "$rtf" .rtf)"
  open -g -j -a Pages "$rtf"
  if ! osascript - "$name" "$out/$name.docx" <<'APPLESCRIPT'
on run {docName, target}
  with timeout of 60 seconds
    tell application "Pages"
      repeat 240 times
        if exists document docName then exit repeat
        delay 0.25
      end repeat
      export document docName to POSIX file target as Microsoft Word
      close document docName saving no
    end tell
  end timeout
end run
APPLESCRIPT
  then echo "Pages could not convert $name.rtf" >&2; failed=1; fi
done
exit "$failed"
