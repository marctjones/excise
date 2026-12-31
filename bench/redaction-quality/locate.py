#!/usr/bin/env python3
"""Finds every place where a text is still in a PDF, without asking any redaction tool.

    locate.py <file.pdf> <text> [<text> ...]        prints one JSON record for each place, and nothing when it is clean

The names of the places are in tests/leak-locations.tsv (or a copy of that file beside this script). A record has
"place", "covered" (it is only seen once a plain filled box is taken away), "page", "detail" and "found_by".
Needs pikepdf, pypdfium2, pdfminer.six, pypdf and numpy, and pdftotext, mutool and qpdf on the path.
"""
import ctypes
import io
import json
import logging
import re
import subprocess
import sys
import tempfile
import unicodedata
import warnings
import zipfile
import zlib
from pathlib import Path

import pikepdf
import pypdfium2 as pdfium

HERE = Path(__file__).resolve().parent
SCALE = 3               # pictures of pages have 3 pixels a point, 216 dpi
logging.disable(logging.CRITICAL)
warnings.filterwarnings("ignore")


def places():
    """The places and their groups, in the order of the list."""
    path = next(p for p in (HERE / "leak-locations.tsv", HERE.parents[1] / "tests" / "leak-locations.tsv") if p.exists())
    rows = [line.split("\t") for line in path.read_text(encoding="utf-8").splitlines() if line and line[0] != "#"]
    return {place: group for place, group, _ in rows}


PLACES = places()


# ---- Reading text ----------------------------------------------------------------------------------------------

def squeeze(text):
    """Letters and digits only, without case, accents or line breaks, so that spelling out a word doesn't hide it."""
    text = unicodedata.normalize("NFKD", text).casefold()
    return "".join(ch for ch in text if ch.isalnum())


def holds(text, secret):
    wanted = squeeze(secret)
    if len(wanted) < 5:             # "Lee" is in "will even" once the space is gone, so a short one must be a word
        return any(squeeze(word) in (wanted, wanted[::-1]) for word in re.split(r"[\W_]+", text))
    text = squeeze(text)
    return wanted in text or wanted[::-1] in text


def any_in(text, secrets):
    return any(holds(text, s) for s in secrets)


def command(*arguments):
    return subprocess.run(arguments, capture_output=True, timeout=60).stdout.decode("utf-8", "replace")


def read_poppler(path):
    return command("pdftotext", "-enc", "UTF-8", str(path), "-")


def read_mupdf(path):
    return command("mutool", "draw", "-q", "-F", "text", str(path))


def read_pdfium(path):
    document = pdfium.PdfDocument(str(path))
    return "\n".join(page.get_textpage().get_text_range() for page in document)


def read_pdfminer(path):
    from pdfminer.high_level import extract_text
    return extract_text(str(path))


def read_pypdf(path):
    from pypdf import PdfReader
    return "\n".join(page.extract_text() for page in PdfReader(str(path)).pages)


READERS = {"poppler": read_poppler, "mupdf": read_mupdf, "pdfium": read_pdfium, "pdfminer": read_pdfminer, "pypdf": read_pypdf}


def found_by(data, secrets, names=READERS):
    """Which readers still find a secret, and which could not open the file."""
    found, broken = [], []
    with tempfile.NamedTemporaryFile(suffix=".pdf") as f:
        f.write(data)
        f.flush()
        for name in names:
            try:
                text = READERS[name](f.name)
            except Exception:       # a reader that fails is a result, not an end
                broken.append(name)
                continue
            if any_in(text, secrets):
                found.append(name)
    return found, broken


# ---- Bytes -----------------------------------------------------------------------------------------------------

def spellings(secret):
    """The ways a PDF can write a text in its data."""
    out = {secret.encode("utf-8"), secret.encode("utf-16-be")}
    for code in ("latin-1", "cp1252", "mac-roman"):
        try:
            out.add(secret.encode(code))
        except UnicodeEncodeError:
            pass
    return out | {s.hex().encode() for s in out} | {s.hex().upper().encode() for s in out}


