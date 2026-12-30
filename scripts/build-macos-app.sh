#!/usr/bin/env bash
# Build a macOS .app bundle for excise (the Excise.App GUI), self-contained.
# Produces dist/excise-<version>-macos-<arch>.zip (+ .sha256).
#
# Must run on macOS (uses sips / iconutil / ditto). The .app is AD-HOC
# SIGNED (#635, codesign --sign -) for a stable local app identity across
# rebuilds — that is not the same as being signed for distribution.
#
# Distribution signing and notarization are DECLINED, not pending (#629).
# excise is built for an audience of one — the author, on their own machines —
# so accepting the Gatekeeper prompt once at install (right-click → Open, or
# `xattr -dr com.apple.quarantine excise.app`) is the intended workflow, not a
# workaround for missing work. A Developer ID cert, notarytool submission and
# CI secret handling are recurring cost for a distribution problem that does
# not exist here.
#
# This flips the moment excise goes to anyone else: telling OTHER people to
# bypass Gatekeeper to run redaction software is genuinely harmful hygiene,
# which is what #629 was originally filed about. Reopen it before publishing.
# Integrity is still checkable meanwhile — releases ship .sha256 alongside the
# zips.
#
# Usage:
#   scripts/build-macos-app.sh --version 2.4.1 [--rid osx-arm64] [--output dist] [--aot] [--perf-scenarios]
#
# --perf-scenarios adds tools/Excise.PerfScenarios, which bench/run-gui-perf-scenarios.sh drives. Never for a release.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

VERSION="0.0.0"
RID="osx-arm64"
OUT="$ROOT/dist"
AOT=0
SYMBOLS_OUT=""
PERF_SCENARIOS=0
while [[ $# -gt 0 ]]; do
    case "$1" in
        --version) VERSION="$2"; shift 2 ;;
        --rid)     RID="$2"; shift 2 ;;
        --output)  OUT="$2"; shift 2 ;;
        --aot)     AOT=1; shift ;;
        --perf-scenarios) PERF_SCENARIOS=1; shift ;;
        --symbols-output) SYMBOLS_OUT="$2"; shift 2 ;;
        --help|-h) sed -n '2,12p' "$0"; exit 0 ;;
        *) echo "Unknown arg: $1" >&2; exit 2 ;;
    esac
done

ARCH="${RID#osx-}"            # arm64 | x64
APP_NAME="excise"
BUNDLE="$OUT/${APP_NAME}.app"
PUBLISH_DIR="$ROOT/artifacts/macos-publish"
SYMBOLS_OUT="${SYMBOLS_OUT:-$OUT/symbols/${APP_NAME}-${VERSION}-macos-${ARCH}}"

rm -rf "$BUNDLE" "$PUBLISH_DIR"
mkdir -p "$OUT"

# #1322 — an AOT publish restores a different graph (PublishAot=true). Left in
# the ordinary in-tree obj/, that restore graph overwrites
# Excise.App/obj/project.assets.json (and every ProjectReference's obj/) and
# can break the NEXT normal Debug build. --artifacts-path buckets each project's
# intermediate output under its own subfolder of a throwaway mktemp
# directory, so this publish never touches any project's real obj/, and a
# fresh mktemp per invocation means concurrent AOT builds cannot collide
# either. Cleaned up on every exit path via the trap below.
AOT_ARTIFACTS_DIR=""
if [ "$AOT" = "1" ]; then
    AOT_ARTIFACTS_DIR="$(mktemp -d "${TMPDIR:-/tmp}/excise-aot-artifacts.XXXXXX")"
    trap 'rm -rf "$AOT_ARTIFACTS_DIR"' EXIT
fi

echo "▶ Publishing Excise.App ($RID, self-contained$([ "$AOT" = "1" ] && printf ', Native AOT'))"
PUBLISH_ARGS=(
    "$ROOT/Excise.Desktop/Excise.Desktop.csproj"
    -c Release -r "$RID" --self-contained true
    -p:PublishSingleFile=false
    # Stamp the assemblies with the same version the Info.plist gets. Without
    # this every build carried .NET's 1.0.0 default, so the About window and
    # `excise --version` disagreed with the bundle they shipped in.
    -p:Version="$VERSION"
    -o "$PUBLISH_DIR"
)
if [ "$PERF_SCENARIOS" = "1" ]; then
    PUBLISH_ARGS+=(-p:PerfScenarios=true)
