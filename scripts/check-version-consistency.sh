#!/usr/bin/env bash
# The version excise REPORTS must be the version it IS (#1627).
#
# Until 2026-09-18 nothing set an assembly version, so every build carried
# .NET's 1.0.0 default. The About window said "version 1.0.0" and the CLI's
# version flag printed "1.0.0+<sha>" inside a bundle whose Info.plist said
# 3.10.0 — the user was told the wrong number by two surfaces at once, through
# a whole release cycle, because no check compared them.
#
# This compares the two things a human edits:
#
#   Directory.Build.props  <VersionPrefix>   what every assembly reports
#   CHANGELOG.md           newest [x.y.z]    what the release is called
#                                           (or [x.y.z-rcN] for a prerelease)
#
# The third, the bundle's Info.plist, needs no check: scripts/build-macos-app.sh
# writes it and the assemblies from the same --version argument.
#
# Exit 0 match, 1 mismatch, 2 usage/parse failure. No dotnet, no network, ~20ms.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

PROPS="Directory.Build.props"
CHANGELOG="CHANGELOG.md"

if [ "${1:-}" = "--self-test" ]; then
    work="$(mktemp -d)"
    trap 'rm -rf "$work"' EXIT
    mkdir -p "$work/scripts"
    cp "$0" "$work/scripts/"
    # A matching pair passes.
    printf '<Project><PropertyGroup><VersionPrefix>9.9.9</VersionPrefix></PropertyGroup></Project>\n' > "$work/$PROPS"
    printf '# Changelog\n\n## [Unreleased]\n\n## [9.9.9] - 2026-01-01\n' > "$work/$CHANGELOG"
    ( cd "$work" && bash scripts/check-version-consistency.sh >/dev/null ) \
        || { echo "SELFTEST FAIL: a matching pair must pass"; exit 1; }
    # A mismatch fails — the case the gate exists for.
    printf '# Changelog\n\n## [Unreleased]\n\n## [9.9.10] - 2026-01-01\n' > "$work/$CHANGELOG"
    if ( cd "$work" && bash scripts/check-version-consistency.sh >/dev/null 2>&1 ); then
        echo "SELFTEST FAIL: a mismatch must fail"; exit 1
    fi
    # The 1.0.0 default fails even if someone writes it into both.
    printf '<Project><PropertyGroup><VersionPrefix>1.0.0</VersionPrefix></PropertyGroup></Project>\n' > "$work/$PROPS"
    printf '# Changelog\n\n## [Unreleased]\n\n## [1.0.0] - 2026-01-01\n' > "$work/$CHANGELOG"
    if ( cd "$work" && bash scripts/check-version-consistency.sh >/dev/null 2>&1 ); then
        echo "SELFTEST FAIL: the 1.0.0 .NET default must fail"; exit 1
    fi
    # A missing VersionPrefix fails rather than passing vacuously.
    printf '<Project><PropertyGroup></PropertyGroup></Project>\n' > "$work/$PROPS"
    if ( cd "$work" && bash scripts/check-version-consistency.sh >/dev/null 2>&1 ); then
        echo "SELFTEST FAIL: a missing VersionPrefix must fail"; exit 1
    fi
    # --tag agrees with the tree.
    printf '<Project><PropertyGroup><VersionPrefix>9.9.9</VersionPrefix></PropertyGroup></Project>\n' > "$work/$PROPS"
    printf '# Changelog\n\n## [Unreleased]\n\n## [9.9.9] - 2026-01-01\n' > "$work/$CHANGELOG"
    ( cd "$work" && bash scripts/check-version-consistency.sh --tag v9.9.9 >/dev/null ) \
        || { echo "SELFTEST FAIL: a matching tag must pass"; exit 1; }
    ( cd "$work" && bash scripts/check-version-consistency.sh --tag refs/tags/v9.9.9 >/dev/null ) \
        || { echo "SELFTEST FAIL: a fully-qualified tag ref must pass"; exit 1; }
    # --tag that disagrees with the tree FAILS. This is the whole point: a
    # tagged build stamps from the tree, so a mismatch ships a wrong version.
    if ( cd "$work" && bash scripts/check-version-consistency.sh --tag v9.9.10 >/dev/null 2>&1 ); then
        echo "SELFTEST FAIL: a tag that disagrees with VersionPrefix must fail"; exit 1
    fi
    # A prerelease heading is a released heading: the suffix is part of the name.
    printf '<Project><PropertyGroup><VersionPrefix>9.9.9-rc1</VersionPrefix></PropertyGroup></Project>\n' > "$work/$PROPS"
    printf '# Changelog\n\n## [Unreleased]\n\n## [9.9.9-rc1] - 2026-01-01\n' > "$work/$CHANGELOG"
    ( cd "$work" && bash scripts/check-version-consistency.sh >/dev/null ) \
        || { echo "SELFTEST FAIL: a matching prerelease pair must pass"; exit 1; }
    ( cd "$work" && bash scripts/check-version-consistency.sh --tag v9.9.9-rc1 >/dev/null ) \
        || { echo "SELFTEST FAIL: a matching prerelease tag must pass"; exit 1; }
    if ( cd "$work" && bash scripts/check-version-consistency.sh --tag v9.9.9 >/dev/null 2>&1 ); then
        echo "SELFTEST FAIL: a finished tag must not match a prerelease tree"; exit 1
    fi
    echo "check-version-consistency: OK (10 checks)"
    exit 0
