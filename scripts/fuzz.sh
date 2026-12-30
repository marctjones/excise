#!/usr/bin/env bash
# Coverage-guided fuzzing (SharpFuzz + libFuzzer), #2115-#2117, #2121, #2122.
# How to run: Excise.Fuzz/README.md.
#
#   scripts/fuzz.sh build                      publish, instrument, build the driver
#   scripts/fuzz.sh seed [target|all]          seed and minimise the corpus from test-pdfs/
#   scripts/fuzz.sh <target> [minutes]         fuzz (default 20 minutes); findings in .fuzz/findings/<target>/
#   scripts/fuzz.sh repro <target> <file>...   classify inputs (ok, graceful, exception, oom, hang)
#   scripts/fuzz.sh minimize <target> <file>   minimise one finding with libFuzzer, keeping its class
#
# Everything generated lives in .fuzz/ (gitignored; EXCISE_FUZZ_HOME overrides). Needs
# Homebrew LLVM (brew install llvm): Apple's clang has no libFuzzer runtime.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
HOME_DIR="${EXCISE_FUZZ_HOME:-$ROOT/.fuzz}"
BIN="$HOME_DIR/bin"                  # instrumented: only ever run under the libFuzzer driver
HARNESS="$BIN/Excise.Fuzz"
PLAIN="$HOME_DIR/plain/Excise.Fuzz"  # uninstrumented: repro, limits, seed extraction
DRIVER="$HOME_DIR/libfuzzer-dotnet"
DICT="$ROOT/Excise.Fuzz/pdf.dict"
SHARPFUZZ_VERSION=2.3.0
CLANG="${EXCISE_FUZZ_CLANG:-$(brew --prefix llvm 2>/dev/null || echo /usr/lib/llvm)/bin/clang++}"
TARGETS=(parser xref content text filters ccitt jbig2 dct jpx tiff djvu xps ofd font encrypt interactive xfa render redact)

# Corpora live in the main checkout (a worktree holds only the tracked subset).
MAIN_ROOT="$(cd "$(git -C "$ROOT" rev-parse --git-common-dir)/.." && pwd)"
TEST_PDFS="${EXCISE_TEST_PDFS:-$MAIN_ROOT/test-pdfs}"

mkdir -p "$ROOT/logs" "$HOME_DIR"
LOG="$ROOT/logs/fuzz-${1:-help}-${2:-}-$(date +%Y%m%d-%H%M%S).log"
exec > >(tee -a "$LOG") 2>&1

die() { echo "fuzz.sh: $*" >&2; exit 2; }
is_target() { local t; for t in "${TARGETS[@]}"; do [[ "$t" == "$1" ]] && return 0; done; return 1; }

build() {
  echo "== publish Excise.Fuzz to $BIN"
  rm -rf "$BIN" "$HOME_DIR/plain"
  dotnet publish "$ROOT/Excise.Fuzz/Excise.Fuzz.csproj" -c Release -o "$BIN" -p:UseAppHost=true --nologo -v quiet
  # Instrumented code writes coverage through the driver's shared memory and faults without
  # it, so everything that runs outside the driver uses a second, plain copy.
  cp -R "$BIN" "$HOME_DIR/plain"
  if [[ ! -x "$HOME_DIR/tools/sharpfuzz" ]]; then
    dotnet tool install SharpFuzz.CommandLine --version "$SHARPFUZZ_VERSION" --tool-path "$HOME_DIR/tools"
  fi
  echo "== instrument Excise.Core.dll and the libraries on it, Excise.Rendering.dll and the TIFF reader (the published copies only; never the build output)"
  for library in Core Objects Fonts Content Drawing Annotations Forms Attachments Xfa Redaction HiddenContent Signatures Safety Unredact; do
    "$HOME_DIR/tools/sharpfuzz" "$BIN/Excise.$library.dll"
  done
  "$HOME_DIR/tools/sharpfuzz" "$BIN/Excise.Rendering.dll"
  "$HOME_DIR/tools/sharpfuzz" "$BIN/Excise.Formats.dll" Excise.Formats.Pictures.TiffFile Excise.Formats.DjVu Excise.Formats.Xps Excise.Formats.Ofd Excise.Formats.Shared
  echo "== build the libFuzzer driver with $CLANG"
  [[ -x "$CLANG" ]] || die "no clang++ with libFuzzer at $CLANG (brew install llvm, or set EXCISE_FUZZ_CLANG)"
  "$CLANG" -O2 -fsanitize=fuzzer "$ROOT/Excise.Fuzz/native/libfuzzer-dotnet.cc" -o "$DRIVER"
  "$PLAIN" list
}

