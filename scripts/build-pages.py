#!/usr/bin/env python3
"""Build excise-pages, the program that draws pages for other programs, and its package (#2783).

    scripts/build-pages.py [--version V] [--rid RID] [--output DIR]

Writes excise-pages-V-SYSTEM.tar.gz (Linux) or .zip (macOS, Windows), and a .sha256 beside it. The archive
holds one folder: the program, its two native libraries and licenses/. Native AOT needs the system it builds
for, so run it there. The version defaults to the one in Directory.Build.props.
"""
import argparse
import hashlib
import platform
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SYSTEMS = {"linux-x64": "linux-x64", "linux-arm64": "linux-arm64", "osx-arm64": "macos-arm64", "win-x64": "win-x64"}
NOT_SHIPPED = (".dbg", ".pdb", ".dSYM", ".xml")


def this_rid():
    system = {"Linux": "linux", "Darwin": "osx", "Windows": "win"}[platform.system()]
    return f"{system}-{'arm64' if platform.machine().lower() in ('arm64', 'aarch64') else 'x64'}"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--version")
    parser.add_argument("--rid", choices=SYSTEMS, default=this_rid())
    parser.add_argument("--output", type=Path, default=ROOT / "dist")
    options = parser.parse_args()
    version = options.version or re.search(r"<VersionPrefix>(.+?)</VersionPrefix>", (ROOT / "Directory.Build.props").read_text(encoding="utf-8"))[1]
    options.output.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory() as temporary:
        published, folder = Path(temporary) / "published", Path(temporary) / "excise-pages"
        # Its own artifacts path: the restore for Native AOT would replace the one an ordinary build uses (#1322).
        subprocess.run(["dotnet", "publish", str(ROOT / "Excise.Pages"), "-c", "Release", "-r", options.rid, "--self-contained", "true",
                        "-p:PublishAot=true", f"-p:Version={version}", "--artifacts-path", str(Path(temporary) / "artifacts"),
                        "-o", str(published)], check=True)
        folder.mkdir()
        for file in published.iterdir():
            if file.suffix not in NOT_SHIPPED:
                shutil.copyfile(file, folder / file.name)
        program, suffix = ("excise-pages.exe", ".dll") if options.rid.startswith("win") else ("excise-pages", ".dylib" if options.rid.startswith("osx") else ".so")
        expected = {program, "libSkiaSharp" + suffix, "libHarfBuzzSharp" + suffix}
        if (found := {file.name for file in folder.iterdir()}) != expected:
            sys.exit(f"FAIL: expected {sorted(expected)} and found {sorted(found)}")
        (folder / program).chmod(0o755)
        subprocess.run([sys.executable, str(ROOT / "scripts/update-licenses.py"), "--app", "Excise.Pages", "--to", str(folder / "licenses")], check=True)

        name = f"excise-pages-{version}-{SYSTEMS[options.rid]}"
        if options.rid.startswith("linux"):
            archive = options.output / f"{name}.tar.gz"
            with tarfile.open(archive, "w:gz") as tar:
                tar.add(folder, folder.name, filter=as_root)
        else:
            archive = options.output / f"{name}.zip"
            with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as package:
                for file in sorted(folder.rglob("*")):
                    package.write(file, file.relative_to(folder.parent))

        checksum = hashlib.sha256(archive.read_bytes()).hexdigest()
        archive.with_name(archive.name + ".sha256").write_bytes(f"{checksum}  {archive.name}\n".encode("ascii"))
        size = sum(file.stat().st_size for file in folder.rglob("*") if file.is_file())
        print(f"{archive}: {archive.stat().st_size} bytes, {size} unpacked, sha256 {checksum}")


def as_root(entry):
    entry.uid = entry.gid = 0
    entry.uname = entry.gname = "root"
    return entry


if __name__ == "__main__":
    main()