fi

# --tag vX.Y.Z: the release tag must name the version the tree declares (#1627).
# This is what makes the About window right on a tagged build without anyone
# remembering to bump anything: the tag cannot disagree with the tree.
TAG=""
if [ "${1:-}" = "--tag" ]; then
    TAG="${2:-}"
    [ -n "$TAG" ] || { echo "usage: $0 --tag vX.Y.Z[-rcN]" >&2; exit 2; }
fi

[ -f "$PROPS" ] || { echo "no $PROPS" >&2; exit 2; }
[ -f "$CHANGELOG" ] || { echo "no $CHANGELOG" >&2; exit 2; }

props_version="$(sed -n 's:.*<VersionPrefix>\([^<]*\)</VersionPrefix>.*:\1:p' "$PROPS" | head -1)"
changelog_version="$(sed -n 's/^## \[\([0-9][0-9A-Za-z.-]*\)\].*/\1/p' "$CHANGELOG" | head -1)"

if [ -z "$props_version" ]; then
    echo "FAIL: $PROPS declares no <VersionPrefix>." >&2
    echo "      Without it every assembly reports .NET's 1.0.0 default and the" >&2
    echo "      About window lies to the user." >&2
    exit 1
fi
if [ -z "$changelog_version" ]; then
    echo "FAIL: no released heading like '## [3.10.0]' or '## [3.59.0-rc1]' in $CHANGELOG." >&2
    exit 2
fi
if [ "$props_version" = "1.0.0" ]; then
    echo "FAIL: VersionPrefix is 1.0.0, which is .NET's default and what this" >&2
    echo "      check exists to catch. Set the real version." >&2
    exit 1
fi
if [ "$props_version" != "$changelog_version" ]; then
    echo "FAIL: version mismatch" >&2
    echo "  $PROPS   VersionPrefix = $props_version" >&2
    echo "  $CHANGELOG newest release = $changelog_version" >&2
    echo "Bump VersionPrefix with the release, or add the CHANGELOG heading." >&2
    exit 1
fi

if [ -n "$TAG" ]; then
    tag_version="${TAG#refs/tags/}"
    tag_version="${tag_version#v}"
    if [ "$tag_version" != "$props_version" ]; then
        echo "FAIL: the tag and the tree declare different versions" >&2
        echo "  tag                     = $TAG (version $tag_version)" >&2
        echo "  $PROPS   VersionPrefix = $props_version" >&2
        echo "" >&2
        echo "A tagged build stamps the assemblies from the TREE, so this ships a" >&2
        echo "binary whose About window disagrees with the release it is called." >&2
        echo "That is #1627, which shipped 1.0.0 for a whole release cycle." >&2
        echo "" >&2
        echo "  scripts/set-version.sh $tag_version   # then commit, then re-tag" >&2
        exit 1
    fi
    echo "version consistency OK: $TAG == $props_version (props) == $changelog_version (changelog)"
    exit 0
fi

echo "version consistency OK: $props_version (props) == $changelog_version (changelog newest release)"