need_build() { [[ -x "$HARNESS" && -x "$PLAIN" && -x "$DRIVER" ]] || build; }

# A .NET child stuck in a hang outlives its driver: stop this target's orphans (parent pid 1).
kill_orphans() {
  ps -eo pid=,ppid=,command= | awk -v cmd="$HARNESS fuzz $1" '$2==1 && index($0, cmd) {print $1}' | while read -r pid; do
    kill -9 "$pid" 2>/dev/null || true
  done
}

# libfuzzer-dotnet's shared-memory segment (64 KiB map + 1 MiB input) leaks when the driver
# traps; remove unattached ones of exactly that size so later runs do not run out.
# macOS allows about 4 MB of System V shared memory in all, so at most three fuzzers at once.
clean_shm() {
  ipcs -m -a 2>/dev/null | awk '$1=="m" && $9==0 && $10==1114112 {print $2}' | while read -r id; do
    ipcrm -m "$id" 2>/dev/null || true
  done
}

# A corpus entry that hangs or kills the process would stop every restart at corpus load.
# libFuzzer names both the artifact and the corpus entry by the input's SHA-1: move it aside.
quarantine() {
  local t=$1 findings=$2 a sha
  for a in "$findings"/timeout-* "$findings"/crash-*; do
    [[ -e "$a" ]] || continue
    sha=${a##*-}
    if [[ -e "$HOME_DIR/corpus/$t/$sha" ]]; then
      mkdir -p "$HOME_DIR/quarantine/$t"; mv "$HOME_DIR/corpus/$t/$sha" "$HOME_DIR/quarantine/$t/"
      echo "== quarantined corpus entry $sha (see $a)"
    fi
  done
}

limits() { "$PLAIN" limits "$1"; }

# Sets TIMEOUT, MEM_MB, MAX_LEN and caps the .NET child's managed heap (#2122).
apply_limits() {
  read -r TIMEOUT MEM_MB MAX_LEN < <(limits "$1")
  export DOTNET_GCHeapHardLimit
  DOTNET_GCHeapHardLimit=$(printf '0x%x' $((MEM_MB * 1024 * 1024)))
}

# The .NET child gets a pool thread's 1.5 MB stack, as in the app (ProductStackBytes in Program.cs).
driver() (
  local target=$1; shift
  ulimit -s 1536
  "$DRIVER" --target_path="$HARNESS" --target_arg="fuzz,$target" \
    -timeout="$TIMEOUT" -max_len="$MAX_LEN" -rss_limit_mb=0 -dict="$DICT" "$@"
)

seed() {
  local which=${1:-all} t
  need_build
  local raw="$HOME_DIR/seeds-raw"
  rm -rf "$raw"; mkdir -p "$raw/pdf" "$raw/payload" "$raw/encrypt"
  [[ -d "$TEST_PDFS" ]] || die "no corpora at $TEST_PDFS (scripts/download-test-pdfs.sh)"
  echo "== copy seed PDFs from $TEST_PDFS (<= 256 KiB; verapdf capped at 600 so it does not dominate)"
  {
    find "$TEST_PDFS" -name '*.pdf' -size -256k -not -path '*/verapdf-corpus/*'
    find "$TEST_PDFS/verapdf-corpus" -name '*.pdf' -size -256k 2>/dev/null | sort | awk 'NR % 4 == 0' | head -600
  } | tr '\n' '\0' | xargs -0 shasum -a 256 | while read -r sum f; do
    cp "$f" "$raw/pdf/${sum:0:16}.pdf"
  done
  echo "$(ls "$raw/pdf" | wc -l | tr -d ' ') distinct seed PDFs"
  "$PLAIN" extract "$raw/payload" "$raw"/pdf/*.pdf 2>/dev/null | tail -1
  grep -la '/Encrypt' "$raw"/pdf/*.pdf | while read -r f; do cp "$f" "$raw/encrypt/"; done
  for t in "${TARGETS[@]}"; do
    [[ "$which" == all || "$which" == "$t" ]] || continue
    local src="$raw/pdf"
    [[ -d "$raw/payload/$t" ]] && src="$raw/payload/$t"
    [[ "$t" == encrypt ]] && src="$raw/encrypt"
    [[ "$t" == tiff ]] && src="$ROOT/Excise.Formats.Tests/Pictures/Tiff"
    [[ "$t" == djvu ]] && src="$ROOT/Excise.Formats.Tests/DjVu/Samples"
    if [[ "$t" == xps || "$t" == ofd ]]; then
      src="$raw/packages/$t"
      find "$ROOT/tests/file-types/files" "$TEST_PDFS/file-types" "$TEST_PDFS/xps-ofd" -name "*.$t" 2>/dev/null | tr '\n' '\0' \
        | xargs -0 "$PLAIN" unpack "$src"
    fi
    local corpus="$HOME_DIR/corpus/$t"
    rm -rf "$corpus"; mkdir -p "$corpus"
    apply_limits "$t"
    echo "== minimise seeds for $t with libFuzzer -merge=1"
    driver "$t" -merge=1 "$corpus" "$src" 2>&1 | grep -E 'MERGE-OUTER|INFO: (Loaded|seed)' || true
    kill_orphans "$t"; clean_shm
    echo "$t: $(ls "$corpus" | wc -l | tr -d ' ') seeds kept of $(ls "$src" | wc -l | tr -d ' ')"
    { echo "# corpus manifest, $(date -u +%FT%TZ), target $t, from $TEST_PDFS"; (cd "$corpus" && ls | sort); } \
      > "$HOME_DIR/corpus/$t.manifest"
  done
}

fuzz() {
  local t=$1 minutes=${2:-20}
  need_build
  [[ -d "$HOME_DIR/corpus/$t" ]] || seed "$t"
  apply_limits "$t"
  local findings="$HOME_DIR/findings/$t"; mkdir -p "$findings"
  export EXCISE_FUZZ_FINDINGS="$findings"
  local deadline=$(( $(date +%s) + minutes * 60 )) left
  echo "== fuzz $t for $minutes min (timeout ${TIMEOUT}s, managed heap ${MEM_MB} MB, max_len $MAX_LEN)"
  # libFuzzer stops at a hang or a process death; restart it until the time is used.
  # Exceptions do not stop it: the harness saves one input per stack hash and carries on.
  while left=$(( deadline - $(date +%s) )); (( left > 30 )); do
    driver "$t" -max_total_time="$left" -print_final_stats=1 \
      -artifact_prefix="$findings/" "$HOME_DIR/corpus/$t" || echo "== libFuzzer exited $? (finding saved above); restarting"
    kill_orphans "$t"; clean_shm
    quarantine "$t" "$findings"
  done
  echo "== findings for $t:"; ls -1 "$findings" | grep -v '\.txt$' || echo "(none)"
}

repro() {
  local t=$1; shift
  need_build; apply_limits "$t"
  "$PLAIN" repro "$t" "$@"
}

minimize() {
  local t=$1 file=$2
  need_build; apply_limits "$t"
  local verdict out="$file.min"
  verdict=$("$PLAIN" repro "$t" "$file" | head -1 || true)
  echo "$verdict"
  case "$verdict" in
    *": exception "*|*": oom "*|*": stack "*)
      export EXCISE_FUZZ_STRICT_HASH
      EXCISE_FUZZ_STRICT_HASH=$(awk '{print $3}' <<<"$verdict")
      ;;
    *": hang "*) ;;               # libFuzzer keeps only inputs that still time out
    *) echo "not a finding under the harness (a process death? try it under the driver)";;
  esac
  driver "$t" -minimize_crash=1 -runs=1000 -exact_artifact_path="$out" "$file" || true
  kill_orphans "$t"; clean_shm
  [[ -f "$out" ]] && { echo "minimised: $out ($(wc -c <"$out" | tr -d ' ') bytes, was $(wc -c <"$file" | tr -d ' '))"; "$PLAIN" repro "$t" "$out" || true; }
}

cmd=${1:-}
case "$cmd" in
  build) build ;;
  seed) seed "${2:-all}" ;;
  repro) [[ $# -ge 3 ]] && is_target "$2" || die "usage: fuzz.sh repro <target> <file>..."; shift; repro "$@" ;;
  minimize) [[ $# -eq 3 ]] && is_target "$2" || die "usage: fuzz.sh minimize <target> <file>"; minimize "$2" "$3" ;;
  *) is_target "$cmd" || die "usage: fuzz.sh build | seed [target] | <$(IFS='|'; echo "${TARGETS[*]}")> [minutes] | repro | minimize"
     fuzz "$cmd" "${2:-20}" ;;
esac