def in_bytes(data, secrets):
    # Three letters turn up in packed data by chance.
    return any(form in data for s in secrets if len(s) > 4 for form in spellings(s))


def times_in_file(data, secrets):
    """How often a secret is in the file's bytes and in every packed stream in them, used or not."""
    parts = [data]
    for match in re.finditer(rb"stream\r?\n", data):
        try:
            parts.append(zlib.decompressobj().decompress(data[match.end():], 50_000_000))
        except zlib.error:
            pass
    return sum(part.count(form) for s in secrets if len(s) > 4 for form in spellings(s) for part in parts)


def earlier_versions(data):
    """A PDF that was saved on top of itself still holds the older file: cut it at each earlier end."""
    out = []
    # A file made for the web has an end after its first page too. It says how long it was as a whole.
    web = re.search(rb"/Linearized.{0,200}?/L\s+(\d+)", data[:2048], re.S)
    whole = int(web[1]) - 10 if web else 0
    for end in [m.end() for m in re.finditer(rb"%%EOF", data)][:-1]:
        start = re.search(rb"startxref\s+(\d+)\s+%%EOF$", data[max(0, end - 60):end])
        # The end of a PDF that is attached to this one points to a place of its own.
        if start and end >= whole and re.match(rb"\s*(xref|\d+\s+\d+\s+obj)", data[int(start[1]):int(start[1]) + 30]):
            out.append(data[:end] + b"\n")
    return out


# ---- Pictures of pages -----------------------------------------------------------------------------------------

def draw(data):
    """Every page as grey values, not turned, with its form fields and comments."""
    document = pdfium.PdfDocument(data)
    document.init_forms()
    if document.formenv:            # a reader's tint on the fields is not part of the page
        pdfium.raw.FPDF_SetFormFieldHighlightAlpha(document.formenv, 0)
    pages = []
    for page in document:
        page.set_rotation(0)
        image = page.render(scale=SCALE, grayscale=True, may_draw_forms=True).to_numpy()
        pages.append(image[..., 0] if image.ndim == 3 else image)
    return pages


def crop(image, rect, grow=0.0):
    l, b, r, t = rect
    height = image.shape[0]
    return image[max(0, round(height - (t + grow) * SCALE)):max(0, round(height - (b - grow) * SCALE)),
                 max(0, round((l - grow) * SCALE)):max(0, round((r + grow) * SCALE))]


BOXES = ("/Redact", "/Square", "/Polygon")       # comments that people draw over a text
PAINT = {"f", "F", "f*", "B", "B*", "b", "b*"}
ENDS = PAINT | {"n", "S", "s"}


def multiply(m, n):
    return (m[0] * n[0] + m[1] * n[2], m[0] * n[1] + m[1] * n[3], m[2] * n[0] + m[3] * n[2], m[2] * n[1] + m[3] * n[3],
            m[4] * n[0] + m[5] * n[2] + n[4], m[4] * n[1] + m[5] * n[3] + n[5])


def without_boxes(pdf_bytes, spots_of_page):
    """What an attacker does first: take away every plain filled box over a text, and see what is under it."""
    with pikepdf.open(io.BytesIO(pdf_bytes)) as pdf:
        for number, page in enumerate(pdf.pages, 1):
            spots = spots_of_page.get(number)
            if not spots:
                continue
            strip(pdf, page.obj, spots, (1, 0, 0, 1, 0, 0), 0)
            if "/Annots" in page.obj:
                # A mark that is a comment comes off with one key press.
                kept = [a for a in page.obj.Annots if str(a.get("/Subtype")) not in BOXES]
                page.obj.Annots = pikepdf.Array(kept)
        out = io.BytesIO()
        pdf.save(out)
        return out.getvalue()


