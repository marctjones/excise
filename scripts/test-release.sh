#!/usr/bin/env bash
# Tests for one release. Run only when Marc asks. One Debug build, then the
# fast set, Rendering Kind=Unit, and Copy Kind=Unit. Extra suites run only when named.
#
#   scripts/test-release.sh
#   scripts/test-release.sh --app
#   scripts/test-release.sh --print
#   scripts/test-release.sh --encryption
#   scripts/test-release.sh --app --encryption
#
# Does not run scripts/test-all.sh, a corpus or render-quality scan, or
# RenderingContractCoverageTests. Does not start release.yml.
# --app and --print must not run together: App.Tests is serial.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
[ -d "$HOME/.dotnet" ] && export PATH="$HOME/.dotnet:$PATH"

app=0 print=0 encryption=0
for arg in "$@"; do
    case "$arg" in
        --app) app=1 ;;
        --print) print=1 ;;
        --encryption) encryption=1 ;;
        -h|--help)
            cat <<'EOF'
Tests for one release. Run only when Marc asks. One Debug build, then the
fast set, Rendering Kind=Unit, and Copy Kind=Unit. Extra suites run only when named.

  scripts/test-release.sh
  scripts/test-release.sh --app
  scripts/test-release.sh --print
  scripts/test-release.sh --encryption
  scripts/test-release.sh --app --encryption

Does not run scripts/test-all.sh, a corpus or render-quality scan, or
RenderingContractCoverageTests. Does not start release.yml.
--app and --print must not run together: App.Tests is serial.
EOF
            exit 0
            ;;
        *)
            echo "unknown argument: $arg" >&2
            exit 2
            ;;
    esac
done

if [ "$app" = 1 ] && [ "$print" = 1 ]; then
    echo "FAIL: --app and --print cannot run together" >&2
    exit 2
fi

dotnet build excise.sln
dotnet test --solution excise.fast.slnf --no-build \
    --filter-not-class "*RenderingContractCoverageTests*"
dotnet test --project Excise.Rendering.Tests --no-build --filter-trait "Kind=Unit"
dotnet test --project Excise.Copy.Tests --no-build --filter-trait "Kind=Unit"

if [ "$app" = 1 ]; then
    dotnet test --project Excise.App.Tests --no-build
fi
if [ "$print" = 1 ]; then
    scripts/run-print-tests.sh
fi
if [ "$encryption" = 1 ]; then
    EXCISE_REQUIRE_ENCRYPTION_INTEROP_TOOLS=1 \
        dotnet test --project Excise.Rendering.Tests --no-build \
        --filter-method "*EncryptionInteropGateTests*"
fi