fi
if [ "$AOT" = "1" ]; then
    PUBLISH_ARGS+=(
        -p:PublishAot=true
        -p:PublishReadyToRun=false
        --artifacts-path "$AOT_ARTIFACTS_DIR"
    )
fi
dotnet publish "${PUBLISH_ARGS[@]}"

if [ "$AOT" = "1" ]; then
    # #2103: the AOT payload has no deps.json, and the build output that has one is
    # in the temp artifacts directory removed on exit. Keep that one file so
    # release.yml can check the bundled runtime version against the pin
    # (scripts/check-bundled-runtime.py). Outside the bundle: it is not shipped.
    mkdir -p "$ROOT/artifacts/macos-build"
    cp "$AOT_ARTIFACTS_DIR/bin/Excise.Desktop/release_$RID/Excise.App.deps.json" "$ROOT/artifacts/macos-build/"

    echo "▶ Splitting AOT symbols into $SYMBOLS_OUT"
    rm -rf "$SYMBOLS_OUT"
    mkdir -p "$SYMBOLS_OUT"
    found_symbols=0
    while IFS= read -r symbol; do
        [ -e "$symbol" ] || continue
        found_symbols=1
        mv "$symbol" "$SYMBOLS_OUT/"
    done < <(find "$PUBLISH_DIR" -maxdepth 1 \( -name '*.dSYM' -o -name '*.pdb' \) -print)
    if [ "$found_symbols" = "0" ]; then
        echo "::warning::no AOT symbol files found to split"
    fi
fi

echo "▶ Assembling $BUNDLE"
mkdir -p "$BUNDLE/Contents/MacOS" "$BUNDLE/Contents/Resources"
cp -R "$PUBLISH_DIR/." "$BUNDLE/Contents/MacOS/"
chmod +x "$BUNDLE/Contents/MacOS/Excise.App" || true
# The notices (#2536) and the font are data, and codesign treats a folder under MacOS as nested code.
mv "$BUNDLE/Contents/MacOS/licenses" "$BUNDLE/Contents/Resources/licenses"
mv "$BUNDLE/Contents/MacOS/fonts" "$BUNDLE/Contents/Resources/fonts"
if [ "$AOT" = "1" ]; then
    dll_count="$(find "$BUNDLE/Contents/MacOS" -maxdepth 1 -name '*.dll' -print | wc -l | tr -d ' ')"
    echo "▶ Managed dll sidecars in AOT bundle: $dll_count (expect 0)"
    if [ "$dll_count" != "0" ]; then
        find "$BUNDLE/Contents/MacOS" -maxdepth 1 -name '*.dll' -print >&2
        echo "Native AOT package contains managed .dll sidecars" >&2
        exit 1
    fi
fi

# ── Icon (best-effort): SVG/PNG -> 1024 PNG -> .iconset/.icns ───────────────
# The macOS master is drawn on Apple's icon grid (an 824 px body inset in a
# 1024 canvas, with its own shadow), unlike the Windows/Linux master. Render it
# with rsvg-convert (librsvg) if present — the most reliable SVG rasterizer on
# macOS — else ImageMagick. If no SVG rasterizer is available, upscale the
# checked-in PNG fallback so local builds still produce a Dock icon.
ICON_SVG="$ROOT/Excise.App/Assets/icon-src/excise_logo_macos.svg"
ICON_PNG="$ROOT/Excise.App/Assets/excise_logo_256.png"
ICON_PLIST=""
MASTER_PNG="$PUBLISH_DIR/icon_1024.png"
rendered=0
if [[ -f "$ICON_SVG" ]]; then
    if command -v rsvg-convert >/dev/null 2>&1; then
        rsvg-convert -w 1024 -h 1024 "$ICON_SVG" -o "$MASTER_PNG" && rendered=1 || true
    fi
    if [[ "$rendered" == "0" ]]; then
        MAGICK="$(command -v magick || command -v convert || true)"
        if [[ -n "$MAGICK" ]]; then
            "$MAGICK" -background none -density 512 "$ICON_SVG" -resize 1024x1024 "$MASTER_PNG" && rendered=1 || true
        fi
    fi