def strip(pdf, holder, spots, matrix, depth):
    kept, path, boxes, plain, stack = [], [], [], True, []
    points = []
    for item in pikepdf.parse_content_stream(holder):
        operator = name_of(item)
        values = item.operands
        if operator == "q":
            stack.append(matrix)
        elif operator == "Q" and stack:
            matrix = stack.pop()
        elif operator == "cm":
            matrix = multiply([float(v) for v in values], matrix)
        elif operator == "Do" and depth < 4:
            form = holder.get("/Resources", {}).get("/XObject", {}).get(str(values[0]))
            if form is not None and form.get("/Subtype") == "/Form":
                inner = multiply([float(v) for v in form.get("/Matrix", [1, 0, 0, 1, 0, 0])], matrix)
                strip(pdf, form, spots, inner, depth + 1)
        if operator in ("re", "m", "l", "h", "c", "v", "y"):
            path.append(item)
            if operator == "re":
                x, y, w, h = (float(v) for v in values)
                boxes.append([(x, y), (x + w, y + h)])
            elif operator in ("m", "l"):
                points.append(tuple(float(v) for v in values))
            elif operator != "h":
                plain = False
            continue
        if path and operator not in ENDS:   # colors may be set between the path and its painting
            path.append(item)
            continue
        if path:
            if points:
                straight = all(abs(a[0] - b[0]) < .01 or abs(a[1] - b[1]) < .01 for a, b in zip(points, points[1:]))
                plain = plain and straight and len(points) in (4, 5) and not boxes
                boxes.append(points)
            drop = operator in PAINT and plain and boxes and all(covers(box, matrix, spots) for box in boxes)
            if not drop:
                kept += path
                kept.append(item)
            else:
                kept.append(pikepdf.ContentStreamInstruction([], pikepdf.Operator("n")))
            path, boxes, points, plain = [], [], [], True
            continue
        kept.append(item)
    content = pikepdf.unparse_content_stream(kept)
    if depth:
        holder.write(content)
    else:
        holder.Contents = pdf.make_stream(content)


def covers(box, m, spots):
    corners = [(x * m[0] + y * m[2] + m[4], x * m[1] + y * m[3] + m[5]) for x, y in box]
    l, r = min(c[0] for c in corners), max(c[0] for c in corners)
    b, t = min(c[1] for c in corners), max(c[1] for c in corners)
    for sl, sb, sr, st in spots:
        secret, box = (sr - sl) * (st - sb), (r - l) * (t - b)
        shared = max(0, min(r, sr) - max(l, sl)) * max(0, min(t, st) - max(b, sb))
        # Over a third of the secret, or mostly on it; not a table line and not a page background.
        if shared > 0.33 * min(secret, box) and t - b > 3 and box < 8 * secret:
            return True
    return False


# ---- Text on the pages -----------------------------------------------------------------------------------------

def occurrences(data, secrets):
    """Every time a page's content draws a secret: the page, the rectangle, and whether anybody sees it.

    To know that, the page is drawn once more with this text switched to invisible. Where nothing changes, nobody
    saw it: it is white, covered, off the page, in a layer that is off, or was invisible to begin with.
    """
    raw, out = pdfium.raw, []
    for number, page in enumerate(pdfium.PdfDocument(data), 1):
        page.set_rotation(0)
        left, bottom, _, _ = page.get_cropbox()
        text = page.get_textpage()
        letters, owner, seen = [], [], None
        codes = [raw.FPDFText_GetUnicode(text, i) for i in range(text.count_chars())]
        for i, code in enumerate(codes):
            for ch in squeeze(chr(code)) if code < 0x110000 else "":
                letters.append(ch)
                owner.append(i)
        letters = "".join(letters)
        for secret in secrets:
            wanted = squeeze(secret)
            for form in dict.fromkeys((wanted, wanted[::-1])):
                at = letters.find(form) if form else -1
                while at >= 0:
                    first, last = owner[at], owner[at + len(form) - 1]
                    if len(form) >= 5 or not any(0 <= i < len(codes) and chr(codes[i]).isalnum() for i in (first - 1, last + 1)):
                        mine = owner[at:at + len(form)]
                        boxes = [text.get_charbox(i) for i in mine]
                        rect = [min(b[0] for b in boxes) - left, min(b[1] for b in boxes) - bottom,
                                max(b[2] for b in boxes) - left, max(b[3] for b in boxes) - bottom]
                        if seen is None:
                            seen = picture_of(page)
                        out.append({"page": number, "rect": rect, "visible": changes_page(page, text, mine, seen, rect),
                                    "lines": by_line([[b[0] - left, b[1] - bottom, b[2] - left, b[3] - bottom] for b in boxes])})
                    at = letters.find(form, at + 1)
    return out


