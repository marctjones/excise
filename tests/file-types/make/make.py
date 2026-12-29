#!/usr/bin/env python3
"""Makes the synthetic files in ../files. None is made with Excise, so a fault in Excise's own writers
can't hide one in its readers. Run by hand, and only to add or change a file; see ../README.md.

Needs Pillow, Ghostscript, qpdf, mutool, pdftocairo, DjVuLibre, libtiff's and libjpeg-turbo's tools, OpenSSL,
LibreOffice, Chromium, Maven and Java, and the Liberation Sans font.
"""
import io, os, shutil, struct, subprocess, sys, tempfile, zipfile
from pathlib import Path
from PIL import Image, ImageOps

HERE = Path(__file__).resolve().parent
OUT = HERE.parent / "files"
FONT = "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf"
CHROME = os.environ.get("CHROME", "/opt/pw-browsers/chromium")
W, H = 120, 80
RED, GREEN, BLUE, YELLOW = (220, 40, 40), (40, 160, 60), (40, 70, 200), (240, 210, 40)
TEXT, SECOND = "Excise sample document", "The second page"
tmp = Path(tempfile.mkdtemp(prefix="file-types-"))


def run(*command, **more):
    subprocess.run([str(c) for c in command], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, **more)


def out(name):
    path = OUT / name
    path.parent.mkdir(parents=True, exist_ok=True)
    return path


