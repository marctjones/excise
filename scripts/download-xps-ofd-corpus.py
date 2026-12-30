#!/usr/bin/env python3
"""Real XPS and OFD files from public test collections, to try the readers in Excise.Formats by hand.

Each collection is a Git repository, pinned by commit, of which only the listed files are fetched. Output:
test-pdfs/xps-ofd/ (gitignored). Many of the OFD files are invoices and contracts with people's data, so none of
them may be added to the repository. `ofdrw-viewer/ofd_pdf_match` holds a PDF beside most files, made by that reader.
"""
import shutil, subprocess, sys, tempfile
from pathlib import Path

DEST = Path(__file__).resolve().parent.parent / "test-pdfs/xps-ofd"
COLLECTIONS = [
    # Folder, repository, commit, which files.
    ("ofd/ofdrw-viewer", "ofdrw/ofdrw-viewer", "f4be05cf0f35aa81e8b6aa3b3f6d9f7d8be9de71", ["*.ofd", "/ofd_pdf_match/*.pdf"]),
    ("ofd/ofdrw", "ofdrw/ofdrw", "86406a2eb64c86034e6526382ec1a795a30a4032", ["*.ofd"]),
    # Written by Suwell's and WPS's programs, among others.
    ("ofd/sofd", "emfox/sOFD", "c11e26729e1ebae0f99a965cb5a0db00403cb5f4", ["/compliance/fixtures/*.ofd"]),
    ("ofd/ofd.js", "dancci/ofd.js", "c426b690dfca3d602f105476639f794479fed1b3", ["*.ofd"]),
    ("ofd/hbh-ofd", "hbh112233abc/ofd", "5e6ea5a3ba652612c4643acf1f0ce4c22425755b", ["*.ofd"]),
    ("ofd/ofd-reader", "xycwr92xiao/OFD-Reader", "44ff6102ebf47006b0ffeacea271dd85b450ec26", ["*.ofd"]),
    ("ofd/ofdjs", "isee15/ofdjs", "09163ca5e362dfef0194b8a4c34d149c30740f49", ["*.ofd"]),
    ("ofd/webofd", "zsc347/webofd", "1f061fed041eae1e782ce896c1cfe0f96f72643f", ["*.ofd"]),
    ("ofd/ofdrw-net", "icysky/ofdrw-net", "90436f517f2e64ef02fd4880cea0e46d0229db67", ["*.ofd"]),
    ("xps/windows-samples", "microsoft/Windows-classic-samples", "434f6002bdf9cf9829406c3ff2b33387982d6168", ["*.xps"]),
    ("xps/wpf-samples", "microsoft/WPF-Samples", "0cf356469b29e246ba5d16589ed5ec3e59c88b45", ["*.xps"]),
    ("xps/wpf-test", "dotnet/wpf-test", "32f83ced8f6b3c4e60f0666127f87db2f88baa56", ["*.xps"]),
]


def fetch(folder, repository, commit, patterns):
    with tempfile.TemporaryDirectory(prefix="excise-corpus-") as work:
        def git(*arguments):
            subprocess.run(["git", "-C", work, *arguments], check=True, stdout=subprocess.DEVNULL)

        git("init", "-q")
        git("remote", "add", "origin", f"https://github.com/{repository}")
        git("config", "remote.origin.promisor", "true")
        git("config", "remote.origin.partialclonefilter", "blob:none")
        git("fetch", "-q", "--depth", "1", "--filter=blob:none", "origin", commit)
        git("sparse-checkout", "set", "--no-cone", *patterns)
        git("checkout", "-q", commit)
        files = [f for f in Path(work).rglob("*") if f.suffix.lower() in (".xps", ".ofd", ".pdf")
                 and f.is_file() and not f.is_symlink()]
        for file in files:
            target = DEST / folder / file.relative_to(work)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(file, target)
        return len(files)


failed = 0
for collection in COLLECTIONS:
    done = DEST / collection[0] / ".commit"
    if done.is_file() and done.read_text() == collection[2]:
        continue
    try:
        count = fetch(*collection)
        done.write_text(collection[2])
        print(f"fetched {count} files from {collection[1]}")
    except (OSError, subprocess.CalledProcessError) as error:
        print(f"DOWNLOAD FAILED: {collection[1]}: {error}", file=sys.stderr)
        failed += 1
sys.exit(1 if failed else 0)