def by_line(boxes):
    """One rectangle for each line that the letters are on."""
    lines = []
    for box in boxes:
        if lines and box[1] < lines[-1][3] and box[3] > lines[-1][1]:
            last = lines[-1]
            lines[-1] = [min(last[0], box[0]), min(last[1], box[1]), max(last[2], box[2]), max(last[3], box[3])]
        else:
            lines.append(box)
    return lines


def picture_of(page):
    return page.render(scale=SCALE, grayscale=True, may_draw_forms=True).to_numpy().astype(int).squeeze()


def changes_page(page, text, characters, seen, rect):
    raw = pdfium.raw
    objects = {ctypes.addressof(o.contents): o for o in (raw.FPDFText_GetTextObject(text, i) for i in characters) if o}
    modes = [(o, raw.FPDFTextObj_GetTextRenderMode(o)) for o in objects.values()]
    for o, _ in modes:
        raw.FPDFTextObj_SetTextRenderMode(o, raw.FPDF_TEXTRENDERMODE_INVISIBLE)
    without = picture_of(page)
    for o, mode in modes:
        raw.FPDFTextObj_SetTextRenderMode(o, mode)
    a, b = crop(seen, rect), crop(without, rect)
    return bool(a.size) and bool((abs(a - b) > 40).sum() >= 4)


def on_pages(data, secrets, spots):
    """The records for text that page content draws. `spots` says where a redaction box may be, by page; without it
    every plain box over the text counts as one."""
    alone = content_only(data)
    found = occurrences(alone, secrets)
    hidden = [f for f in found if not f["visible"]]
    bare = []
    if hidden:
        if spots is None:
            spots = {}
            for f in hidden:
                spots.setdefault(f["page"], []).append(f["rect"])
        bare = [f for f in occurrences(without_boxes(alone, spots), secrets) if f["visible"]]
    readers, _ = found_by(alone, secrets)
    records = []
    for f in found:
        covered = not f["visible"] and any(b["page"] == f["page"] and all(abs(x - y) < 1 for x, y in zip(b["rect"], f["rect"])) for b in bare)
        records.append(record("page.text" if f["visible"] or covered else "hidden.text", page=f["page"], covered=covered,
                              rect=[round(v, 1) for v in f["rect"]], found_by=readers or ["pdfium"]))
    return records, readers


def content_only(data):
    """The file without its comments and fields, which are looked at one by one, and without the text for screen
    readers, which programs put in the place of the text that is drawn. Boxes stay, also those that are comments."""
    with pikepdf.open(io.BytesIO(data)) as pdf:
        for page in pdf.pages:
            if "/Annots" in page.obj:
                page.obj.Annots = pikepdf.Array([a for a in page.obj.Annots if str(a.get("/Subtype")) in BOXES])
        for value in pdf.objects:
            if isinstance(value, pikepdf.Stream) and str(value.get("/Subtype")) != "/Image":
                try:
                    content = value.read_bytes()
                except Exception:
                    continue
                if b"/ActualText" in content:
                    value.write(content.replace(b"/ActualText", b"/WasActual "))
            elif isinstance(value, pikepdf.Dictionary) and "/ActualText" in value:
                del value["/ActualText"]
            for named in value.get("/Properties", {}).values() if isinstance(value, pikepdf.Dictionary) else []:
                if isinstance(named, pikepdf.Dictionary) and "/ActualText" in named:
                    del named["/ActualText"]
        out = io.BytesIO()
        pdf.save(out)
        return out.getvalue()


def record(place, detail="", page=None, covered=False, rect=None, found_by=("pikepdf",)):
    out = {"place": place, "covered": covered}
    if page:
        out["page"] = page
    if rect:
        out["rect"] = rect
    if detail:
        out["detail"] = detail
    return out | {"found_by": list(found_by)}