fi
if [[ "$rendered" == "0" && -f "$ICON_PNG" ]]; then
    sips -z 1024 1024 "$ICON_PNG" --out "$MASTER_PNG" >/dev/null 2>&1 && rendered=1 || true
fi
if [[ "$rendered" == "1" && -f "$MASTER_PNG" ]]; then
    ICON_SET="$PUBLISH_DIR/excise.iconset"
    mkdir -p "$ICON_SET"
    sips -z 16 16     "$MASTER_PNG" --out "$ICON_SET/icon_16x16.png"      >/dev/null 2>&1 || true
    sips -z 32 32     "$MASTER_PNG" --out "$ICON_SET/icon_16x16@2x.png"   >/dev/null 2>&1 || true
    sips -z 32 32     "$MASTER_PNG" --out "$ICON_SET/icon_32x32.png"      >/dev/null 2>&1 || true
    sips -z 64 64     "$MASTER_PNG" --out "$ICON_SET/icon_32x32@2x.png"   >/dev/null 2>&1 || true
    sips -z 128 128   "$MASTER_PNG" --out "$ICON_SET/icon_128x128.png"    >/dev/null 2>&1 || true
    sips -z 256 256   "$MASTER_PNG" --out "$ICON_SET/icon_128x128@2x.png" >/dev/null 2>&1 || true
    sips -z 256 256   "$MASTER_PNG" --out "$ICON_SET/icon_256x256.png"    >/dev/null 2>&1 || true
    sips -z 512 512   "$MASTER_PNG" --out "$ICON_SET/icon_256x256@2x.png" >/dev/null 2>&1 || true
    sips -z 512 512   "$MASTER_PNG" --out "$ICON_SET/icon_512x512.png"    >/dev/null 2>&1 || true
    cp "$MASTER_PNG" "$ICON_SET/icon_512x512@2x.png" 2>/dev/null || true
    if iconutil -c icns "$ICON_SET" -o "$BUNDLE/Contents/Resources/excise.icns"; then
        ICON_PLIST=$'    <key>CFBundleIconFile</key>\n    <string>excise</string>'
    elif command -v tiff2icns >/dev/null 2>&1; then
        ICON_TIFF="$PUBLISH_DIR/excise-icon.tiff"
        if sips -z 1024 1024 -s format tiff "$MASTER_PNG" --out "$ICON_TIFF" >/dev/null 2>&1 \
            && tiff2icns "$ICON_TIFF" "$BUNDLE/Contents/Resources/excise.icns"; then
            ICON_PLIST=$'    <key>CFBundleIconFile</key>\n    <string>excise</string>'
        fi
    fi
else
    echo "::warning::no SVG rasterizer (rsvg-convert/ImageMagick) or PNG fallback — building .app without a custom icon"
fi

# ── Layered icon (macOS 26+): Icon Composer document -> Assets.car ──────────
# excise.icon holds the glyph as two glass layers on a gradient fill; macOS 26
# draws the glass and derives the dark, clear and tinted looks from it. actool
# (Xcode 26+) compiles it to Assets.car plus an excise.icns for older macOS,
# replacing the one above. Without Xcode the classic .icns stays.
ICON_DOC="$ROOT/Excise.App/Assets/icon-src/excise.icon"
if [[ -d "$ICON_DOC" ]] && xcrun --find actool >/dev/null 2>&1; then
    if xcrun actool "$ICON_DOC" --compile "$BUNDLE/Contents/Resources" \
            --platform macosx --minimum-deployment-target 11.0 --app-icon excise \
            --output-partial-info-plist "$PUBLISH_DIR/icon-partial.plist" \
            --output-format human-readable-text --errors >/dev/null \
        && [[ -f "$BUNDLE/Contents/Resources/Assets.car" ]]; then
        ICON_PLIST=$'    <key>CFBundleIconFile</key>\n    <string>excise</string>\n    <key>CFBundleIconName</key>\n    <string>excise</string>'
    else
        echo "::warning::actool could not compile excise.icon — keeping the classic .icns"
    fi
fi

