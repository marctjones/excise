#!/usr/bin/env python3
"""Real XPS and OFD files from public test collections, to try the readers in Excise.Formats by hand.

Each collection is a Git repository, pinned by commit, of which only the listed files are fetched. The rest are
policy documents that the Chinese government publishes as OFD and PDF. Output: test-pdfs/xps-ofd/ (gitignored).
Many of the OFD files are invoices and contracts with people's data, so none of them may be added to the repository.
`ofdrw-viewer/ofd_pdf_match` holds a PDF beside most files, made by that reader.
"""
import shutil, subprocess, sys, tempfile, urllib.request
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
    # One file for each feature, some made from PDFs that are there too. Left out: very large files.
    ("ofd/ofd-fixtures", "zc310/ofd-fixtures", "825f81dd2d1a4a79402019d58274c3dae416d8c7",
     ["/testdata/**/*.ofd", "/testdata/libofd/*.pdf", "/testdata/standards/*.pdf", "/testdata/pdfcpu/*.pdf", "/testdata/suwell/*.pdf",
      "!*0000-pages.ofd", "!*Environmental*", "!*ESG*"]),
    ("ofd/ofd-samples", "Edgar-311/ofd-samples", "f83c9d1d6011782a86b157fb1217dd7572b5994e", ["*.ofd"]),
    # Files of a conformance test, with other zip layouts and part names.
    ("ofd/rofd", "GXDE-OS/rofd", "67ffedbef9ae2b71d9f9127cfdc7a1f605951f27", ["*.ofd"]),
    ("ofd/easyofd-rust", "easy-4-rust/easyofd-rust", "95a06218939d2376d81fd659fc30df8d21869ca1", ["*.ofd"]),
    # Seals by Founder and Suwell, and one of a tax office, whose picture is labelled wrongly.
    ("ofd/ofdbox-folio", "ofdbox/ofdbox-folio", "87cec3756518af49aa896f3fc6341d581807db16", ["*.ofd"]),
    ("ofd/rs_ofd", "geniusnut/rs_ofd", "8f281bb5098130c91cd31cd44b91b9845b58df07", ["*.ofd"]),
    ("ofd/ofdbox", "jiayao-zhang/ofdbox", "c9f441d3184e84a462e5bc6f9522d06ade3bcf32", ["*.ofd"]),
    ("ofd/ofdbox-viewer", "jiayao-zhang/ofdbox-viewer", "682874c2f85dd41f39f42b59b1d7693107487573", ["*.ofd"]),
    ("ofd/ofdparser", "wangyi160/ofdparser", "7607b9edc3b09849c7ab1b7c4fce1eccb18c90b3", ["*.ofd"]),
    ("ofd/pdf_invoice_parser", "jiangnanboy/pdf_invoice_parser", "e3056e3b9a231a252331a4f32906a56bc1834982", ["*.ofd"]),
    ("ofd/ofd-core", "LaoJia803/ofd-core", "96b6f7191b824ce29a800f30a6b63cdeef5b42a4", ["*.ofd"]),
    ("ofd/doc2hub", "doc2hub/reader", "f6fd6bace7098f8d6dea33343828cf7b341de30a", ["*.ofd"]),
    ("ofd/imageConversion", "Gary-zy/imageConversion", "e177b47abe1256b7a853031d78fc937882dffde2", ["*.ofd"]),
    ("xps/windows-samples", "microsoft/Windows-classic-samples", "434f6002bdf9cf9829406c3ff2b33387982d6168", ["*.xps"]),
    ("xps/wpf-samples", "microsoft/WPF-Samples", "0cf356469b29e246ba5d16589ed5ec3e59c88b45", ["*.xps"]),
    ("xps/wpf-test", "dotnet/wpf-test", "32f83ced8f6b3c4e60f0666127f87db2f88baa56", ["*.xps"]),
]

# Month, OFD file and the PDF of the same document, where there is one.
GOVERNMENT = "https://www.gov.cn/zhengce/zhengceku/"
GOVERNMENT_FILES = """
    202601/P020260114298327379060 P020260114298327193928
    202604/P020260408392001249417 P020260408392000423833
    202604/P020260408392002233389 P020260408392000742469
    202512/P020251226805791987436 P020251226805791741951
    202306/P020230613387957392610 P020230613387957242656
    202612/P020261229718826404433 P020261229718826213487
    202403/P020240323408394371128 P020240323408394026182
    202403/P020240323408394445697 P020240323408394131011
    202403/P020240323408394505803 P020240323408394205081
    202403/P020240323408394556188 P020240323408394276594
    202504/P020250424380902340702 P020250424380902075818
    202502/P020250228627367836512 P020250228627367674387
    202509/P020250927585611875458
    202503/P020250331547359453568 P020250331547359142696
    202503/P020250331547359561227 P020250331547359292970
    202511/P020251119519776856279 P020251119519776203110
    202502/P020250207335944670932
    202512/P020251217800973394482 P020251217800969518690
    202407/P020240725631501501736 P020240725631501347093
    202406/P020240608361881018773 P020240608361880883927
    202406/P020240608365280884025 P020240608365280737889
    202408/P020240821768931709937 P020240821768931546127
    202601/P020260124507036751558 P020260124507036633396
    202601/P020260124730798059361 P020260124730797935494
    202601/P020260124735986609573 P020260124735986240967
"""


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


def fetch_government_file(month, name):
    target = DEST / "ofd/gov.cn" / name
    if target.is_file():
        return 0
    with urllib.request.urlopen(f"{GOVERNMENT}{month}/{name}", timeout=60) as response:
        data = response.read()
    if not data.startswith((b"PK", b"%PDF")):
        raise OSError("not the file")
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_bytes(data)
    return 1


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
count = 0
for month, _, names in (line.strip().partition("/") for line in GOVERNMENT_FILES.strip().splitlines()):
    for name in (name + suffix for name, suffix in zip(names.split(), (".ofd", ".pdf"))):
        try:
            count += fetch_government_file(month, name)
        except OSError as error:
            print(f"DOWNLOAD FAILED: {GOVERNMENT}{month}/{name}: {error}", file=sys.stderr)
            failed += 1
if count:
    print(f"fetched {count} files from www.gov.cn")
sys.exit(1 if failed else 0)