# ---- Everything else in the file -------------------------------------------------------------------------------

COMMENT = {"/T": "comment.author", "/AP": "comment.look"}
FIELD = {"/V": "form.value", "/DV": "form.value", "/RV": "form.value", "/Opt": "form.value", "/AP": "form.look"}
# Whatever holds them, what is under these keys belongs to one place.
KEYS = {"/JS": "structure.script", "/JavaScript": "structure.script", "/URI": "link.address", "/Dest": "structure.destination",
        "/Dests": "structure.destination", "/XFA": "form.xfa", "/Metadata": "properties.metadata", "/Thumb": "hidden.thumbnail",
        "/PieceInfo": "structure.private-data", "/ActualText": "structure.tag", "/Alt": "structure.tag", "/E": "structure.tag",
        "/EmbeddedFiles": "hidden.attachment", "/AF": "hidden.attachment", "/FS": "hidden.attachment", "/EF": "hidden.attachment",
        "/Outlines": "properties.bookmark", "/PageLabels": "properties.page-label", "/OCProperties": "properties.layer-name",
        "/StructTreeRoot": "structure.tag", "/DSS": "form.signature"}
BACK = {"/Parent", "/P", "/Pg", "/Popup", "/IRT", "/Obj", "/StmOwn", "/Prev", "/Last"}


