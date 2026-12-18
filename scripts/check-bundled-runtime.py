#!/usr/bin/env python3
"""Fail when a publish bundled a .NET runtime older than the pin (#2103).

Directory.Build.props pins RuntimeFrameworkVersion for self-contained and Native AOT
publishes to the release that fixes the newest runtime advisory. A pin can be lost:
a project or script that sets its own RuntimeFrameworkVersion, or a condition that
stops matching. The publish then bundles the SDK's older default runtime without any
error. Generic scanners do not catch it either: they do not match the deps.json name
`runtimepack.Microsoft.NETCore.App.Runtime.<rid>/<version>` to the NuGet package.

The runtime pack named in the build's deps.json is the one restored with the same
pin as the Native AOT packs (ILCompiler and the NativeAOT runtime pack). An AOT
payload carries no deps.json of its own, so the release jobs pass the build output's.

Usage: check-bundled-runtime.py DEPS_JSON [DEPS_JSON ...]
Exit 0 when every file names a runtime pack at or above the pin; 1 otherwise,
including when a file, the runtime pack entry or the pin cannot be found or read.
Offline: reads only local files.
"""
import json
import re
import sys
from pathlib import Path

PROPS = Path(__file__).resolve().parent.parent / "Directory.Build.props"
PREFIX = "runtimepack.Microsoft.NETCore.App.Runtime."


def parse_version(text):
    if not re.fullmatch(r"\d+\.\d+\.\d+", text):
        raise ValueError(f"not a MAJOR.MINOR.PATCH release version: {text!r}")
    return tuple(int(part) for part in text.split("."))


def read_pin():
    pins = set(re.findall(r"<RuntimeFrameworkVersion\b[^>]*>\s*([^<\s]+)\s*</RuntimeFrameworkVersion>",
                          PROPS.read_text(encoding="utf-8")))
    if len(pins) != 1:
        raise ValueError(f"expected one RuntimeFrameworkVersion in {PROPS}, found {sorted(pins) or 'none'}")
    pin = pins.pop()
    return pin, parse_version(pin)


def runtime_packs(deps_path):
    libraries = json.loads(Path(deps_path).read_text(encoding="utf-8")).get("libraries", {})
    packs = [key for key in libraries if key.startswith(PREFIX)]
    if not packs:
        raise ValueError(f"{deps_path}: no {PREFIX}<rid>/<version> entry (not a self-contained build?)")
    return [(key, key.rsplit("/", 1)[1]) for key in packs]


def main(argv):
    if not argv:
        print(__doc__.strip().splitlines()[0], file=sys.stderr)
        print("usage: check-bundled-runtime.py DEPS_JSON [DEPS_JSON ...]", file=sys.stderr)
        return 1
    try:
        pin_text, pin = read_pin()
    except (OSError, ValueError) as err:
        print(f"FAIL: {err}", file=sys.stderr)
        return 1
    failed = False
    for deps_path in argv:
        try:
            packs = runtime_packs(deps_path)
            for key, version in packs:
                if parse_version(version) < pin:
                    print(f"FAIL: {deps_path}: bundles {key}, older than the pin {pin_text} in Directory.Build.props")
                    failed = True
                else:
                    print(f"ok:   {deps_path}: {key} (pin {pin_text})")
        except (OSError, ValueError) as err:
            print(f"FAIL: {err}")
            failed = True
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