echo "▶ Writing Info.plist"
cat > "$BUNDLE/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>
    <string>Excise</string>
    <key>CFBundleDisplayName</key>
    <string>Excise</string>
    <key>CFBundleIdentifier</key>
    <string>cl.skpt.excise</string>
    <key>CFBundleVersion</key>
    <string>${VERSION}</string>
    <key>CFBundleShortVersionString</key>
    <string>${VERSION}</string>
    <key>CFBundleDevelopmentRegion</key>
    <string>en</string>
    <key>CFBundleLocalizations</key>
    <array>
        <string>en</string>
        <string>fr</string>
        <string>de</string>
        <string>es</string>
        <string>it</string>
        <string>pt</string>
    </array>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleExecutable</key>
    <string>Excise.App</string>
${ICON_PLIST}
    <key>LSMinimumSystemVersion</key>
    <string>11.0</string>
    <!-- libmalloc reads this at process start (not settable from inside the app). Measured on the NativeAOT
         build, scan-scroll-close: footprint 45 s after closing a scanned PDF 427 MB without it, 135 MB with it
         (ReadyToRun 235 MB); altona-scroll final 251 -> 215 MB, irs-zoom final 406 -> 239 MB; CPU and
         scroll/zoom wall time unchanged. Without it libmalloc keeps freed Skia pixel buffers dirty in idle
         "empty" regions because an idle NativeAOT process makes no further malloc calls to trigger eviction. -->
    <key>LSEnvironment</key>
    <dict>
        <key>MallocSpaceEfficient</key>
        <string>1</string>
    </dict>
    <key>NSHighResolutionCapable</key>
    <true/>
    <key>LSApplicationCategoryType</key>
    <string>public.app-category.productivity</string>
    <key>CFBundleDocumentTypes</key>
    <array>
        <dict>
            <key>CFBundleTypeName</key>
            <string>PDF document</string>
            <key>CFBundleTypeRole</key>
            <string>Editor</string>
            <key>LSHandlerRank</key>
            <string>Alternate</string>
            <key>LSItemContentTypes</key>
            <array>
                <string>com.adobe.pdf</string>
            </array>
        </dict>
        <dict>
            <key>CFBundleTypeName</key>
            <string>Signed document</string>
            <key>CFBundleTypeRole</key>
            <string>Viewer</string>
            <key>LSHandlerRank</key>
            <string>Alternate</string>
            <key>CFBundleTypeExtensions</key>
            <array>
                <string>p7m</string>
            </array>
        </dict>
        <dict>
            <key>CFBundleTypeName</key>
            <string>DjVu document</string>
            <key>CFBundleTypeRole</key>
            <string>Viewer</string>
            <key>LSHandlerRank</key>
            <string>Alternate</string>
            <key>CFBundleTypeExtensions</key>
            <array>
                <string>djvu</string>
                <string>djv</string>
            </array>
        </dict>
        <dict>
            <key>CFBundleTypeName</key>
            <string>XPS document</string>
            <key>CFBundleTypeRole</key>
            <string>Viewer</string>
            <key>LSHandlerRank</key>
            <string>Alternate</string>
            <key>CFBundleTypeExtensions</key>
            <array>
                <string>xps</string>
                <string>oxps</string>
            </array>
        </dict>
        <dict>
            <key>CFBundleTypeName</key>
            <string>PDF form data or comments</string>
            <key>CFBundleTypeRole</key>
            <string>Viewer</string>
            <key>LSHandlerRank</key>
            <string>Alternate</string>
            <key>CFBundleTypeExtensions</key>
            <array>
                <string>fdf</string>
                <string>xfdf</string>
            </array>
        </dict>
    </array>
</dict>
</plist>
PLIST

echo "▶ Ad-hoc signing bundle for stable app identity (#635)"
# Ad-hoc signing (--sign -) costs nothing, needs no Apple Developer account,
# and is not about Gatekeeper — the bundle is still unsigned-for-distribution
# and still gets quarantined on download (see the header comment above).
# What it buys: a stable code identity so macOS treats every local rebuild
# of excise.app as the *same* app. Without it, each rebuild is a fresh
# identity, so TCC grants (Files & Folders, Full Disk Access, Automation)
# and Keychain ACLs get re-prompted or silently dropped on every rebuild —
# a constant papercut for an app you build and run daily. --deep signs the
# self-contained publish output's bundled native libraries (SkiaSharp,
# HarfBuzz, etc.) too, not just the outer bundle. Must run after every file
# is in place (Info.plist, icon, executable) — codesign seals the bundle's
# contents, so signing before assembly is finished would invalidate it.
if command -v codesign >/dev/null 2>&1; then
    codesign --force --deep --sign - "$BUNDLE"