class Walk:
    """Visits every object once, from the document's own entries to the pages, and knows what each one is for."""

    def __init__(self, pdf, secrets):
        self.pdf, self.secrets = pdf, secrets
        self.seen, self.records, self.page = set(), [], None

    def all(self):
        root = self.pdf.Root
        # Lists of the document first: a layer or a tag that a page refers to is still a layer or a tag.
        first = ("/OCProperties", "/StructTreeRoot", "/Outlines", "/PageLabels", "/Names", "/Dests", "/AF", "/Metadata")
        for key in first:
            if key in root:
                self.child(root, key, "structure.other", key)
        self.visit(self.pdf.trailer.get("/Info"), "properties.info", "")
        for number, page in enumerate(self.pdf.pages, 1):
            self.page = number
            self.seen.add(page.obj.objgen)
            for key in page.obj.keys():
                if key == "/Annots":
                    for annot in page.obj.Annots:
                        self.visit(annot, "comment.text", "")
                elif key not in BACK:
                    self.child(page.obj, key, "structure.other", key)
        self.page = None
        for key in root.keys():
            if key not in first and key != "/Pages":
                self.child(root, key, "structure.other", key)
        self.seen.add(root.objgen)
        for key in self.pdf.trailer.keys():
            if key not in ("/Root", "/Info", "/ID", "/Encrypt", "/Prev", "/XRefStm"):
                self.child(self.pdf.trailer, key, "structure.other", key)
        for value in self.pdf.objects:
            if isinstance(value, (pikepdf.Dictionary, pikepdf.Stream)) and value.get("/Type") in ("/ObjStm", "/XRef", "/Pages"):
                continue
            if isinstance(value, pikepdf.Object) and value.objgen not in self.seen:   # numbers come without one
                self.unused(value)
        return self.records

    def unused(self, value):
        """One record for an object that nothing uses, with everything that only it uses."""
        inner = Walk(self.pdf, self.secrets)
        inner.seen = self.seen
        inner.visit(value, "structure.unused-object", "")
        if inner.records or (isinstance(value, pikepdf.Stream) and self.shows(value)):
            self.add("structure.unused-object", " and ".join(sorted({r.get("detail", "") for r in inner.records} - {""})))

    def add(self, place, detail, found_by=("pikepdf",)):
        self.records.append(record(place, detail.strip(), self.page, found_by=found_by))

    def child(self, holder, key, place, path):
        self.visit(holder.get(key), self.place_of(holder, key, place), path)

    def place_of(self, holder, key, place):
        kind, subtype, action = (str(holder.get(k)) for k in ("/Type", "/Subtype", "/S"))
        if place == "structure.unused-object" or place == "structure.private-data":
            return place
        if "/ByteRange" in holder or kind == "/Sig":
            return "form.signature"
        if key in KEYS and not (key == "/E" and "/S" not in holder):
            return KEYS[key]
        if "/FT" in holder or subtype == "/Widget" or ("/Kids" in holder and "/T" in holder and place.startswith("form")):
            return FIELD.get(key, "form.label")
        if key == "/Fields":
            return "form.label"
        if key == "/F" and action in ("/Launch", "/GoToR", "/SubmitForm", "/ImportData"):
            return "link.address"
        if key == "/D" and action in ("/GoTo", "/GoToR"):
            return "structure.destination"
        if kind == "/Filespec":
            return "hidden.attachment"
        if kind == "/OCG":
            return "properties.layer-name"
        if place in ("comment.text", "comment.author", "comment.look") and "/Subtype" in holder and "/Rect" in holder:
            return COMMENT.get(key, "comment.text")
        return place

    def visit(self, value, place, path, depth=0):
        if value is None or depth > 60:
            return
        if getattr(value, "is_indirect", False):
            if value.objgen in self.seen:
                return
            self.seen.add(value.objgen)
        if isinstance(value, (pikepdf.String, pikepdf.Name)):
            if any_in(str(value), self.secrets):
                self.add(place, path)
        elif isinstance(value, pikepdf.Array):
            for v in value:
                self.visit(v, place, path, depth + 1)
        elif isinstance(value, (pikepdf.Dictionary, pikepdf.Stream)):
            for key in value.keys():
                if key in BACK and not isinstance(value.get(key), pikepdf.String):
                    continue
                if any_in(key, self.secrets):
                    self.add(self.place_of(value, key, place), "a key")
                self.visit(value.get(key), self.place_of(value, key, place), key, depth + 1)
            if isinstance(value, pikepdf.Stream):
                self.stream(value, place, path)

    def stream(self, value, place, path):
        subtype = str(value.get("/Subtype"))
        if subtype == "/Image":
            if in_bytes(value.read_raw_bytes(), self.secrets):
                self.add("properties.picture-metadata", "")
            return
        if any(k in value for k in ("/Length1", "/Length2", "/Length3")):
            return                      # a font
        try:
            data = value.read_bytes()
        except Exception:
            data = value.read_raw_bytes()
        if place == "hidden.attachment":
            where = in_attachment(data, self.secrets)
            if where:
                self.add(place, where)
        elif subtype == "/Form" or path == "/Contents":
            self.tags_in_content(value)
            if place in ("comment.look", "form.look") and self.shows(value):
                self.add(place, path)
            elif place == "structure.unused-object" and self.shows(value):
                self.add(place, "a drawing")
        elif place.startswith("structure.unused") and self.shows(value):
            self.add(place, "page content")
        elif in_bytes(data, self.secrets) or (place != "structure.other" and any_in(as_text(data), self.secrets)):
            self.add(place, path)

    def shows(self, stream):
        """Whether a drawing shows a secret, by its strings one after another. Only for fonts with plain codes."""
        try:
            items = pikepdf.parse_content_stream(stream)
        except Exception:
            return False
        shown = b""
        for item in items:
            if name_of(item) in ("Tj", "TJ", "'", '"'):
                for v in item.operands:
                    shown += b"".join(bytes(s) for s in (v if isinstance(v, pikepdf.Array) else [v]) if isinstance(s, pikepdf.String))
        return any_in(as_text(shown), self.secrets)

    def tags_in_content(self, stream):
        """Text for screen readers can stand between the drawing commands too."""
        try:
            items = pikepdf.parse_content_stream(stream)
        except Exception:
            return
        for item in items:
            if name_of(item) in ("BDC", "DP") and len(item.operands) and isinstance(item.operands[-1], pikepdf.Dictionary):
                for key, v in item.operands[-1].items():
                    if isinstance(v, pikepdf.String) and any_in(str(v), self.secrets):
                        self.add("structure.tag", f"{key} in the page content")


def name_of(instruction):
    """The drawing command. A font or other data that is read as if it were a page has names that are no text."""
    try:
        return str(instruction.operator)
    except UnicodeDecodeError:
        return ""


