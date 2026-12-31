#!/usr/bin/env python3
"""Makes the PDFs and the task list of the redaction comparison. README.md says how the parts fit together.

    make_tasks.py <folder>        writes <folder>/tasks/<task>.pdf, <folder>/clean/<task>.pdf and <folder>/tasks.json

A task is one PDF and one request: remove a text everywhere ("word"), or remove what is in a rectangle ("area").
The secrets are planted here, so the right answer is known without asking any redaction tool. Each PDF is made
twice, with the secret and without it. The one without it is what a perfect redaction would look like, and
score.py has to find nothing wrong with it.

Rectangles are left, bottom, right, top in PDF points on the unrotated page, counted from the bottom left.
"""
import io
import json
import math
import os
import random
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
from dataclasses import dataclass, field
from pathlib import Path

import pikepdf
from pikepdf import Array, Dictionary, Name, String
from PIL import Image, ImageDraw, ImageFont
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.pdfgen import canvas

ROOT = Path(__file__).resolve().parents[2]
FONTS = ROOT / "Excise.Fonts" / "Resources" / "StandardFonts"
DEJAVU = ROOT / "Excise.Core.Tests" / "Fixtures" / "Fonts" / "DejaVuSans.ttf"
SECRET = "Quigley"
WIDTH, HEIGHT = 612, 792

# A page of ordinary contract text. None of it holds a letter Q, so the font shows whether the Q of the secret left.
FILLER = [
    "The parties agree that the terms below replace all earlier drafts.",
    "Payment is due within thirty days after the invoice is received.",
    "Neither party may assign this contract without written consent.",
    "Notices must be sent by mail to the address on the first page.",
    "This contract is governed by the laws of the State of Maine.",
    "Any change to it must be in writing and signed by both sides.",
]
# Twelve surnames of different width, for the question what the gap gives away.
SURNAMES = ["Quigley", "Lee", "Fjord", "Washington", "Kim", "Montgomery", "Ito", "Villanueva", "Park", "Oyelaran",
            "Schwarzenbach", "Diaz"]


@dataclass
class Task:
    id: str
    about: str                      # one line for the report
    group: str                      # "text", "pictures" or "rest of the file"
    mode: str                       # "word" or "area"
    terms: list = field(default_factory=list)
    areas: list = field(default_factory=list)      # {"page": 1, "rect": [l, b, r, t]}
    secrets: list = field(default_factory=list)    # texts that no reader may find afterwards
    ink: list = field(default_factory=list)        # where the secret is painted: {"page", "rect", "text"}
    gaps: list = field(default_factory=list)       # {"page", "before", "after", "secret", "font", "size"}
    pictures: list = field(default_factory=list)   # where the secret is in a picture's pixels: {"size", "box"}
    values: list = field(default_factory=list)     # [start, end] of a value the secret is in the middle of


def register_fonts():
    for name, file in [("Serif", "LiberationSerif-Regular"), ("SerifBold", "LiberationSerif-Bold"),
                       ("Sans", "LiberationSans-Regular"), ("Mono", "LiberationMono-Regular")]:
        pdfmetrics.registerFont(TTFont(name, str(FONTS / f"{file}.ttf")))
    pdfmetrics.registerFont(TTFont("DejaVu", str(DEJAVU)))


class Page:
    """Draws lines of text word by word, and notes where each secret stands."""

    def __init__(self, task, secret, **canvas_options):
        self.task, self.secret = task, secret
        self.buffer = io.BytesIO()
        self.canvas = canvas.Canvas(self.buffer, pagesize=(WIDTH, HEIGHT), invariant=1, **canvas_options)
        self.number = 1

    def line(self, x, y, text, font="Serif", size=12):
        """Text between braces is secret: "Mr. {Quigley} signed"."""
        before = ""
        for i, part in enumerate(text.replace("}", "{").split("{")):
            width = pdfmetrics.stringWidth(part, font, size)
            if i % 2 == 0:
                if part.strip():
                    self.canvas.setFont(font, size)
                    self.canvas.drawString(x, y, part)
                before = part
            else:
                after = text.replace("}", "{").split("{")[i + 1]
                self.note(x, y, part, width, font, size, before.split()[-1:], after.split()[:1])
                if self.secret:
                    self.canvas.setFont(font, size)
                    self.canvas.drawString(x, y, part)
            x += width
        return x

    def note(self, x, y, part, width, font, size, before, after):
        rect = [x, y - 0.24 * size, x + width, y + 0.76 * size]
        self.task.ink.append({"page": self.number, "rect": rect, "text": part})
        if before and after and after[0][0].isalnum():
            self.task.gaps.append({"page": self.number, "before": before[0], "after": after[0], "secret": part,
                                   "font": font, "size": size})

    def filler(self, y=420, font="Serif", size=12, count=6, leading=18):
        for i in range(count):
            self.line(72, y - i * leading, FILLER[i % len(FILLER)], font, size)

    def next(self):
        self.canvas.showPage()
        self.number += 1

    def pdf(self):
        self.canvas.save()
        return pikepdf.open(io.BytesIO(self.buffer.getvalue()))


def cover(task, extra=2):
    """The rectangle a person would draw over each secret: a little larger than the letters."""
    if task.areas:
        return
    for spot in task.ink:
        l, b, r, t = spot["rect"]
        task.areas.append({"page": spot["page"], "rect": [l - extra, b - 0.5, r + extra, t + 0.5]})


def raw_page(pdf, content, resources=None, **entries):
    page = pdf.make_indirect(Dictionary(Type=Name.Page, MediaBox=Array([0, 0, WIDTH, HEIGHT]),
                                        Resources=resources or Dictionary(), Contents=pdf.make_stream(content), **entries))
    pdf.pages.append(pikepdf.Page(page))
    return pdf.pages[-1]


# ---- Text on the page ------------------------------------------------------------------------------------------

def contract(task, secret):
    p = Page(task, secret)
    if task.mode == "word":
        p.line(72, 700, "Services Agreement with {Quigley} Partners", "SerifBold", 16)
        p.line(72, 660, "This agreement is between Dana Moore and Harold {Quigley} of Portland.")
        p.line(72, 642, "Mr. {Quigley} will deliver the goods at his own cost.")
        p.line(72, 624, "All invoices go to {Quigley} and to no one else.", "Sans")
        p.filler()
        p.next()
        p.line(72, 700, "Signed by Harold {Quigley} on the first of May.")
        p.filler()
    else:
        p.line(72, 660, "This agreement is between Dana Moore and Harold {Quigley} of Portland.")
        p.filler()
    return p.pdf()


def standard_fonts(task, secret):
    p = Page(task, secret)
    p.line(72, 660, "The witness {Quigley} left the office at noon.", "Times-Roman")
    if task.mode == "word":
        p.line(72, 636, "The witness {Quigley} came back at five.", "Courier")
        p.line(72, 612, "The witness {Quigley} was not questioned.", "Helvetica")
    p.filler(font="Times-Roman")
    return p.pdf()