else
    echo "::warning::codesign not found; excise.app will not have a stable identity across rebuilds (#635)"
fi

# PORTABILITY GATE (#1389/#1390) — a "distributable" that only runs on THIS machine is
# the failure this closes, and it shipped silently. Built with Homebrew's dotnet formula,
# the bundle's own libSystem.IO.Compression.Native.dylib genuinely depended on
# /opt/homebrew/opt/brotli/lib/libbrotli{dec,enc}.1.dylib (brotli is a real PDF 2.0 stream
# filter excise decodes, so that shim is load-bearing, not dead weight). It launched fine
# here because Homebrew brotli was installed, and would have failed on any other Mac. The
# official Microsoft SDK statically links brotli and zlib-ng into that shim; a nonportable
# SDK does not. Nothing checked, for a day.
#
# Exclude a library's OWN install name (LC_ID_DYLIB) rather than trying to skip lines by
# position. A fat binary prints one header AND one self-id line PER ARCHITECTURE, so a
# positional skip drops only the first and reports the second as a dependency — that
# false-positived on libAvaloniaNative.dylib, whose install name is
# /usr/local/lib/libAvalonia.Native.OSX.dylib. `otool -D` states the install names outright.
echo "▶ Verifying the bundle has no dependencies outside the system"
EXTERNAL=""
while IFS= read -r lib; do
    # `|| true` is load-bearing. Managed .dll files are u+x in the publish
    # output, so this loop runs otool on them, and otool answers a non-Mach-O
    # file with "<path>: is not an object file". With an ABSOLUTE --output that
    # line starts with "/" and grep matches it by accident; with a RELATIVE one
    # grep matches nothing, exits 1, and pipefail ends the build with no message
    # (#1497's harness hit this). A file with no install name is not an error.
    selfids="$(otool -D "$lib" 2>/dev/null | sed -e 's/^[[:space:]]*//' -e 's/[[:space:]]*$//' \
        | grep -E '^/' | sort -u || true)"
    deps="$(otool -L "$lib" 2>/dev/null \
        | grep -E '^[[:space:]]+/' \
        | awk '{print $1}' \
        | sort -u \
        | grep -vE '^(/usr/lib/|/System/|@rpath|@executable_path|@loader_path)' || true)"
    for d in $deps; do
        echo "$selfids" | grep -qx "$d" && continue
        EXTERNAL="$EXTERNAL
      $(basename "$lib") -> $d"
    done
done < <(find "$BUNDLE/Contents/MacOS" -type f \( -name '*.dylib' -o -perm -u+x \) 2>/dev/null)

if [ -n "$EXTERNAL" ]; then
    echo "::error::excise.app depends on libraries outside /usr/lib and /System — it will NOT run on another Mac:$EXTERNAL" >&2
    echo "    Most likely cause: a nonportable .NET SDK (Homebrew's 'dotnet' formula). Use the" >&2
    echo "    official Microsoft SDK; see the global.json pin and CLAUDE.md 'Build Failures'." >&2
    exit 1
fi
echo "  ✔ self-contained: nothing outside /usr/lib and Apple frameworks"

ZIP="${APP_NAME}-${VERSION}-macos-${ARCH}.zip"
echo "▶ Zipping $OUT/$ZIP"
rm -f "$OUT/$ZIP"
# ditto preserves bundle structure + resource forks; keepParent zips excise.app/.
( cd "$OUT" && /usr/bin/ditto -c -k --sequesterRsrc --keepParent "${APP_NAME}.app" "$ZIP" )
( cd "$OUT" && shasum -a 256 "$ZIP" > "$ZIP.sha256" )

echo "✔ Built $OUT/$ZIP"
if [ "$AOT" = "1" ]; then
    echo "✔ Symbols: $SYMBOLS_OUT"
fi