def quarters(colors=(RED, GREEN, BLUE, YELLOW), mode="RGB", size=(W, H)):
    """Four quarters: top left, top right, bottom left, bottom right."""
    w, h = size
    image = Image.new(mode, size)
    for i, color in enumerate(colors):
        x, y = (i % 2) * w // 2, (i // 2) * h // 2
        image.paste(color, (x, y, x + w // 2, y + h // 2))
    return image


COLOR = quarters()
GRAY = quarters((0, 90, 170, 255), "L")
BILEVEL = quarters((0, 255, 255, 0), "L").convert("1")


def gray_tiff(path, bits):
    """The gray quarters with 2, 4 or 8 bits a dot. Pillow writes no 2 or 4."""
    full = (1 << bits) - 1
    top, bottom = (0, full // 3), (full * 2 // 3, full)

    def row(pair):
        dots = "".join(f"{value:0{bits}b}" * (W // 2) for value in pair)
        return int(dots, 2).to_bytes(len(dots) // 8, "big")
    data = row(top) * (H // 2) + row(bottom) * (H // 2)
    tags = [(256, W), (257, H), (258, bits), (259, 1), (262, 1), (273, 8), (277, 1), (278, H), (279, len(data))]
    entries = b"".join(struct.pack("<HHII", tag, 4, 1, value) for tag, value in tags)
    path.write_bytes(b"II*\0" + struct.pack("<I", 8 + len(data)) + data + struct.pack("<H", len(tags)) + entries + bytes(4))


def segments(jpeg):
    """A baseline JPEG's segments as (marker, payload), and its compressed data."""
    at, found = 2, []
    while True:
        marker, length = jpeg[at + 1], struct.unpack(">H", jpeg[at + 2:at + 4])[0]
        found.append((marker, jpeg[at + 4:at + 2 + length]))
        at += 2 + length
        if marker == 0xDA:
            return found, jpeg[at:-2]


def old_jpeg_tiff(path, kind):
    """The color quarters as old-style JPEG (compression 6), which no current program writes. The kinds:
    stream (a whole JPEG that the tags point to), headers (its headers, and strips of bare data),
    tables (only the tables, with bare strips), levels (the same with the levels of video), tiles (the same with tiles), broken (tables that don't exist)."""
    across, down = (64, 48) if kind == "tiles" else (W, H if kind == "stream" else 32)
    options = dict(format="JPEG", quality=92, subsampling=2)

    def jpeg(image):
        data = io.BytesIO()
        image.save(data, **options)
        return data.getvalue()
    picture = COLOR
    if kind == "levels":
        luma, *chroma = COLOR.convert("YCbCr").split()
        picture = Image.merge("YCbCr", [luma.point(lambda v: 16 + v * 219 / 255), *(c.point(lambda v: 128 + (v - 128) * 112 / 127) for c in chroma)])
    pieces = []
    for top in range(0, H, down):
        for left in range(0, W, across):
            bottom = top + down if kind == "tiles" else min(top + down, H)
            pieces.append(jpeg(picture.crop((left, top, left + across, bottom)) if kind != "tiles" else
                               ImageOps.expand(COLOR.crop((left, top, min(left + across, W), min(bottom, H))),
                                               (0, 0, max(0, left + across - W), max(0, bottom - H)))))
    data = bytearray(b"II*\0" + bytes(4))

    def put(value):
        at = len(data)
        data.extend(value)
        return at
    head, _ = segments(pieces[0])
    tags = [(256, 3, [W]), (257, 3, [H]), (258, 3, [8, 8, 8]), (259, 3, [6]), (262, 3, [6]), (277, 3, [3]), (284, 3, [1]), (512, 3, [1]), (530, 3, [2, 2])]
    if kind == "levels":
        tags.append((532, 4, [16, 235, 128, 240, 128, 240]))
    if kind == "stream":
        at, stored = put(pieces[0]), [pieces[0]]
        tags += [(513, 4, [at]), (514, 4, [len(pieces[0])])]
        offsets = [at]
    else:
        stored = [segments(piece)[1] for piece in pieces]
        if kind == "headers":
            whole = jpeg(COLOR)
            headers = whole[:len(whole) - 2 - len(segments(whole)[1])]
            tags += [(513, 4, [put(headers)]), (514, 4, [len(headers)])]
        else:
            # DQT and DHT segments hold one or more tables, each behind a byte with its number.
            quantization, huffman = {}, {}
            for marker, payload in head:
                while payload and marker == 0xDB:
                    quantization[payload[0]], payload = payload[1:65], payload[65:]
                while payload and marker == 0xC4:
                    size = 17 + sum(payload[1:17])
                    huffman[payload[0]], payload = payload[1:size], payload[size:]
            positions = [[put(tables[first + min(i, 1)]) for i in range(3)] for tables, first in ((quantization, 0), (huffman, 0), (huffman, 16))]
            if kind == "broken":
                positions[1] = [0x7FFFFFFF] * 3
            tags += [(519 + i, 4, at) for i, at in enumerate(positions)]
        offsets = [put(piece) for piece in stored]
    if kind == "tiles":
        tags += [(322, 3, [across]), (323, 3, [down]), (324, 4, offsets), (325, 4, [len(piece) for piece in stored])]
    else:
        tags += [(273, 4, offsets), (278, 3, [down]), (279, 4, [len(piece) for piece in stored])]
    entries = b""
    for tag, kind_of, values in sorted(tags):
        value = struct.pack(f"<{len(values)}{'H' if kind_of == 3 else 'I'}", *values)
        entries += struct.pack("<HHI", tag, kind_of, len(values)) + (value.ljust(4, b"\0") if len(value) <= 4 else struct.pack("<I", put(value)))
    data[4:8] = struct.pack("<I", put(struct.pack("<H", len(tags)) + entries + bytes(4)))
    path.write_bytes(data)


def pictures():
    COLOR.save(out("png/color.png"), dpi=(150, 150))
    GRAY.save(out("png/gray.png"))
    BILEVEL.save(out("png/bilevel.png"))
    COLOR.quantize(4).save(out("png/palette.png"))
    clear = COLOR.convert("RGBA")
    clear.paste((0, 0, 0, 0), (W // 2, H // 2, W, H))
    clear.save(out("png/see-through.png"))
    COLOR.save(out("png/animated.png"), save_all=True, append_images=[Image.new("RGB", (W, H))])
    shutil.copy(out("png/color.png"), out("png/named-wrong.jpg"))
    shutil.copy(out("png/color.png"), out("png/CAPITALS.PNG"))

    COLOR.save(out("bmp/color.bmp"))
    COLOR.quantize(4).save(out("bmp/palette.bmp"))
    BILEVEL.save(out("bmp/bilevel.bmp"))

    COLOR.save(out("gif/color.gif"), interlace=0)
    COLOR.save(out("gif/interlaced.gif"), interlace=1)
    clear.save(out("gif/see-through.gif"))
    COLOR.save(out("gif/animated.gif"), save_all=True, append_images=[Image.new("RGB", (W, H))], duration=100)

    COLOR.save(out("webp/lossy.webp"), quality=90)
    COLOR.save(out("webp/lossless.webp"), lossless=True)
    clear.save(out("webp/see-through.webp"), lossless=True)
    COLOR.save(out("webp/animated.webp"), save_all=True, append_images=[Image.new("RGB", (W, H))], duration=100)

    high = dict(quality=92, subsampling=0)
    COLOR.save(out("jpeg/color.jpg"), dpi=(150, 150), **high)
    COLOR.save(out("jpeg/thinned-colors.jpeg"), quality=92, subsampling=2)
    COLOR.save(out("jpeg/progressive.jpg"), progressive=True, **high)
    GRAY.save(out("jpeg/gray.jpg"), quality=92)
    COLOR.convert("CMYK").save(out("jpeg/cmyk.jpg"), quality=92)
    COLOR.save(tmp / "color.ppm")
    run("cjpeg", "-quality", 92, "-sample", "1x1", "-arithmetic", "-outfile", out("jpeg/arithmetic.jpg"), tmp / "color.ppm")
    run("cjpeg", "-quality", 92, "-sample", "1x1", "-rgb", "-restart", 1, "-outfile", out("jpeg/rgb-restarts.jpg"), tmp / "color.ppm")
    # Stored turned or mirrored, with the note that says so: shown, all of them are the same picture.
    undo = {2: Image.Transpose.FLIP_LEFT_RIGHT, 3: Image.Transpose.ROTATE_180, 4: Image.Transpose.FLIP_TOP_BOTTOM,
            5: Image.Transpose.TRANSPOSE, 6: Image.Transpose.ROTATE_90, 7: Image.Transpose.TRANSVERSE, 8: Image.Transpose.ROTATE_270}
    for turn, how in undo.items():
        exif = Image.Exif()
        exif[0x0112] = turn
        stored = COLOR.transpose(how)
        stored.save(out(f"jpeg/turned-{turn}.jpg"), exif=exif, **high)
        assert ImageOps.exif_transpose(Image.open(out(f"jpeg/turned-{turn}.jpg"))).size == (W, H)

    COLOR.save(tmp / "rgb.tif")
    BILEVEL.save(tmp / "bilevel.tif")
    for name, flags, source in [("bigtiff", ["-8", "-c", "lzw"], "rgb"), ("zstd", ["-c", "zstd"], "rgb"), ("webp", ["-c", "webp"], "rgb"),
                                ("lzma", ["-c", "lzma"], "rgb"), ("fax4", ["-c", "g4"], "bilevel"), ("tiles", ["-t", "-w", 32, "-l", 32, "-c", "zip"], "rgb")]:
        run("tiffcp", *flags, tmp / f"{source}.tif", out(f"tiff/{name}.tif"))
    for bits, codec in (2, "none"), (4, "none"), (8, "lzw"):
        gray_tiff(tmp / "gray.tif", bits)
        run("tiffcp", "-f", "lsb2msb", "-c", codec, tmp / "gray.tif", out(f"tiff/reversed-bits-{bits}.tif"))
    for kind in "stream", "headers", "tables", "levels", "tiles", "broken":
        old_jpeg_tiff(out(f"tiff/old-jpeg-{kind}.tif"), kind)
    COLOR.convert("CMYK").save(out("tiff/cmyk-jpeg.tif"), compression="jpeg", quality=92)
    COLOR.convert("CMYK").save(tmp / "cmyk.tif")
    run("tiffcp", "-c", "zip", tmp / "cmyk.tif", out("tiff/cmyk.tif"))
    run("tiffcp", "-t", "-w", 32, "-l", 32, "-c", "jpeg:92", tmp / "cmyk.tif", out("tiff/cmyk-jpeg-tiles.tif"))
    shutil.copy(out("tiff/fax4.tif"), out("tiff/CAPITALS.TIFF"))


def postscript():
    """Two Letter pages: the text, and on the first the four quarters at 20-60 % across and 40-70 % down."""
    def rect(color, x, y, w, h):
        return "%.4f %.4f %.4f setrgbcolor %g %g %g %g rectfill\n" % (*(c / 255 for c in color), x, y, w, h)
    x, y, w, h = 122.4, 237.6, 122.4, 118.8  # one quarter, and where the lower left one starts
    body = rect(RED, x, y + h, w, h) + rect(GREEN, x + w, y + h, w, h) + rect(BLUE, x, y, w, h) + rect(YELLOW, x + w, y, w, h)
    path = tmp / "document.ps"
    path.write_text(f"""%!PS
<< /PageSize [612 792] >> setpagedevice
/LiberationSans findfont 24 scalefont setfont
0 setgray 72 700 moveto ({TEXT}) show
{body}showpage
/LiberationSans findfont 24 scalefont setfont 0 setgray 72 700 moveto ({SECOND}) show showpage
""")
    return path


def gs(device, target, *flags):
    run("gs", "-q", f"-sFONTPATH={Path(FONT).parent}", "-dBATCH", "-dNOPAUSE", f"-sDEVICE={device}", *flags, "-o", target, postscript())


def html():
    path = tmp / "document.html"
    cells = "".join(
        f'<div style="position:absolute;left:{1.7 + 1.7 * (i % 2)}in;top:{4.4 + 1.65 * (i // 2)}in;width:1.7in;height:1.65in;background:rgb{c}"></div>'
        for i, c in enumerate((RED, GREEN, BLUE, YELLOW)))
    path.write_text(f"""<!DOCTYPE html><html lang="en"><title>{TEXT}</title><style>@page{{size:8.5in 11in;margin:0}}
body{{margin:0;font-family:'Liberation Sans';-webkit-print-color-adjust:exact}}section{{position:relative;height:10.9in;break-after:page}}
section:last-child{{break-after:auto}}h1{{position:absolute;left:1in;top:1in;font-size:24pt;margin:0}}</style>
<section><h1>{TEXT}</h1>{cells}</section><section><h1>{SECOND}</h1></section></html>""")
    return path


def pdfs():
    for name, version in [("ghostscript-1.3", "1.3"), ("ghostscript-1.7", "1.7")]:
        gs("pdfwrite", out(f"pdf/{name}.pdf"), f"-dCompatibilityLevel={version}")
    base = out("pdf/ghostscript-1.7.pdf")
    run("pdftocairo", "-pdf", base, out("pdf/cairo.pdf"))
    run("mutool", "clean", "-gggg", "-z", base, out("pdf/mupdf.pdf"))
    run(CHROME, "--headless", "--no-sandbox", "--disable-gpu", "--no-pdf-header-footer", f"--print-to-pdf={out('pdf/chromium-tagged.pdf')}", html())
    fodt = tmp / "libreoffice-pdfa.fodt"
    fodt.write_text(f"""<?xml version="1.0"?><office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
 xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0"
 xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" office:version="1.3" office:mimetype="application/vnd.oasis.opendocument.text">
<office:automatic-styles><style:style style:name="B" style:family="paragraph"><style:paragraph-properties fo:break-before="page"/></style:style></office:automatic-styles>
<office:body><office:text><text:h text:outline-level="1">{TEXT}</text:h><text:p text:style-name="B">{SECOND}</text:p></office:text></office:body></office:document>""")
    run("soffice", f"-env:UserInstallation=file://{tmp}/office", "--headless", "--convert-to",
        'pdf:writer_pdf_Export:{"SelectPdfVersion":{"type":"long","value":"2"}}', "--outdir", out("pdf/x").parent, fodt)
    run("qpdf", "--linearize", base, out("pdf/linearized.pdf"))
    run("qpdf", "--object-streams=generate", "--force-version=2.0", base, out("pdf/object-streams-2.0.pdf"))
    for bits, name, flags in [(40, "rc4-40", []), (128, "rc4-128", ["--use-aes=n"]), (128, "aes-128", ["--use-aes=y"]), (256, "aes-256", [])]:
        run("qpdf", "--allow-weak-crypto", "--encrypt", "open", "owner", bits, *flags, "--", base, out(f"pdf/password-{name}.pdf"))
    run("qpdf", "--encrypt", "", "owner", 256, "--modify=none", "--", base, out("pdf/restricted-aes-256.pdf"))
    data = base.read_bytes()
    out("pdf/bytes-before-header.pdf").write_bytes(b"\r\n--mail-boundary\r\n\r\n" + data)
    cut = data[: data.rindex(b"startxref")]
    out("pdf/no-startxref.pdf").write_bytes(cut)


XPS = {
    "xps": ("http://schemas.microsoft.com/xps/2005/06", "http://schemas.microsoft.com/xps/2005/06/fixedrepresentation", "application/vnd.ms-package.xps-"),
    "oxps": ("http://schemas.openxps.org/oxps/v1.0", "http://schemas.openxps.org/oxps/v1.0/fixedrepresentation", "application/vnd.ms-package.xps-"),
}


def xps():
    gs("xpswrite", out("xps/ghostscript.xps"))
    font = subset_font()
    for kind, (ns, start, content) in XPS.items():
        def glyphs(text):
            return f'<Glyphs FontUri="/Resources/font.ttf" FontRenderingEmSize="32" OriginX="96" OriginY="123" UnicodeString="{text}" Fill="#FF000000"/>'
        boxes = "".join(
            f'<Path Fill="#FF{r:02X}{g:02X}{b:02X}" Data="M {163.2 + 163.2 * (i % 2):g},{422.4 + 158.4 * (i // 2):g} h 163.2 v 158.4 h -163.2 z"/>'
            for i, (r, g, b) in enumerate((RED, GREEN, BLUE, YELLOW)))
        parts = {
            "[Content_Types].xml": '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
                '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
                f'<Default Extension="fdseq" ContentType="{content}fixeddocumentsequence+xml"/><Default Extension="fdoc" ContentType="{content}fixeddocument+xml"/>'
                f'<Default Extension="fpage" ContentType="{content}fixedpage+xml"/><Default Extension="ttf" ContentType="application/vnd.ms-opentype"/></Types>',
            "_rels/.rels": f'<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="R1" Type="{start}" Target="/Sequence.fdseq"/></Relationships>',
            "Sequence.fdseq": f'<FixedDocumentSequence xmlns="{ns}"><DocumentReference Source="/Documents/1/Document.fdoc"/></FixedDocumentSequence>',
            "Documents/1/Document.fdoc": f'<FixedDocument xmlns="{ns}"><PageContent Source="Pages/1.fpage"/><PageContent Source="Pages/2.fpage"/></FixedDocument>',
        }
        for number, body in [(1, glyphs(TEXT) + boxes), (2, glyphs(SECOND))]:
            parts[f"Documents/1/Pages/{number}.fpage"] = f'<FixedPage xmlns="{ns}" Width="816" Height="1056" xml:lang="en-US">{body}</FixedPage>'
            parts[f"Documents/1/Pages/_rels/{number}.fpage.rels"] = ('<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
                f'<Relationship Id="F" Type="{ns}/required-resource" Target="/Resources/font.ttf"/></Relationships>')
        with zipfile.ZipFile(out(f"xps/text.{kind}"), "w", zipfile.ZIP_DEFLATED) as package:
            for name, text in parts.items():
                package.writestr(name, '<?xml version="1.0" encoding="utf-8"?>' + text)
            package.writestr("Resources/font.ttf", font)


def subset_font():
    from fontTools import subset
    from fontTools.ttLib import TTFont
    font = TTFont(FONT)
    options = subset.Options(notdef_outline=True, name_IDs=["*"])
    subsetter = subset.Subsetter(options)
    subsetter.populate(text=TEXT + SECOND)
    subsetter.subset(font)
    font.save(tmp / "font.ttf")
    return (tmp / "font.ttf").read_bytes()


def djvu():
    big = quarters(size=(600, 400))
    big.save(tmp / "color.ppm")
    quarters((0, 255, 255, 0), "L", (600, 400)).convert("1").save(tmp / "bilevel.pbm")
    run("c44", "-dpi", 150, tmp / "color.ppm", tmp / "p1.djvu")
    run("cjb2", "-dpi", 150, tmp / "bilevel.pbm", tmp / "p2.djvu")
    for page, text in [("p1", TEXT), ("p2", SECOND)]:
        words = " ".join(f'(word {20 + 110 * i} 340 {120 + 110 * i} 370 "{word}")' for i, word in enumerate(text.split()))
        (tmp / "text").write_text(f"(page 0 0 600 400 (line 20 340 {10 + 110 * len(text.split())} 370 {words}))\n")
        run("djvused", tmp / f"{page}.djvu", "-e", f"select 1; set-txt {tmp / 'text'}; save")
    run("djvm", "-c", out("djvu/bundled.djvu"), tmp / "p1.djvu", tmp / "p2.djvu")
    shutil.copy(tmp / "p1.djvu", out("djvu/one-page.djv"))
    shutil.rmtree(OUT / "djvu/spread", ignore_errors=True)
    out("djvu/spread/x")
    run("djvmcvt", "-i", out("djvu/bundled.djvu"), OUT / "djvu/spread", "index.djvu")


def signed():
    pdf = out("pdf/ghostscript-1.7.pdf")
    key, cert = tmp / "key.pem", tmp / "cert.pem"
    run("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", key, "-out", cert, "-days", 36500, "-subj", "/CN=Excise Sample Signer")

    def sign(source, target, *flags):
        run("openssl", "cms", "-sign", "-binary", "-nodetach", "-signer", cert, "-inkey", key, "-md", "sha256", "-in", source, "-out", target, *flags)
    sign(pdf, out("signed/contract.pdf.p7m"), "-outform", "DER")
    sign(pdf, out("signed/streamed.pdf.p7m"), "-outform", "DER", "-stream")
    sign(pdf, out("signed/base64.p7m"), "-outform", "PEM")
    sign(out("signed/contract.pdf.p7m"), out("signed/twice.pdf.p7m.p7m"), "-outform", "DER")
    (tmp / "invoice.xml").write_text('<?xml version="1.0"?><Invoice>Sample</Invoice>')
    sign(tmp / "invoice.xml", out("signed/invoice.xml.p7m"), "-outform", "DER")
    run("openssl", "cms", "-encrypt", "-binary", "-aes256", "-in", pdf, "-outform", "DER", "-out", out("signed/encrypted.p7m"), cert)


def java():
    (tmp / "ofd.ttf").write_bytes(subset_font())
    COLOR.resize((W * 4, H * 4), Image.Resampling.NEAREST).save(tmp / "quarters.png")
    for folder in ("ofd", "forms"):
        out(f"{folder}/x")
    run("mvn", "-q", "-B", "-f", HERE / "pom.xml", f"-DbuildDirectory={tmp / 'target'}", "compile", "exec:java",
        f"-Dexec.args={OUT} {tmp / 'ofd.ttf'} {tmp / 'quarters.png'}")


if __name__ == "__main__":
    steps = dict(pictures=pictures, pdfs=pdfs, xps=xps, djvu=djvu, signed=signed, java=java)
    try:
        for name in sys.argv[1:] or steps:
            print(name)
            steps[name]()
    except subprocess.CalledProcessError as error:
        sys.exit(f"{error}\n{error.stderr.decode(errors='replace')}")
    finally:
        shutil.rmtree(tmp)