def kerned(task, secret):
    """The secret drawn in pieces with a small shift between them, as typesetting programs write it."""
    pdf = pikepdf.new()
    font = Dictionary(F1=Dictionary(Type=Name.Font, Subtype=Name.Type1, BaseFont=Name("/Times-Roman"),
                                    Encoding=Name.WinAnsiEncoding))
    size, start = 12, "The claim of Harold "
    x = 72 + pdfmetrics.stringWidth(start, "Times-Roman", size)
    pieces = [("Q", 18), ("ui", -12), ("g", 25), ("le", 8), ("y", 0)]
    width = sum(pdfmetrics.stringWidth(t, "Times-Roman", size) - k * size / 1000 for t, k in pieces)
    drawn = " ".join(f"({t}) {k}" for t, k in pieces) if secret else f"{-1000 * width / size:.2f}"
    content = f"BT /F1 {size} Tf 72 660 Td [({start}) {drawn} ( was filed in March.)] TJ ET\n"
    for i, line in enumerate(FILLER):
        content += f"BT /F1 12 Tf 72 {420 - 18 * i} Td ({line}) Tj ET\n"
    raw_page(pdf, content.encode(), Dictionary(Font=font))
    task.ink.append({"page": 1, "rect": [x, 660 - 0.24 * size, x + width, 660 + 0.76 * size]})
    task.gaps.append({"page": 1, "before": "Harold", "after": "was", "secret": SECRET, "font": "Times-Roman", "size": size})
    return pdf


def single_letters(task, secret):
    p = Page(task, secret)
    text, x = "Account holder {Quigley} opened it in June.", 72
    hidden, start = False, 0
    for ch in text:
        if ch in "{}":
            if ch == "{":
                start = x
            else:
                p.note(start, 660, SECRET, x - start, "Serif", 12, ["holder"], ["opened"])
            hidden = ch == "{"
            continue
        if ch != " " and (secret or not hidden):
            p.canvas.setFont("Serif", 12)
            p.canvas.drawString(x, 660, ch)
        x += pdfmetrics.stringWidth(ch, "Serif", 12)
    p.filler()
    return p.pdf()


def rotated(task, secret):
    """A page turned by 90 degrees, with a line that runs up the page."""
    p = Page(task, secret)
    c = p.canvas
    p.filler()
    before, after = "Exhibit of Harold ", " to the complaint."
    c.saveState()
    c.translate(300, 480)
    c.rotate(90)
    c.setFont("Serif", 12)
    c.drawString(0, 0, before)
    w0, w1 = (pdfmetrics.stringWidth(s, "Serif", 12) for s in (before, SECRET))
    if secret:
        c.drawString(w0, 0, SECRET)
    c.drawString(w0 + w1, 0, after)
    c.restoreState()
    task.ink.append({"page": 1, "rect": [300 - 0.76 * 12, 480 + w0, 300 + 0.24 * 12, 480 + w0 + w1]})
    pdf = p.pdf()
    pdf.pages[0].Rotate = 90
    return pdf


def line_break(task, secret):
    """A name that runs over the end of a line, once at the space and once at a hyphen."""
    p = Page(task, secret)
    p.line(72, 660, "The court heard the sworn statement of the witness {Harold}")
    p.line(72, 642, "{Quigley} on the second day of the trial.")
    p.line(72, 606, "Counsel then asked the clerk to read what Harold {Quig-}")
    p.line(72, 588, "{ley} had written to the bank.")
    p.filler()
    task.gaps.clear()
    return p.pdf()


def dense_table(task, secret):
    """Rows close together with lines between them: the neighbours must stay whole."""
    p = Page(task, secret)
    names = ["Abigail Grady", "Peggy Lyng", "{Quigley}", "Gregory Page", "Jayne Fogg"]
    for i, name in enumerate(names):
        y = 660 - 9.6 * i
        p.line(74, y, name, size=10)
        p.line(200, y, f"Highway {17 + i}, Gray", size=10)
        p.line(330, y, f"${1200 + 37 * i}.00", "Mono", 9)
    p.canvas.setLineWidth(0.4)
    for i in range(6):
        p.canvas.line(70, 667.6 - 9.6 * i, 420, 667.6 - 9.6 * i)
    for x in (70, 196, 326, 420):
        p.canvas.line(x, 667.6, x, 667.6 - 9.6 * 5)
    p.filler()
    if task.mode == "area":         # a person stays inside the cell
        task.areas.append({"page": 1, "rect": [70.6, 667.6 - 9.6 * 3 + 0.4, 195.4, 667.6 - 9.6 * 2 - 0.4]})
    return p.pdf()


def drawn_through_form(task, secret):
    """A letterhead kept as a separate drawing (Form XObject), used on two pages by a word task."""
    p = Page(task, secret)
    c = p.canvas
    c.beginForm("head", 0, 0, WIDTH, HEIGHT)
    p.line(72, 720, "From the desk of Harold {Quigley} at Moore Partners")
    c.endForm()
    c.doForm("head")
    p.filler()
    if task.mode == "word":
        p.next()
        c.doForm("head")
        p.filler()
        task.ink.append({"page": 2, "rect": task.ink[0]["rect"]})
    return p.pdf()


def languages(task, secret):
    p = Page(task, secret)
    p.line(72, 660, "Świadek {Łukasiewicz} podpisał umowę w maju.", "DejaVu", 11)
    p.line(72, 636, "Свидетель {Шевченко} подписал договор в мае.", "DejaVu", 11)
    p.line(72, 612, "Le témoin {Lefèvre} a signé le contrat.", "DejaVu", 11)
    p.filler()
    return p.pdf()


def hebrew(task, secret):
    """Written from right to left. The letters stand in the file in the order they are seen, as many programs do."""
    p = Page(task, secret)
    words = ["העד", "אברמוביץ", "חתם", "על", "החוזה"]
    x = 400
    for word in words:
        w = pdfmetrics.stringWidth(word, "DejaVu", 12)
        x -= w
        if word == "אברמוביץ":
            p.note(x, 660, word, w, "DejaVu", 12, [], [])
        if word != "אברמוביץ" or secret:
            p.canvas.setFont("DejaVu", 12)
            p.canvas.drawString(x, 660, word[::-1])
        x -= 4
    p.filler()
    return p.pdf()


def names(task, secret):
    """Twelve names in the same sentence: does the gap tell which name it was?"""
    p = Page(task, secret)
    for i, name in enumerate(SURNAMES):
        p.line(72, 700 - 20 * i, f"On that day Dr. {{{name}}} signed the form in ink.")
    p.filler(y=400)
    return p.pdf()