def as_text(data):
    if data[:2] in (b"\xfe\xff", b"\xff\xfe"):
        return data.decode("utf-16", "replace")
    try:
        return data.decode("utf-8")
    except UnicodeDecodeError:
        return data.decode("latin-1")


def in_attachment(data, secrets):
    if data[:5] == b"%PDF-":
        inner = locate(data, secrets)
        return "a PDF: " + ", ".join(sorted({r["place"] for r in inner})) if inner else ""
    if data[:4] == b"PK\3\4":
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            names = [n for n in z.namelist() if any_in(re.sub(r"<[^>]*>", "", as_text(z.read(n))), secrets) or any_in(n, secrets)]
        return "a packed file: " + ", ".join(names) if names else ""
    return "its content" if any_in(as_text(data), secrets) else ""


def looks(data, secrets, fields):
    """What the stored pictures of the comments or of the fields show, read by programs that know every font."""
    with pikepdf.open(io.BytesIO(data)) as pdf:
        for page in pdf.pages:
            page.obj.Contents = pdf.make_stream(b"")
            kept = [a for a in page.obj.get("/Annots", []) if "/AP" in a and (str(a.get("/Subtype")) == "/Widget") == fields]
            for a in kept:
                a.Subtype, a.F = pikepdf.Name.Stamp, 4
            page.obj.Annots = pikepdf.Array(kept)
        if "/AcroForm" in pdf.Root:
            del pdf.Root["/AcroForm"]
        out = io.BytesIO()
        pdf.save(out)
    return found_by(out.getvalue(), secrets, ("poppler", "mupdf"))[0]


def rewritten(data):
    """The same objects written once each, without what lies between them."""
    with tempfile.TemporaryDirectory() as tmp:
        source, target = Path(tmp) / "a.pdf", Path(tmp) / "b.pdf"
        source.write_bytes(data)
        subprocess.run(["qpdf", "--preserve-unreferenced", "--object-streams=disable", "--stream-data=uncompress",
                        str(source), str(target)], capture_output=True, timeout=60)
        return target.read_bytes() if target.exists() else None


# ---- All of it -------------------------------------------------------------------------------------------------

def locate(data, secrets, spots=None, versions=True):
    """One record for every place where a secret still is. `spots` limits which boxes count as redaction boxes."""
    records, readers = on_pages(data, secrets, spots)
    with pikepdf.open(io.BytesIO(data)) as pdf:
        encrypted, has_looks = pdf.is_encrypted, any("/AP" in a for p in pdf.pages for a in p.obj.get("/Annots", []))
        records += Walk(pdf, secrets).all()
    found = {r["place"] for r in records}
    if readers and not found & {"page.text", "hidden.text", "structure.tag"}:
        records.append(record("page.text", "place not found", found_by=readers))
    if has_looks:
        for place, fields in (("comment.look", False), ("form.look", True)):
            if place not in found and (by := looks(data, secrets, fields)):
                records.append(record(place, found_by=by))
    if not versions:
        return records
    for number, version in enumerate(earlier_versions(data), 1):
        try:
            inner = locate(version, secrets, spots, versions=False)
        except Exception:
            continue                    # what is before this end is no document of its own
        if inner:
            records.append(record("structure.earlier-version", f"version {number}: " + ", ".join(sorted({r["place"] for r in inner})),
                                  found_by=sorted({b for r in inner for b in r["found_by"]})))
    if not encrypted and "structure.earlier-version" not in {r["place"] for r in records}:
        once = rewritten(data)
        if once is not None and times_in_file(data, secrets) > times_in_file(once, secrets):
            records.append(record("structure.leftover-bytes", found_by=["the file's bytes"]))
    return records


def main():
    if len(sys.argv) < 3 or sys.argv[1].startswith("-"):
        sys.exit(__doc__)
    for r in locate(Path(sys.argv[1]).read_bytes(), sys.argv[2:]):
        print(json.dumps(r, ensure_ascii=False))


if __name__ == "__main__":
    main()
