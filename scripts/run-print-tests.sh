#!/usr/bin/env bash
# Prints through the real print system of this Linux computer or Mac, to a printer that exists only while the
# tests run, and checks what it received: pages, paper, copies, look, and that hidden content stayed out.
#
#   scripts/run-print-tests.sh
#
# Nothing goes to a real printer and the default printer stays as it is. Needs mutool, a .NET SDK, and the
# right to add a printer (on a Mac an administrator, on Linux the group lpadmin).
# EXCISE_PRINT_TESTS_KEEP=folder keeps pictures of the sheets that look wrong.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

QUEUE=ExcisePrintTest # VirtualPrinter.QueueName

fail() { echo "FAIL: $*" >&2; exit 1; }
command -v mutool >/dev/null || fail "mutool is not installed (mupdf-tools, or brew install mupdf-tools)"
lpstat -r | grep -q "is running" || fail "CUPS is not running"
default_before="$(lpstat -d 2>&1 || true)"

cleanup() {
  # The tests remove it themselves unless they were killed.
  if lpstat -e | grep -qx "$QUEUE"; then lpadmin -x "$QUEUE"; fi
}
trap cleanup EXIT
trap "exit 130" INT TERM

dotnet build Excise.App.Tests -c Release -v q

EXCISE_PRINT_TESTS=1 dotnet test --project Excise.App.Tests -c Release --no-build \
  --filter-class "*.PrintedPaperTests" --output Detailed

[ "$(lpstat -d 2>&1 || true)" = "$default_before" ] || fail "the default printer changed"
echo "Printing works."