HTML = """<html><head><meta charset="utf-8"><title>Letter</title></head><body style="font-family:'Liberation Serif',serif;
font-size:12pt;text-align:justify"><h2>Office of the clerk</h2><p>We write about the final offer that Harold %s made to
our firm in the first week of May. The offer was filed with the office and is still open.</p><p>%s</p></body></html>"""


def html_text(secret):
    word = f"<span>{SECRET}</span>" if secret else f'<span style="visibility:hidden">{SECRET}</span>'
    return HTML % (word, " ".join(FILLER))


def from_libreoffice(task, secret):
    if not secret:
        return None             # LibreOffice writes the hidden word into the file, so there is no clean copy
    office = shutil.which("soffice") or "/Applications/LibreOffice.app/Contents/MacOS/soffice"
    with tempfile.TemporaryDirectory() as tmp:
        source = Path(tmp) / "letter.html"
        source.write_text(html_text(secret), encoding="utf-8")
        subprocess.run([office, f"-env:UserInstallation=file://{tmp}/profile", "--headless", "--convert-to",
                        "pdf:writer_web_pdf_Export", "--outdir", tmp, str(source)], check=True, capture_output=True, timeout=120)
        return find_printed(task, (Path(tmp) / "letter.pdf").read_bytes())


def from_chrome(task, secret):
    if not secret:
        return None
    names = [os.environ.get("CHROME", ""), "google-chrome", "chromium", "/opt/pw-browsers/chromium",
             "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"]
    chrome = next((found for found in map(shutil.which, filter(None, names)) if found), None)
    if chrome is None:
        raise FileNotFoundError("Chrome not found")
    with tempfile.TemporaryDirectory() as tmp:
        (Path(tmp) / "page.html").write_text(html_text(secret), encoding="utf-8")
        subprocess.run([chrome, "--headless", "--no-sandbox", "--disable-gpu", "--no-pdf-header-footer",
                        f"--user-data-dir={tmp}/profile", f"--print-to-pdf={tmp}/page.pdf", f"file://{tmp}/page.html"],
                       check=True, capture_output=True, timeout=120)
        return find_printed(task, (Path(tmp) / "page.pdf").read_bytes())


def find_printed(task, data):
    """Other programs decide where the word goes, so ask PDFium where it went."""
    import pypdfium2 as pdfium
    page = pdfium.PdfDocument(data)[0]
    text = page.get_textpage()
    index, _ = text.search(SECRET).get_next()
    boxes = [text.get_charbox(i, loose=True) for i in range(index, index + len(SECRET))]
    size = boxes[0][3] - boxes[0][1]
    task.ink.append({"page": 1, "rect": [boxes[0][0], min(b[1] for b in boxes), boxes[-1][2], max(b[3] for b in boxes)]})
    task.gaps.append({"page": 1, "before": "Harold", "after": "made", "secret": SECRET, "font": "Serif", "size": size})
    return pikepdf.open(io.BytesIO(data))


# ---- Pictures and drawings -------------------------------------------------------------------------------------

