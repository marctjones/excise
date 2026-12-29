#!/usr/bin/env python3
"""Files of other programs for the test bench that opens every file type (tests/file-types/README.md).

XPS files that Windows and Microsoft Office wrote and signed .p7m files come from the source archive of Apache
Tika 3.2.3 (Apache-2.0), of which only those files are fetched. DjVu books and letters come from DjVuLibre
3.5.28 (GPL-2.0-or-later). TIFFs with JPEG inside, one from a Kofax program, come from Pillow 10.2.0 (HPND). Each file is pinned by SHA-256. Output: test-pdfs/file-types/ (gitignored).
"""
import hashlib, io, sys, tarfile, urllib.request, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEST = ROOT / "test-pdfs/file-types"
TIKA = "https://archive.apache.org/dist/tika/3.2.3/tika-3.2.3-src.zip"
DJVU = "https://downloads.sourceforge.net/project/djvu/DjVuLibre/3.5.28/djvulibre-3.5.28.tar.gz"
PILLOW = "https://files.pythonhosted.org/packages/f8/3e/32cbd0129a28686621434cbf17bb64bf1458bfb838f1f668262fefce145c/pillow-10.2.0.tar.gz"
FILES = {
    "xps/testXPSWithDataDescriptor.xps": "d885c51b09f46749c8dbd7d231f2fa9404a4c311a0d8c0352add54562d6c6389",
    "xps/testPPT.xps": "b2813d3f6494617c2885feb3e9e739d71fe2bc36f98f766a17ec0bcc3ee37b92",
    "xps/testXLSX.xps": "753adec1e32f6751dc0c8655c3497e8f48cf92f3da47bbb59d8e23825e22c552",
    "xps/test_text.xps": "ea231016f0626c79321f83aca107d31093e60ff969a1194e4dc1d057e3493925",
    "xps/testXPS_various.xps": "012724092977a0f3882d9c899ad564c96db6ee684fd03fc997d5183357365fa1",
    "signed/testPKCS17Sig.xml.p7m": "69bb268a09c0373528795ade8773010324e46b69b349aae01aa4c2156dcd3b72",
    "signed/testPKCS17Sig-v2.xml.p7m": "43070bb161a4863fecc6b5ed325a6a0c9c84c78d8bced0d92a86656f7d184251",
    "signed/testPKCS17Sig-v3.xml.p7m": "f4884fc25eee107113df33d75722ba61e9d3ad0c9bf7a87869a886b35b39ead0",
    "signed/testPKCS17Sig-v4.xml.p7m": "d8269b527ecf9fcdf01bf4bcc4dc230008e1efdc8f1040cc48a0b20f7be9c6de",
    "djvu/djvu3spec.djvu": "a061db04d2c315816820650be1eab383cc33d32a3793e52a3a59c4586c6196f2",
    "djvu/djvulibre-book-ru.djvu": "fe8fc08028310107e14dacdefb69f000acb74a3b269465fe0fa7636af0951204",
    "djvu/djvulibre-book-en.djvu": "64dfdc4e7dc75f0b1be50e25b21a1c725136fc144a5beb9003ea74b8c1495933",
    "djvu/lizard2002.djvu": "ec39e6a3017eda55ea5b55712b1c12f982178e82cdd22ef95bb304acb2fc438a",
    "djvu/lizard2003-navm.djvu": "aec189aa8a165580a87725f291e0da5ba9a16e25295b4e1e4aea162115d2d084",
    "tiff/old-style-jpeg-compression-no-samplesperpixel.tif": "1e220caf5759dbb8384510d01322023b63bd98962ca224b30eba67ab1b2dc123",
    "tiff/old-style-jpeg-compression.tif": "058d757030255eb21d4c42bf3ee7b79cb5527f25307cd6c140c0d799c65a817b",
    "tiff/tiff_strip_cmyk_jpeg.tif": "a5fd8b842c1b6b4811fae7a67b96e62ba72dba269e837754540ba8aa7a33a3c3",
    "tiff/tiff_tiled_cmyk_jpeg.tif": "07d4fa00a0db0fd7a8dc5fc17fd97e3055e308f7f1c4683a3d4652410dd85de2",
}


class Remote(io.RawIOBase):
    """A file on a web server, read in pieces: the archive is 150 MB and the files in it less than 2."""

    def __init__(self, url):
        self.url, self.at = url, 0
        with urllib.request.urlopen(urllib.request.Request(url, method="HEAD"), timeout=60) as reply:
            self.size = int(reply.headers["Content-Length"])

    def seekable(self):
        return True

    def readable(self):
        return True

    def tell(self):
        return self.at

    def seek(self, offset, whence=0):
        self.at = offset + (0, self.at, self.size)[whence]
        return self.at

    def readinto(self, buffer):
        end = min(self.at + len(buffer), self.size)
        if end <= self.at:
            return 0
        request = urllib.request.Request(self.url, headers={"Range": f"bytes={self.at}-{end - 1}"})
        with urllib.request.urlopen(request, timeout=60) as reply:
            if reply.status != 206:
                raise OSError("the server doesn't send parts of a file")
            data = reply.read()
        buffer[: len(data)] = data
        self.at += len(data)
        return len(data)


def tika(names):
    with zipfile.ZipFile(io.BufferedReader(Remote(TIKA), 1 << 18)) as archive:
        inside = {Path(entry).name: entry for entry in archive.namelist() if "/test-documents/" in entry}
        for name in names:
            yield name, archive.read(inside[Path(name).name])


def tarball(url, folder, names):
    with urllib.request.urlopen(url, timeout=120) as reply:
        data = reply.read()
    with tarfile.open(fileobj=io.BytesIO(data)) as archive:
        inside = {Path(entry).name: entry for entry in archive.getnames() if folder in entry}
        for name in names:
            yield name, archive.extractfile(inside[Path(name).name]).read()


def djvu(names):
    return tarball(DJVU, "/doc/", names)


def pillow(names):
    return tarball(PILLOW, "/Tests/images/", names)


def missing(folders):
    for name, digest in FILES.items():
        path = DEST / name
        if name.startswith(folders) and not (path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == digest):
            yield name


failed = 0
for fetch, folders in ((tika, ("xps/", "signed/")), (djvu, ("djvu/",)), (pillow, ("tiff/",))):
    names = list(missing(folders))
    if not names:
        continue
    try:
        for name, data in fetch(names):
            if hashlib.sha256(data).hexdigest() != FILES[name]:
                print(f"CHECKSUM MISMATCH for {name}", file=sys.stderr)
                failed += 1
                continue
            (DEST / name).parent.mkdir(parents=True, exist_ok=True)
            (DEST / name).write_bytes(data)
            print(f"fetched {name}")
    except (OSError, KeyError, zipfile.BadZipFile, tarfile.TarError) as error:
        print(f"DOWNLOAD FAILED: {error}", file=sys.stderr)
        failed += 1
sys.exit(1 if failed else 0)