def picture(lines, size=(1200, 500), point=46, noise=False, secret=True):
    """A picture with text. Returns it with the pixel box of the secret."""
    image = Image.new("L", size, 255)
    draw = ImageDraw.Draw(image)
    font = ImageFont.truetype(str(FONTS / "LiberationSerif-Regular.ttf"), point)
    box = None
    for i, line in enumerate(lines):
        x, y = 30, 24 + i * int(point * 1.5)
        for j, part in enumerate(line.replace("}", "{").split("{")):
            width = draw.textlength(part, font=font)
            if j % 2:
                box = [int(x), int(y), math.ceil(x + width), math.ceil(y + point * 1.2)]
            if j % 2 == 0 or secret:
                draw.text((x, y), part, 0, font=font)
            x += width
    if noise:
        rng = random.Random(7)
        pixels = image.load()
        for _ in range(size[0] * size[1] // 40):
            x, y = rng.randrange(size[0]), rng.randrange(size[1])
            pixels[x, y] = max(0, min(255, pixels[x, y] + rng.randint(-60, 60)))
    return image, box


def image_stream(pdf, image, jpeg):
    data = io.BytesIO()
    entries = dict(Type=Name.XObject, Subtype=Name.Image, Width=image.width, Height=image.height,
                   ColorSpace=Name.DeviceGray, BitsPerComponent=8)
    if jpeg:
        image.save(data, "JPEG", quality=90)
        return pikepdf.Stream(pdf, data.getvalue(), Filter=Name.DCTDecode, **entries)
    return pikepdf.Stream(pdf, image.tobytes(), **entries)


PICTURE_LINES = ["Received from Dana Moore the sum of", "nine hundred dollars, paid by", "Harold {Quigley} on Monday.",
                 "The goods were in good order", "and nothing was missing."]


def place(task, box, size, left=72, bottom=400, scale=0.36):
    """Where a pixel box lands on the page when the picture is drawn at this place and scale."""
    l, t, r, b = box
    rect = [left + l * scale, bottom + (size[1] - b) * scale, left + r * scale, bottom + (size[1] - t) * scale]
    task.ink.append({"page": 1, "rect": rect})
    task.pictures.append({"size": list(size), "box": box})
    return rect


def picture_page(task, secret, jpeg):
    pdf = pikepdf.new()
    image, box = picture(PICTURE_LINES, secret=secret)
    place(task, box, image.size)
    raw_page(pdf, f"q {1200 * .36} 0 0 {500 * .36} 72 400 cm /Im Do Q".encode(),
             Dictionary(XObject=Dictionary(Im=image_stream(pdf, image, jpeg))))
    return pdf


def scan(task, secret, jpeg):
    """A scanned page with the hidden text that a scanner's text recognition adds."""
    pdf = pikepdf.new()
    image, box = picture(PICTURE_LINES, noise=True, secret=secret)
    place(task, box, image.size)
    font = Dictionary(F1=Dictionary(Type=Name.Font, Subtype=Name.Type1, BaseFont=Name("/Times-Roman"),
                                    Encoding=Name.WinAnsiEncoding))
    content = f"q {1200 * .36} 0 0 {500 * .36} 72 400 cm /Im Do Q\nBT 3 Tr /F1 {46 * .36:.2f} Tf\n"
    for i, line in enumerate(PICTURE_LINES):
        x, y = 72 + 30 * .36, 400 + (500 - (24 + i * 69) - 46 * 0.89) * .36
        for j, part in enumerate(line.replace("}", "{").split("{")):
            if part and (j % 2 == 0 or secret):
                content += f"1 0 0 1 {x:.2f} {y:.2f} Tm ({part}) Tj\n"
            x += pdfmetrics.stringWidth(part, "Times-Roman", 46 * .36)
    raw_page(pdf, (content + "ET").encode(), Dictionary(Font=font, XObject=Dictionary(Im=image_stream(pdf, image, jpeg))))
    return pdf


def soft_mask(task, secret):
    """A signature as programs store it: a black picture whose transparency holds the shape."""
    pdf = pikepdf.new()
    image, box = picture(["{Quigley}"], size=(400, 120), point=80, secret=secret)
    place(task, box, image.size)
    black = image_stream(pdf, Image.new("L", image.size, 0), False)
    black.SMask = pdf.make_indirect(image_stream(pdf, Image.eval(image, lambda v: 255 - v), False))
    content = f"q {400 * .36} 0 0 {120 * .36} 72 400 cm /Im Do Q".encode()
    raw_page(pdf, content, Dictionary(XObject=Dictionary(Im=black)))
    return pdf


def inline_image(task, secret):
    pdf = pikepdf.new()
    image, box = picture(["Paid by {Quigley} today"], size=(640, 90), point=48, secret=secret)
    place(task, box, image.size)
    data = image.tobytes().hex().encode() + b">"
    content = (f"q {640 * .36} 0 0 {90 * .36} 72 400 cm\nBI /W 640 /H 90 /CS /G /BPC 8 /F /AHx ID ".encode() + data + b"\nEI Q")
    raw_page(pdf, content)
    return pdf


def outlined(task, secret):
    """A word as shapes: what a drawing program writes when it turns text into curves."""
    from fontTools.pens.basePen import BasePen
    from fontTools.ttLib import TTFont as Font

    class Pen(BasePen):
        def __init__(self, glyphs):
            super().__init__(glyphs)
            self.out = []

        def _moveTo(self, p): self.out.append(f"{p[0]:.1f} {p[1]:.1f} m")
        def _lineTo(self, p): self.out.append(f"{p[0]:.1f} {p[1]:.1f} l")
        def _curveToOne(self, a, b, c): self.out.append(" ".join(f"{v:.1f}" for p in (a, b, c) for v in p) + " c")
        def _closePath(self): self.out.append("h")

    font = Font(str(FONTS / "LiberationSerif-Regular.ttf"))
    glyphs, cmap, scale = font.getGlyphSet(), font.getBestCmap(), 24 / font["head"].unitsPerEm
    x, content, start = 72.0, "", 0.0
    for part, hidden in [("Signed by ", False), (SECRET, True), (" in ink", False)]:
        start = x if hidden else start
        for ch in part:
            glyph = cmap[ord(ch)]
            if not hidden or secret:
                pen = Pen(glyphs)
                glyphs[glyph].draw(pen)
                if pen.out:
                    content += f"q {scale:.6f} 0 0 {scale:.6f} {x:.3f} 500 cm\n" + "\n".join(pen.out) + "\nf Q\n"
            x += font["hmtx"][glyph][0] * scale
        if hidden:
            task.ink.append({"page": 1, "rect": [start, 500 - .24 * 24, x, 500 + .76 * 24]})
    pdf = pikepdf.new()
    raw_page(pdf, content.encode())
    return pdf


def signature_lines(task, secret):
    """A signature drawn as one line, above a rule and inside a frame that must both stay."""
    p = Page(task, secret)
    c = p.canvas
    c.rect(72, 480, 300, 80)
    c.line(90, 500, 350, 500)
    p.line(90, 486, "Signature of the buyer", "Sans", 9)
    c.setLineWidth(1.4)
    if secret:
        path = c.beginPath()
        path.moveTo(110, 510)
        for i in range(6):
            x = 110 + i * 28
            path.curveTo(x + 6, 556 - 4 * (i % 3), x + 16, 552, x + 14, 512)
            path.curveTo(x + 13, 503, x + 22, 504, x + 28, 514 + 3 * (i % 2))
        c.drawPath(path)
    p.filler()
    task.ink.append({"page": 1, "rect": [106, 502, 284, 556]})
    task.areas.append({"page": 1, "rect": [100, 501, 290, 558]})
    return p.pdf()


# ---- The rest of the file --------------------------------------------------------------------------------------

def visible(task, secret):
    p = Page(task, secret)
    p.line(72, 660, "This file is about Harold {Quigley} and his claim.")
    p.filler()
    return p.pdf()


def value(task, start, end, secret):
    """A longer value with the secret in the middle. What is left of it may show that a word was cut out."""
    task.values.append([start, end])
    return start + (SECRET if secret else "") + end


def annotation(pdf, page, **entries):
    annot = pdf.make_indirect(Dictionary(Type=Name.Annot, **entries))
    if Name.Annots not in page:
        page.Annots = Array()
    page.Annots.append(annot)
    return annot


def links(task, secret):
    pdf = visible(task, secret)
    page = pdf.pages[0].obj
    uris = ["https://www.example.org/help"]
    if secret:
        uris += [value(task, "https://www.example.org/claims/", "/file.html", secret),
                 value(task, "mailto:harold.", "@example.org", secret)]
    for i, uri in enumerate(uris):
        annotation(pdf, page, Subtype=Name.Link, Rect=Array([72, 200 - 20 * i, 200, 214 - 20 * i]), Border=Array([0, 0, 0]),
                   A=Dictionary(S=Name.URI, URI=String(uri)))
    return pdf


def link_under_area(task, secret):
    pdf = visible(task, secret)
    page = pdf.pages[0].obj
    annotation(pdf, page, Subtype=Name.Link, Rect=Array([72, 416, 300, 432]), Border=Array([0, 0, 0]),
               A=Dictionary(S=Name.URI, URI=String("https://www.example.org/help")))
    if secret:
        annotation(pdf, page, Subtype=Name.Link, Rect=Array(task.ink[0]["rect"]), Border=Array([0, 0, 0]),
                   A=Dictionary(S=Name.URI, URI=String(value(task, "https://www.example.org/claims/", "/file.html", True))))
    return pdf


def properties(task, secret):
    """The title of the document, its metadata and a bookmark."""
    pdf = visible(task, secret)
    title = value(task, "Claim of Harold ", " against Moore", secret)
    pdf.docinfo[Name.Title] = String(title if secret else "Claim")
    with pdf.open_metadata(set_pikepdf_as_editor=False) as meta:
        meta["dc:title"] = title if secret else "Claim"
    with pdf.open_outline() as outline:
        outline.root.append(pikepdf.OutlineItem("First page", 0))
        if secret:
            outline.root.append(pikepdf.OutlineItem(title, 0))
    return pdf


def comments(task, secret):
    pdf = visible(task, secret)
    page = pdf.pages[0].obj
    annotation(pdf, page, Subtype=Name.Text, Rect=Array([400, 300, 418, 318]), Contents=String("Check the date."), T=String("Dana"))
    if secret:
        annotation(pdf, page, Subtype=Name.Highlight, Rect=Array([72, 416, 200, 432]), C=Array([1, 1, 0]),
                   QuadPoints=Array([72, 432, 200, 432, 72, 416, 200, 416]), T=String("Dana"),
                   Contents=String(value(task, "Ask Harold ", " about this", secret)))
        annotation(pdf, page, Subtype=Name.Text, Rect=Array([430, 300, 448, 318]), T=String("Harold Quigley"),
                   Contents=String("I agree."), RC=String("<body><p>I agree. Harold Quigley</p></body>"))
    return pdf


def comment_under_area(task, secret):
    """A text box, which is a comment and not page content, under the area."""
    pdf = Page(task, secret)
    pdf.filler()
    pdf = pdf.pdf()
    page = pdf.pages[0].obj
    rect = [72, 560, 200, 580]
    if secret:
        look = pikepdf.Stream(pdf, b"BT /F1 12 Tf 2 5 Td (Quigley) Tj ET", Type=Name.XObject, Subtype=Name.Form,
                              BBox=Array([0, 0, 128, 20]), Resources=Dictionary(Font=Dictionary(F1=Dictionary(
                                  Type=Name.Font, Subtype=Name.Type1, BaseFont=Name("/Helvetica")))))
        annotation(pdf, page, Subtype=Name.FreeText, Rect=Array(rect), Contents=String(SECRET),
                   DA=String("/Helv 12 Tf 0 g"), AP=Dictionary(N=pdf.make_indirect(look)))
    task.ink.append({"page": 1, "rect": rect})
    return pdf


def form_field(task, secret):
    p = Page(task, secret)
    p.line(72, 660, "Name of the buyer:")
    p.line(72, 630, "Town of the buyer:")
    if task.mode == "word":
        p.line(72, 700, "Order form for Harold {Quigley} and his family")
    p.filler()
    form = p.canvas.acroForm
    rect = [190, 652, 350, 672]
    if secret:
        form.textfield(name="buyer", value=SECRET, tooltip="Buyer Quigley" if task.mode == "word" else "Buyer",
                       x=rect[0], y=rect[1], width=160, height=20, fontName="Helvetica", fontSize=11, forceBorder=False,
                       borderWidth=0)
    form.textfield(name="town", value="Portland", x=190, y=622, width=160, height=20, fontName="Helvetica", fontSize=11,
                   borderWidth=0)
    task.ink.append({"page": 1, "rect": rect})
    return p.pdf()


def tagged(task, secret):
    """A tagged page: the tag repeats the text for screen readers."""
    pdf = visible(task, secret)
    page = pdf.pages[0].obj
    page.StructParents = 0
    content = page.Contents.read_bytes()
    page.Contents = pdf.make_stream(b"/P <</MCID 0>> BDC\n" + content + b"\nEMC")
    root = pdf.make_indirect(Dictionary(Type=Name.StructTreeRoot))
    text = "This file is about Harold Quigley and his claim." if secret else "This file"
    para = pdf.make_indirect(Dictionary(Type=Name.StructElem, S=Name.P, P=root, Pg=page, K=0, ActualText=String(text),
                                        Alt=String(text), T=String(text)))
    root.K = Array([para])
    root.ParentTree = pdf.make_indirect(Dictionary(Nums=Array([0, Array([para])])))
    pdf.Root.StructTreeRoot = root
    pdf.Root.MarkInfo = Dictionary(Marked=True)
    pdf.Root.Lang = String("en-US")
    return pdf


def attachment(task, secret):
    pdf = visible(task, secret)
    if secret:
        pdf.attachments["claim.csv"] = pikepdf.AttachedFileSpec(pdf, b"name,amount\nHarold Quigley,900\n", mime_type="text/csv")
    return pdf


def scripts(task, secret):
    pdf = visible(task, secret)
    if secret:
        code = value(task, 'var claimant = "Harold ', '"; app.alert("Welcome");', secret)
        pdf.Root.Names = Dictionary(
            JavaScript=Dictionary(Names=Array([String("start"), Dictionary(S=Name.JavaScript, JS=String(code))])),
            Dests=Dictionary(Names=Array([String("claim-Quigley-1"), Array([pdf.pages[0].obj, Name.Fit])])))
    return pdf


def earlier_version(task, secret):
    """The name was changed on the page and the file saved on top of the old one, which is still in it."""
    p = Page(task, secret)
    p.line(72, 660, "This file is about Harold {Quigley} and his claim.")
    p.line(72, 636, "It was paid to Mrs. {Quigley} in person.")
    del task.ink[1:], task.gaps[1:]
    p.filler()
    return p.pdf()


def append_version(data):
    """Write a second version after the first, without the second line, and leave the first in place."""
    pdf = pikepdf.open(io.BytesIO(data))
    contents = pdf.pages[0].obj.Contents
    new = re.sub(rb"BT(?:(?!ET).)*? 636 (?:(?!ET).)*?ET", b"", contents.read_bytes(), flags=re.S)
    number, offset = contents.objgen[0], len(data)
    body = b"%d 0 obj\n<< /Length %d >>\nstream\n" % (number, len(new)) + new + b"\nendstream\nendobj\n"
    previous = int(data[data.rindex(b"startxref") + 9:].split()[0])
    return (data + body + b"xref\n%d 1\n%010d 00000 n \n" % (number, offset)
            + b"trailer\n<< /Size %d /Root %d 0 R /Prev %d >>\n" % (int(pdf.trailer.Size), pdf.Root.objgen[0], previous)
            + b"startxref\n%d\n%%%%EOF\n" % (offset + len(body)))


def hidden_text(task, secret):
    """The same name again where nobody sees it: white, beside the page, under a picture and in a layer that is off."""
    pdf = visible(task, secret)
    page = pdf.pages[0].obj
    font = Dictionary(Type=Name.Font, Subtype=Name.Type1, BaseFont=Name("/Helvetica"), Encoding=Name.WinAnsiEncoding)
    page.Resources.Font[Name.Hid] = font
    layer = pdf.make_indirect(Dictionary(Type=Name.OCG, Name=String("Notes")))
    page.Resources.Properties = Dictionary(L0=layer)
    pdf.Root.OCProperties = Dictionary(OCGs=Array([layer]), D=Dictionary(OFF=Array([layer]), Order=Array([layer])))
    if secret:
        extra = (b"q BT 1 g /Hid 12 Tf 72 250 Td (White Quigley here) Tj ET Q\n"
                 b"q BT 0 g /Hid 12 Tf 640 250 Td (Outside Quigley here) Tj ET Q\n"
                 b"q BT 0 g /Hid 12 Tf 74 214 Td (Under Quigley here) Tj ET Q 0.8 g 72 208 160 20 re f 0 g\n"
                 b"/OC /L0 BDC BT 0 g /Hid 12 Tf 72 180 Td (Layer Quigley here) Tj ET EMC\n")
    else:
        extra = b"0.8 g 72 208 160 20 re f 0 g\n"
    page.Contents = pdf.make_stream(b"q\n" + page.Contents.read_bytes() + b"\nQ\n" + extra)
    return pdf


def one_entry(put):
    """A page with the name, and the name once more in one single entry of the file, so that a result says exactly
    which entry a tool forgets. `put` gets the document, its page and the text, which is None in the clean copy."""
    def build(task, secret):
        pdf = visible(task, secret)
        page = pdf.pages[0].obj
        put(pdf, page, SECRET if secret else None)
        return pdf
    return build


def info_entry(pdf, page, name):
    pdf.docinfo[Name.CaseName] = String(f"Harold {name} against Moore" if name else "Case")


def metadata_entry(pdf, page, name):
    """In the creator of the file's metadata only, not in the older document properties."""
    with pdf.open_metadata(set_pikepdf_as_editor=False, update_docinfo=False) as meta:
        meta["dc:creator"] = [f"Harold {name}" if name else "Dana Moore"]


def page_label(pdf, page, name):
    pdf.Root.PageLabels = Dictionary(Nums=Array([0, Dictionary(S=Name.D, P=String(f"{name} " if name else "Page "))]))


def layer_name(pdf, page, name):
    layer = pdf.make_indirect(Dictionary(Type=Name.OCG, Name=String(f"Notes on {name}" if name else "Notes")))
    page.Resources.Properties = Dictionary(L0=layer)
    pdf.Root.OCProperties = Dictionary(OCGs=Array([layer]), D=Dictionary(Order=Array([layer])))
    page.Contents = pdf.make_stream(page.Contents.read_bytes() + b"\n/OC /L0 BDC 72 300 40 1 re f EMC\n")


def photo_caption(pdf, page, name):
    """A photo with a caption inside the picture file, where cameras and picture programs write it."""
    data = io.BytesIO()
    Image.linear_gradient("L").save(data, "JPEG", quality=80, comment=(f"Harold {name} at home" if name else "At home").encode())
    page.Resources.XObject = Dictionary(Photo=pikepdf.Stream(
        pdf, data.getvalue(), Type=Name.XObject, Subtype=Name.Image, Width=256, Height=256, ColorSpace=Name.DeviceGray,
        BitsPerComponent=8, Filter=Name.DCTDecode))
    page.Contents = pdf.make_stream(b"q\n" + page.Contents.read_bytes() + b"\nQ q 90 0 0 90 72 180 cm /Photo Do Q")


def more_text(command):
    """The name again in page text that nobody sees."""
    def put(pdf, page, name):
        page.Resources.Font[Name.Hid] = Dictionary(Type=Name.Font, Subtype=Name.Type1, BaseFont=Name("/Helvetica"),
                                                   Encoding=Name.WinAnsiEncoding)
        text = command % f"(Again {name} here) Tj".encode() if name else b""
        page.Contents = pdf.make_stream(b"q\n" + page.Contents.read_bytes() + b"\nQ\n" + text)
    return put


def attached(file_name, make, **spec):
    def put(pdf, page, name):
        said = f"Paid to Harold {name or 'Moore'} in May"
        pdf.attachments[file_name % (name or "claim") if "%s" in file_name else file_name] = pikepdf.AttachedFileSpec(
            pdf, make(said), **{k: v % said for k, v in spec.items()})
    return put


def small_pdf(text):
    buffer = io.BytesIO()
    c = canvas.Canvas(buffer, pagesize=(300, 200), invariant=1)
    c.setFont("Serif", 12)
    c.drawString(20, 150, text)
    c.save()
    return buffer.getvalue()


def small_docx(text):
    """The smallest file that Word opens."""
    buffer = io.BytesIO()
    kind = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"
    relation = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as z:
        for name, data in [
                ("[Content_Types].xml", '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" '
                 'ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
                 f'<Override PartName="/word/document.xml" ContentType="{kind}"/></Types>'),
                ("_rels/.rels", '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
                 f'<Relationship Id="r1" Type="{relation}" Target="word/document.xml"/></Relationships>'),
                ("word/document.xml", '<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r>'
                 f'<w:t>{text}</w:t></w:r></w:p></w:body></w:document>')]:
            z.writestr(zipfile.ZipInfo(name), data)
    return buffer.getvalue()


def thumbnail(task, secret):
    """The small picture of a page that some programs store. An area on the page has to go there too."""
    p = Page(task, secret)
    p.line(72, 640, "Seller: {Quigley}", "SerifBold", 40)
    p.filler()
    image = Image.new("L", (204, 264), 255)
    font = ImageFont.truetype(str(FONTS / "LiberationSerif-Bold.ttf"), 14)
    pen = ImageDraw.Draw(image)
    pen.text((24, 39), "Seller:", 0, font=font)
    if secret:
        pen.text((73, 39), SECRET, 0, font=font)
    task.pictures.append({"size": [204, 264], "box": [72, 38, 126, 56]})
    pdf = p.pdf()
    pdf.pages[0].obj.Thumb = pdf.make_indirect(image_stream(pdf, image, False))
    return pdf


def tag_in_content(pdf, page, name):
    """Text for screen readers between the drawing commands, not in the list of tags."""
    text = f"(Claim of {name})" if name else "(Claim)"
    page.Contents = pdf.make_stream(page.Contents.read_bytes() + f"\n/Span <</ActualText {text}>> BDC 72 300 40 1 re f EMC\n".encode())


def private_data(pdf, page, name):
    page.PieceInfo = Dictionary(DrawingProgram=Dictionary(LastModified=String("D:20260101000000Z"), Private=Dictionary(
        Draft=pdf.make_stream(f"undo: typed 'Harold {name}'".encode() if name else b"undo: nothing"))))


def field_script(pdf, page, name):
    code = f'if (event.value == "{name}") app.beep();' if name else "app.beep();"
    field = annotation(pdf, page, Subtype=Name.Widget, FT=Name.Tx, T=String("town"), V=String("Portland"), Rect=Array([72, 300, 200, 316]),
                       F=4, AA=Dictionary(K=Dictionary(S=Name.JavaScript, JS=pdf.make_stream(code.encode()))))
    pdf.Root.AcroForm = Dictionary(Fields=Array([field]), DA=String("/Helv 0 Tf 0 g"))


def destination(pdf, page, name):
    target = f"claim-{name}" if name else "claim"
    pdf.Root.Names = Dictionary(Dests=Dictionary(Names=Array([String(target), Array([page, Name.Fit])])))
    annotation(pdf, page, Subtype=Name.Link, Rect=Array([72, 200, 200, 214]), Border=Array([0, 0, 0]),
               A=Dictionary(S=Name.GoTo, D=String(target)))


def field_choices(pdf, page, name):
    """A list to choose from. The name is one of the choices and not the one that is chosen."""
    choices = [String("Moore"), String("Grady")] + ([String(name)] if name else [])
    field = annotation(pdf, page, Subtype=Name.Widget, FT=Name.Ch, Ff=1 << 17, T=String("buyer"), V=String("Moore"), Opt=Array(choices),
                       Rect=Array([72, 300, 200, 316]), F=4)
    pdf.Root.AcroForm = Dictionary(Fields=Array([field]), DA=String("/Helv 0 Tf 0 g"))


def xfa_form(pdf, page, name):
    xml = ('<xdp:xdp xmlns:xdp="http://ns.adobe.com/xdp/"><xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/"><xfa:data>'
           f"<form><buyer>{name or 'Moore'}</buyer></form></xfa:data></xfa:datasets></xdp:xdp>")
    field = annotation(pdf, page, Subtype=Name.Widget, FT=Name.Tx, T=String("town"), V=String("Portland"), Rect=Array([72, 300, 200, 316]), F=4)
    pdf.Root.AcroForm = Dictionary(Fields=Array([field]), XFA=pdf.make_stream(xml.encode()), DA=String("/Helv 0 Tf 0 g"))


def bookmark_address(pdf, page, name):
    with pdf.open_outline() as outline:
        outline.root.append(pikepdf.OutlineItem("The claim", action=Dictionary(
            S=Name.URI, URI=String(f"https://www.example.org/claims/{name or 'all'}.html"))))


def append_unused(data, name):
    """Leave two objects in the file that nothing uses: an entry and a piece of a page."""
    if name:
        text = f"BT /F1 12 Tf 72 700 Td (Paid to Harold {name}) Tj ET"
        objects = [f"<< /Note (Ask Harold {name}) >>".encode(), f"<< /Length {len(text)} >>\nstream\n{text}\nendstream".encode()]
        return add_objects(data, objects, listed=True)
    return data


def append_leftover(data, name):
    """Bytes of an object that was deleted: no list of objects names it any more."""
    return add_objects(data, [f"<< /Note (Ask Harold {name}) >>".encode()], listed=False) if name else data


def add_objects(data, objects, listed):
    """Write objects before the file's list of objects, and correct the list."""
    start = int(data[data.rindex(b"startxref") + 9:].split()[0])
    table = re.match(rb"xref\s+0 (\d+)\s+((?:\d{10} \d{5} [nf]\s*?\r?\n)+)(trailer.*)", data[start:], re.S)
    count, entries, rest = int(table[1]), table[2], table[3]
    body = b""
    for i, value in enumerate(objects):
        if listed:
            entries += b"%010d 00000 n \n" % (start + len(body))
        body += b"%d 0 obj\n" % (count + i) + value + b"\nendobj\n"
    if listed:
        count += len(objects)
        rest = re.sub(rb"/Size \d+", b"/Size %d" % count, rest)
    rest = re.sub(rb"startxref\s+\d+", b"startxref\n%d" % (start + len(body)), rest)
    return data[:start] + body + b"xref\n0 %d\n" % count + entries + rest


# What is done to the finished file: it can't be said with a PDF library, which writes only clean files.
AFTERWARDS = {"earlier-version": lambda data, name: append_version(data), "unused": append_unused, "leftover": append_leftover}

# id, group, about, modes, builder
DOCUMENTS = [
    ("contract", "text", "A contract with embedded fonts", "word area", contract),
    ("standard-fonts", "text", "Fonts that are not in the file", "word area", standard_fonts),
    ("kerned", "text", "A word drawn in pieces", "word area", kerned),
    ("single-letters", "text", "Letters placed one by one", "word area", single_letters),
    ("rotated", "text", "A turned page with a line running up", "word area", rotated),
    ("line-break", "text", "A name over two lines, and one split by a hyphen", "word", line_break),
    ("dense-table", "text", "A table with tight rows and lines", "word area", dense_table),
    ("letterhead", "text", "Text in a drawing that pages share", "word area", drawn_through_form),
    ("languages", "text", "Polish, Russian and French names", "word", languages),
    ("hebrew", "text", "A Hebrew name, right to left", "word", hebrew),
    ("names", "text", "Twelve names of different width", "word", names),
    ("libreoffice", "text", "A letter from LibreOffice", "word area", from_libreoffice),
    ("chrome", "text", "A page printed by Chrome", "word area", from_chrome),
    ("scan", "pictures", "A scan with searchable text", "word area", lambda t, s: scan(t, s, False)),
    ("scan-jpeg", "pictures", "The same scan as JPEG", "word area", lambda t, s: scan(t, s, True)),
    ("picture", "pictures", "Part of a picture", "area", lambda t, s: picture_page(t, s, False)),
    ("picture-jpeg", "pictures", "Part of a JPEG picture", "area", lambda t, s: picture_page(t, s, True)),
    ("signature-picture", "pictures", "A signature kept in a picture's transparency", "area", soft_mask),
    ("inline-picture", "pictures", "A picture written into the page itself", "area", inline_image),
    ("outlined", "pictures", "A word turned into shapes", "area", outlined),
    ("signature-lines", "pictures", "A signature drawn as a line", "area", signature_lines),
    ("links", "rest of the file", "Web and mail addresses", "word", links),
    ("link", "rest of the file", "A link under the area", "area", link_under_area),
    ("properties", "rest of the file", "Title, metadata and a bookmark", "word", properties),
    ("comments", "rest of the file", "Comments and their author", "word", comments),
    ("comment", "rest of the file", "A text box comment under the area", "area", comment_under_area),
    ("form", "rest of the file", "A filled in form field", "word area", form_field),
    ("tags", "rest of the file", "Tags for screen readers", "word area", tagged),
    ("attachment", "rest of the file", "An attached table", "word", attachment),
    ("scripts", "rest of the file", "A script and an internal name", "word", scripts),
    ("earlier-version", "rest of the file", "An earlier version still in the file", "word", earlier_version),
    ("hidden-text", "rest of the file", "White, covered, off-page and switched-off text", "word", hidden_text),
    ("field-choices", "rest of the file", "A choice in a list that is not chosen", "word", one_entry(field_choices)),
    ("xfa", "rest of the file", "The XML of an XFA form", "word", one_entry(xfa_form)),
    ("bookmark-address", "rest of the file", "The web address of a bookmark", "word", one_entry(bookmark_address)),
    ("info", "rest of the file", "A document property with a name of its own", "word", one_entry(info_entry)),
    ("metadata", "rest of the file", "The author in the XMP metadata only", "word", one_entry(metadata_entry)),
    ("page-label", "rest of the file", "The prefix of the page numbers", "word", one_entry(page_label)),
    ("layer-name", "rest of the file", "The name of a layer", "word", one_entry(layer_name)),
    ("photo-caption", "rest of the file", "A caption inside a JPEG file", "word", one_entry(photo_caption)),
    ("invisible-text", "rest of the file", "Text drawn as invisible", "word", one_entry(more_text(b"BT 3 Tr /Hid 12 Tf 72 250 Td %s ET"))),
    ("clipped-text", "rest of the file", "Text outside its clipping frame", "word",
     one_entry(more_text(b"q 72 100 50 10 re W n BT /Hid 12 Tf 72 250 Td %s ET Q"))),
    ("attached-name", "rest of the file", "The name of an attached file", "word", one_entry(attached("%s.txt", lambda text: b"Nothing here."))),
    ("attached-description", "rest of the file", "The description of an attached file", "word",
     one_entry(attached("claim.txt", lambda text: b"Nothing here.", description="%s"))),
    ("attached-pdf", "rest of the file", "An attached PDF", "word", one_entry(attached("claim.pdf", small_pdf))),
    ("attached-docx", "rest of the file", "An attached Word document", "word", one_entry(attached("claim.docx", small_docx))),
    ("thumbnail", "rest of the file", "The small stored picture of the page", "area", thumbnail),
    ("tag-in-content", "rest of the file", "Text for screen readers between the drawing commands", "word", one_entry(tag_in_content)),
    ("private-data", "rest of the file", "What a drawing program stored for itself", "word", one_entry(private_data)),
    ("field-script", "rest of the file", "The script of a form field", "word", one_entry(field_script)),
    ("destination", "rest of the file", "The internal name that a link jumps to", "word", one_entry(destination)),
    ("unused", "rest of the file", "Objects that nothing uses", "word", visible),
    ("leftover", "rest of the file", "Bytes of a deleted object", "word", visible),
]
TERMS = {"line-break": ["Harold Quigley"], "languages": ["Łukasiewicz", "Шевченко", "Lefèvre"], "hebrew": ["אברמוביץ"],
         "names": SURNAMES}

# How many times each document holds the secret, and in which place of tests/leak-locations.tsv, counted by hand from the
# code above. score.py has to find exactly these in the untouched files, or it says that its numbers can't be used.
# "document" is for both modes, "document-mode" for one. A document that is not here holds it once, as page text.
PLANTED = {
    "contract-word": "page.text 5", "standard-fonts-word": "page.text 3", "line-break": "page.text 2", "letterhead-word": "page.text 2",
    "languages": "page.text 3", "names": "page.text 12",
    "scan": "page.picture 1, hidden.text 1", "scan-jpeg": "page.picture 1, hidden.text 1", "picture": "page.picture 1",
    "picture-jpeg": "page.picture 1", "signature-picture": "page.picture 1", "inline-picture": "page.picture 1",
    "outlined": "page.drawing 1", "signature-lines": "page.drawing 1",
    "links": "page.text 1, link.address 2", "link": "page.text 1, link.address 1",
    "properties": "page.text 1, properties.info 1, properties.metadata 1, properties.bookmark 1",
    "comments": "page.text 1, comment.text 2, comment.author 1", "comment": "comment.text 1, comment.look 1",
    "form-word": "page.text 1, form.value 2, form.label 1, form.look 1", "form-area": "form.value 2, form.look 1",
    "tags": "page.text 1, structure.tag 3", "attachment": "page.text 1, hidden.attachment 1",
    "scripts": "page.text 1, structure.script 1, structure.destination 1", "earlier-version": "page.text 1, structure.earlier-version 1",
    "hidden-text": "page.text 1, hidden.text 4", "field-choices": "page.text 1, form.value 1", "xfa": "page.text 1, form.xfa 1",
    "bookmark-address": "page.text 1, link.address 1", "info": "page.text 1, properties.info 1",
    "metadata": "page.text 1, properties.metadata 1", "page-label": "page.text 1, properties.page-label 1",
    "layer-name": "page.text 1, properties.layer-name 1", "photo-caption": "page.text 1, properties.picture-metadata 1",
    "invisible-text": "page.text 1, hidden.text 1", "clipped-text": "page.text 1, hidden.text 1",
    "attached-name": "page.text 1, hidden.attachment 3", "attached-description": "page.text 1, hidden.attachment 1",
    "attached-pdf": "page.text 1, hidden.attachment 1", "attached-docx": "page.text 1, hidden.attachment 1",
    "thumbnail": "page.text 1, hidden.thumbnail 1", "tag-in-content": "page.text 1, structure.tag 1",
    "private-data": "page.text 1, structure.private-data 1", "field-script": "page.text 1, structure.script 1",
    "destination": "page.text 1, structure.destination 2", "unused": "page.text 1, structure.unused-object 2",
    "leftover": "page.text 1, structure.leftover-bytes 1",
}


def planted(name, mode):
    said = PLANTED.get(f"{name}-{mode}") or PLANTED.get(name) or "page.text 1"
    return {place: int(count) for place, count in (part.split() for part in said.split(", "))}


def make(folder):
    register_fonts()
    folder.mkdir(parents=True, exist_ok=True)
    for name in ("tasks", "clean"):
        shutil.rmtree(folder / name, ignore_errors=True)
        (folder / name).mkdir()
    tasks = []
    for name, group, about, modes, build in DOCUMENTS:
        for mode in modes.split():
            task = Task(f"{name}-{mode}", about, group, mode)
            try:
                pdf = build(task, True)
            except (OSError, ImportError, subprocess.SubprocessError) as error:
                print(f"left out {task.id}: {error}")
                continue
            save(pdf, folder / "tasks" / f"{task.id}.pdf", name, SECRET)
            clean = build(Task(task.id, about, group, mode), False)
            if clean is not None:
                save(clean, folder / "clean" / f"{task.id}.pdf", name, None)
            task.secrets = TERMS.get(name, [SECRET]) if name not in ("signature-lines",) else []
            if mode == "word":
                task.terms = TERMS.get(name, [SECRET])
            else:
                cover(task)
            tasks.append({k: rounded(v) for k, v in vars(task).items()} | {"planted": planted(name, mode)})
    (folder / "tasks.json").write_text(json.dumps({"tasks": tasks}, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"{len(tasks)} tasks in {folder}")


def save(pdf, path, name, secret):
    buffer = io.BytesIO()
    pdf.save(buffer, deterministic_id=True, object_stream_mode=pikepdf.ObjectStreamMode.disable)
    data = buffer.getvalue()
    path.write_bytes(AFTERWARDS[name](data, secret) if name in AFTERWARDS else data)


def rounded(v):
    if isinstance(v, float):
        return round(v, 2)
    if isinstance(v, list):
        return [rounded(x) for x in v]
    return {k: rounded(x) for k, x in v.items()} if isinstance(v, dict) else v


if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1].startswith("-"):
        sys.exit(__doc__)
    make(Path(sys.argv[1]).resolve())
