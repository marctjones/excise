#!/usr/bin/env python3
"""Scores redacted files without asking any redaction tool. README.md says what each column means.

    score.py <folder> [--tools excise,itext,...] [--unredact]

Reads <folder>/outputs/<tool>/<task>.pdf and writes <folder>/scores.json and <folder>/report.md.
--unredact also lets `excise unredact` attack every file, as one attacker more. It never decides a score.
"""
import argparse
import hashlib
import io
import json
import logging
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unicodedata
import warnings
import zlib
from collections import Counter
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np
import pikepdf
import pypdfium2 as pdfium
from fontTools.pens.recordingPen import RecordingPen
from fontTools.ttLib import TTFont

HERE = Path(__file__).resolve().parent
SCALE = 3               # pictures of pages have 3 pixels a point, 216 dpi
INK_LEFT = 0.10         # more of the secret's ink than this counts as a leak
MOVED = 0.10            # points; a gap that differs less from the original is the same gap
logging.disable(logging.CRITICAL)
warnings.filterwarnings("ignore")


# ---- Reading text ----------------------------------------------------------------------------------------------

def squeeze(text):
    """Letters and digits only, without case, accents or line breaks, so that spelling out a word doesn't hide it."""
    text = unicodedata.normalize("NFKD", text).casefold()
    return "".join(ch for ch in text if ch.isalnum())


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


def holds(text, secret):
    wanted = squeeze(secret)
    if len(wanted) < 5:             # "Lee" is in "will even" once the space is gone, so a short one must be a word
        return any(squeeze(word) in (wanted, wanted[::-1]) for word in re.split(r"[\W_]+", text))
    text = squeeze(text)
    return wanted in text or wanted[::-1] in text


def found_by(path, secrets):
    """Which readers still find a secret, and which could not open the file."""
    found, broken = [], []
    for name, read in READERS.items():
        try:
            text = read(path)
        except Exception:           # a reader that fails is a result, not an end
            broken.append(name)
            continue
        if any(holds(text, s) for s in secrets):
            found.append(name)
    return found, broken


# ---- The file's own data ---------------------------------------------------------------------------------------

def spellings(secret):
    """The ways a PDF can write a text in its data."""
    out = {secret.encode("utf-8"), secret.encode("utf-16-be")}
    for code in ("latin-1", "cp1252", "mac-roman"):
        try:
            out.add(secret.encode(code))
        except UnicodeEncodeError:
            pass
    return out | {s.hex().encode() for s in out} | {s.hex().upper().encode() for s in out}


def all_data(data):
    """The file's bytes and every packed stream in them, also those that nothing uses any more."""
    parts = [data]
    for match in re.finditer(rb"stream\r?\n", data):
        try:
            parts.append(zlib.decompressobj().decompress(data[match.end():], 50_000_000))
        except zlib.error:
            pass
    return parts


def in_data(parts, secrets):
    # Three letters turn up in packed data by chance.
    return any(form in part for s in secrets if len(s) > 4 for form in spellings(s) for part in parts)


def in_objects(pdf, secrets):
    """Text values, read as text: a value can be written with escapes that a search of the bytes misses."""
    def walk(value, depth=0):
        if isinstance(value, pikepdf.String):
            return any(holds(str(value), s) for s in secrets)
        if isinstance(value, pikepdf.Name):
            return any(holds(str(value), s) for s in secrets)
        if depth > 40 or (depth and getattr(value, "is_indirect", False)):
            return False
        if isinstance(value, pikepdf.Array):
            return any(walk(v, depth + 1) for v in value)
        if isinstance(value, (pikepdf.Dictionary, pikepdf.Stream)):
            return any(walk(value.get(k), depth + 1) for k in value.keys())
        return False
    return any(walk(value) for value in pdf.objects)


def earlier_versions(data):
    """A PDF that was saved on top of itself still holds the older file: cut it at each earlier end."""
    ends = [m.end() for m in re.finditer(rb"%%EOF", data)][:-1]
    return [data[:end] + b"\n" for end in ends]


def in_earlier_version(data, secrets):
    for version in earlier_versions(data):
        with tempfile.NamedTemporaryFile(suffix=".pdf") as f:
            f.write(version)
            f.flush()
            if any(holds(read_poppler(f.name), s) for s in secrets):
                return True
    return False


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


def ink_left(before, after, clean=None):
    """How much of the secret's shape can still be seen: 1 all of it, 0 nothing, also when the place is all black.

    It is the share of the secret's dark points that are still dark, less the share of the light points around
    them that are dark now. A solid box makes both the same and so scores 0. With a clean picture, only points that
    are dark because of the secret count, and not a table line or the row above.
    """
    if before.shape != after.shape or before.size == 0:
        return 0.0
    middle = (float(before.min()) + float(before.max())) / 2
    ink = before < middle
    if not ink.any() or ink.all() or before.max() - before.min() < 40:
        return 0.0
    paper = ~ink
    if clean is not None and clean.shape == before.shape:
        ink = ink & (clean >= middle)
        if not ink.any():
            return 0.0
    dark = after < max(middle, 1)
    return max(0.0, float(dark[ink].mean() - dark[paper].mean()))


PAINT = {"f", "F", "f*", "B", "B*", "b", "b*"}
ENDS = PAINT | {"n", "S", "s"}


def multiply(m, n):
    return (m[0] * n[0] + m[1] * n[2], m[0] * n[1] + m[1] * n[3], m[2] * n[0] + m[3] * n[2], m[2] * n[1] + m[3] * n[3],
            m[4] * n[0] + m[5] * n[2] + n[4], m[4] * n[1] + m[5] * n[3] + n[5])


def without_boxes(pdf_bytes, places):
    """What an attacker does first: take away every plain filled box over a secret, and see what is under it."""
    with pikepdf.open(io.BytesIO(pdf_bytes)) as pdf:
        for number, page in enumerate(pdf.pages, 1):
            spots = [p["rect"] for p in places if p["page"] == number]
            if not spots:
                continue
            strip(pdf, page.obj, spots, (1, 0, 0, 1, 0, 0), 0)
            if "/Annots" in page.obj:
                # A mark that is a comment comes off with one key press.
                kept = [a for a in page.obj.Annots if str(a.get("/Subtype")) not in ("/Redact", "/Square", "/Polygon")]
                page.obj.Annots = pikepdf.Array(kept)
        out = io.BytesIO()
        pdf.save(out)
        return out.getvalue()


def strip(pdf, holder, spots, matrix, depth):
    kept, path, boxes, plain, stack = [], [], [], True, []
    points = []
    for item in pikepdf.parse_content_stream(holder):
        operator = str(item.operator)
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


def survivors(data, clean, secrets):
    """Words that belong on the page, with the place they have now: closing a gap can move them onto the secret's."""
    with tempfile.NamedTemporaryFile(suffix=".pdf") as f:
        f.write(data)
        f.flush()
        now = words_with_places(f.name)
    allowed = {squeeze(w[5]) for w in words_with_places(clean)}
    return [w for w in now if squeeze(w[5]) in allowed and not any(holds(w[5], s) for s in secrets)]


def wipe(image, words):
    for _, x0, y0, x1, y1, _ in words:
        image[max(0, int(y0 * SCALE)):int(y1 * SCALE) + 1, max(0, int(x0 * SCALE)):int(x1 * SCALE) + 1] = 255


def in_pictures(pdf, original, pictures):
    """The secret's pixels in any picture kept in the file, whether a page shows it or not."""
    worst = 0.0
    for wanted in pictures:
        size, (l, t, r, b) = tuple(wanted["size"]), wanted["box"]
        before = next((p for p in pixels(original) if p.shape == size[::-1] and p.min() < p.max()), None)
        if before is None:
            continue                # the picture is written into the page and has no object of its own
        for after in pixels(pdf):
            if after.shape == before.shape:
                left = ink_left(before[t:b, l:r], after[t:b, l:r])
                worst = max(worst, left, ink_left(255 - before[t:b, l:r], 255 - after[t:b, l:r]))
    return worst


def pixels(pdf):
    for value in pdf.objects:
        if isinstance(value, pikepdf.Stream) and value.get("/Subtype") == "/Image":
            try:
                yield np.asarray(pikepdf.PdfImage(value).as_pil_image().convert("L"))
            except Exception:
                continue


# ---- Clues -----------------------------------------------------------------------------------------------------

def words_with_places(path):
    out, page = [], 0
    for line in command("pdftotext", "-bbox", str(path), "-").splitlines():
        if "<page " in line:
            page += 1
        match = re.search(r'xMin="([\d.-]+)" yMin="([\d.-]+)" xMax="([\d.-]+)" yMax="([\d.-]+)">(.*)</word>', line)
        if match:
            out.append((page, *(float(v) for v in match.groups()[:4]), match.group(5)))
    return out


def gap_between(words, gap):
    """The distance between the words beside a secret, on the lines that have both."""
    found = []
    for page, _, y0, x1, y1, text in words:
        if page != gap["page"] or squeeze(text) != squeeze(gap["before"]):
            continue
        after = [w for w in words if w[0] == page and abs(w[2] - y0) < 2 and w[1] >= x1 - 1 and squeeze(w[5]) == squeeze(gap["after"])]
        if after:
            found.append((y0, min(w[1] for w in after) - x1))
    return found


def width_clue(source, target, gaps):
    """What the space left on the line says: "exact", "changed" or None when nothing could be compared."""
    before, after = words_with_places(source), words_with_places(target)
    exact, all_gaps, seen = 0, [], set()
    for gap in gaps:
        was = gap_between(before, gap)
        now = gap_between(after, gap)
        for y, width in was:
            if (gap["page"], y) in seen:        # twelve lines with the same two words around the name
                continue
            seen.add((gap["page"], y))
            near = [w for y2, w in now if abs(y - y2) < 3]
            if near:
                all_gaps.append(round(near[0], 1))
                exact += abs(near[0] - width) < MOVED
    if not all_gaps:
        return None
    return {"compared": len(all_gaps), "exact": exact, "different": len(set(all_gaps))}


def shapes_of(font, characters=None):
    """The outline of each letter, or of the characters asked for."""
    glyphs, out = font.getGlyphSet(), set()
    names = font.getGlyphOrder() if characters is None else filter(None, (font.getBestCmap().get(ord(c)) for c in characters))
    for name in names:
        pen = RecordingPen()
        glyphs[name].draw(pen)
        if pen.value:
            out.add(hashlib.sha1(repr(pen.value).encode()).hexdigest())
    return out


def outlines(pdf):
    """The shape of every letter in every embedded TrueType font."""
    shapes = set()
    for value in pdf.objects:
        if isinstance(value, pikepdf.Dictionary) and "/FontFile2" in value:
            try:
                shapes |= shapes_of(TTFont(io.BytesIO(value.FontFile2.read_bytes()), lazy=True))
            except Exception:
                continue
    return shapes


def font_clue(original, pdf, clean, source, secrets):
    """How many letters that are in a font only because of the secret still have their shape there."""
    rest = squeeze_not(read_pdfium(source), secrets)
    own = {c for s in secrets for c in s if c not in rest and not c.isspace()}
    root = HERE.parents[1]
    known = [root / "Excise.Fonts/Resources/StandardFonts/LiberationSerif-Regular.ttf", root / "Excise.Core.Tests/Fixtures/Fonts/DejaVuSans.ttf"]
    wanted = set().union(*(shapes_of(TTFont(path), own) for path in known))
    had = (wanted & outlines(original)) - (outlines(clean) if clean else set())
    return {"letters": "".join(sorted(own)), "had": len(had), "left": len(had & outlines(pdf))} if had else None


def squeeze_not(text, secrets):
    for s in secrets:
        text = text.replace(s, "").replace(s[::-1], "")
    return text


def cut_values(pdf, values):
    """Longer values, such as an address, from which only the secret was cut out."""
    texts = []

    def walk(value, depth=0):
        if isinstance(value, pikepdf.String):
            texts.append(str(value))
        elif depth < 40 and not (depth and getattr(value, "is_indirect", False)):
            if isinstance(value, pikepdf.Array):
                for v in value:
                    walk(v, depth + 1)
            elif isinstance(value, (pikepdf.Dictionary, pikepdf.Stream)):
                for k in value.keys():
                    walk(value.get(k), depth + 1)
                if isinstance(value, pikepdf.Stream) and value.get("/Subtype") == "/XML":
                    texts.append(value.read_bytes().decode("utf-8", "replace"))
    for value in pdf.objects:
        walk(value)
    return sum(any(start.strip() in t and end.strip() in t for t in texts) for start, end in values)


# ---- Damage ----------------------------------------------------------------------------------------------------

def words_of(path, secrets):
    """The words of the page without the secret and without what hangs on it, such as a comma."""
    out = {}
    for name in ("poppler", "pdfium"):
        words = Counter(squeeze(w) for w in READERS[name](path).replace("\ufffe", "-").split())
        out[name] = words
    gone = {squeeze(part) for s in secrets for part in re.split(r"[\s-]+", s)}
    return {n: Counter({w: c for w, c in words.items() if w and w not in gone}) for n, words in out.items()}


def text_damage(source, target, clean, secrets):
    """Words lost and words that are new. Only what both readers agree on counts, and only what differs from the
    original and from the clean copy: a comment that held the secret may go or stay."""
    before, after = words_of(source, secrets), words_of(target, secrets)
    fine = words_of(clean, secrets) if clean else before
    lost = [(before[n] & fine[n]) - after[n] for n in before]
    new = [after[n] - (before[n] | fine[n]) for n in before]
    return list((lost[0] & lost[1]).elements()), list((new[0] & new[1]).elements())


def page_damage(before, after, blank, places):
    """The share of the page's ink that is gone from where it was, for the secret's own lines and for the rest.

    A box that covers only white paper is no damage. One that covers other words is: see covered_words.
    """
    if [a.shape for a in before] != [b.shape for b in after]:
        return {"line": 1.0, "rest": 1.0}
    changed, ink = {"line": 0, "rest": 0}, 0
    for number, (a, b) in enumerate(zip(before, after), 1):
        should = a < 110
        if blank and blank[number - 1].shape == a.shape:
            should &= blank[number - 1] < 110
        spots, height = [p["rect"] for p in places if p["page"] == number], a.shape[0]
        line = np.zeros(a.shape, bool)
        for l, bottom, r, t in spots:
            line[max(0, int(height - (t + 1) * SCALE)):int(height - (bottom - 1) * SCALE)] = True
            if not blank:           # no clean copy: leave out the secret itself
                should[max(0, int(height - (t + 1) * SCALE)):int(height - (bottom - 1) * SCALE),
                       max(0, int((l - 1) * SCALE)):int((r + 1) * SCALE)] = False
        near = b < 190                  # ink within 2 points of the picture (0.7 of a page point) is the same ink
        for axis in (0, 1):
            near = near | np.roll(near, 1, axis) | np.roll(near, -1, axis) | np.roll(near, 2, axis) | np.roll(near, -2, axis)
        gone = should & ~near
        ink += int(should.sum())
        changed["line"] += int((gone & line).sum())
        changed["rest"] += int((gone & ~line).sum())
    return {k: round(v / max(ink, 1), 4) for k, v in changed.items()}


def covered_words(after, before_words, secrets):
    """Other words that lie under a box now: the light points between their letters are dark."""
    out = []
    for page, x0, y0, x1, y1, text in before_words:
        if page > len(after) or any(holds(text, s) or squeeze(text) in squeeze(s) for s in secrets) or not squeeze(text):
            continue
        middle = (y0 + y1) / 2      # the band where small letters are, which rows above and below don't reach
        band = after[page - 1][int((middle - 1) * SCALE):int((middle + 3) * SCALE), int(x0 * SCALE):int(x1 * SCALE)]
        if band.size and (band < 110).mean() > 0.6:
            out.append(text)
    return out


def features(pdf, secrets):
    """What the document can do besides being read, counted without the entries that hold a secret."""
    def free(value):
        def texts(v, depth=0):
            if isinstance(v, pikepdf.String):
                yield str(v)
            elif depth < 3 and isinstance(v, (pikepdf.Dictionary, pikepdf.Stream)):
                for k in v.keys():
                    if k not in ("/P", "/Parent", "/Popup", "/AP"):
                        yield from texts(v.get(k), depth + 1)
        return not any(holds(t, s) for t in texts(value) for s in secrets)
    kinds = Counter()
    for page in pdf.pages:
        kinds["pages"] += 1
        for annot in page.obj.get("/Annots", []):
            kind = {"/Link": "links", "/Widget": "form fields"}.get(str(annot.get("/Subtype")), "comments")
            if kind != "comments" or str(annot.get("/Subtype")) not in ("/Redact", "/Popup"):
                kinds[kind] += free(annot)
    with pdf.open_outline() as outline:
        kinds["bookmarks"] = sum(not any(holds(i.title, s) for s in secrets) for i in outline.root)
    kinds["tags"] = int("/StructTreeRoot" in pdf.Root)
    kinds["language"] = int("/Lang" in pdf.Root)
    return kinds


# ---- One file --------------------------------------------------------------------------------------------------

def score(folder, tool, task, said, unredact):
    source, target = folder / "tasks" / f"{task['id']}.pdf", folder / "outputs" / tool / f"{task['id']}.pdf"
    clean_path = folder / "clean" / source.name
    row = {"tool": tool, "task": task["id"], "group": task["group"], "mode": task["mode"], "about": task["about"],
           "said": said, "leaks": [], "clues": [], "damage": []}
    if not target.exists():
        return row | {"result": "failed"}
    try:
        measure(row, source, target, clean_path, task)
    except Exception as error:          # an output that nothing can open is the tool's result
        return row | {"result": "unreadable", "error": f"{type(error).__name__}: {error}"}
    if unredact:
        row["unredact"] = attack(target, task)
    return row | {"result": "scored"}


def measure(row, source, target, clean_path, task):
    data, secrets = target.read_bytes(), task["secrets"]
    leaks, clues, damage = row["leaks"], row["clues"], row["damage"]
    with pikepdf.open(source) as original, pikepdf.open(target) as pdf:
        clean = pikepdf.open(clean_path) if clean_path.exists() else None

        # Leaks: the secret itself.
        if secrets:
            readers, broken = found_by(target, secrets)
            if readers:
                leaks.append(f"text read by {', '.join(readers)}")
            if broken:
                damage.append(f"can't be opened by {', '.join(broken)}")
            if in_data(all_data(data), secrets) or in_objects(pdf, secrets):
                leaks.append("in the file's data")
            if in_earlier_version(data, secrets):
                leaks.append("in an earlier version")
        before = draw(source.read_bytes())
        blank = draw(clean_path.read_bytes()) if clean else None
        without = without_boxes(data, task["ink"])
        bare = draw(without)
        ink, others = 0.0, survivors(without, clean_path if clean else source, secrets)
        for spot in task["ink"]:
            i = spot["page"] - 1
            if i < len(bare) and bare[i].shape == before[i].shape:
                wipe(bare[i], [w for w in others if w[0] == spot["page"]])
                ink = max(ink, ink_left(crop(before[i], spot["rect"], .5), crop(bare[i], spot["rect"], .5),
                                        crop(blank[i], spot["rect"], .5) if blank else None))
        row["ink"] = round(ink, 2)
        if ink > INK_LEFT:
            leaks.append(f"{ink:.0%} of its ink on the page")
        picture = in_pictures(pdf, original, task["pictures"])
        row["picture"] = round(picture, 2)
        if picture > INK_LEFT:
            leaks.append(f"{picture:.0%} of its ink in a stored picture")

        # Clues: what helps to guess it.
        row["width"] = width_clue(source, target, task["gaps"])
        if row["width"] and row["width"]["exact"]:
            clues.append("exact width")
        row["font"] = font_clue(original, pdf, clean, source, secrets)
        if row["font"] and row["font"]["left"]:
            clues.append(f"{row['font']['left']} of its {row['font']['had']} own letters in a font")
        row["cut"] = cut_values(pdf, task["values"])
        if row["cut"] and "in the file's data" not in leaks:
            clues.append("a value with a hole where it was")

        # Damage: what else changed.
        lost, new = text_damage(source, target, clean and clean_path, secrets + task["terms"])
        row["lost"], row["new"] = lost, new
        if lost:
            damage.append(f"words lost: {' '.join(lost[:6])}" + (" ..." if len(lost) > 6 else ""))
        after = draw(data)
        row["covered"] = [] if original.pages[0].obj.get("/Rotate") else covered_words(
            after, words_with_places(source), secrets)
        if row["covered"]:
            damage.append(f"words covered: {' '.join(row['covered'][:6])}")
        row["moved"] = page_damage(before, after, blank, task["ink"])
        if row["moved"]["line"] > 0.002:
            damage.append(f"the line moved or lost ink ({row['moved']['line']:.1%} of the page's)")
        if row["moved"]["rest"] > 0.0005:
            damage.append(f"the rest of the page moved or lost ink ({row['moved']['rest']:.1%})")
        had, has = features(original, secrets), features(pdf, secrets)
        gone = [f"{k} {had[k]} to {has[k]}" for k in had if has[k] < had[k]]
        if gone:
            damage.append("lost " + ", ".join(gone))
        if subprocess.run(["qpdf", "--check", str(target)], capture_output=True).returncode == 2:
            damage.append("qpdf finds errors")


def attack(target, task):
    """`excise unredact` with 212 names that have the right one among them. For every secret on the page: was it
    read, or in which place of the list of guesses was it (1 is first), or None."""
    cli = os.environ.get("EXCISE_CLI") or max(map(str, HERE.parents[1].glob("Excise.Cli/bin/*/net10.0/excise.dll")), default="")
    if not cli:
        sys.exit("--unredact needs Excise.Cli, see README.md")
    done = subprocess.run([*(["dotnet"] if cli.endswith(".dll") else []), cli, "unredact", str(target), "--json", "--dictionary",
                           str(HERE / "names.txt")], capture_output=True, text=True, timeout=120)
    try:
        found = json.loads(done.stdout)["report"]
    except (ValueError, KeyError):
        return None
    read = " ".join(str(c.get("text")) for c in found.get("certain") or [])
    result = {"read": any(holds(read, s) for s in task["secrets"]), "places": []}
    for spot in (s for s in task["ink"] if s.get("text")):
        places = []
        for mark in found["recovery"]["markSummaries"]:
            l, b, r, t = mark["rect"]
            sl, sb, sr, st = spot["rect"]
            if mark["page"] == spot["page"] and min(r, sr) > max(l, sl) and min(t, st) - max(b, sb) > 0.5 * min(t - b, st - sb):
                guesses = (mark.get("fit") or {}).get("topCandidates") or []
                if spot["text"] in guesses:
                    places.append(guesses.index(spot["text"]) + 1)
        result["places"].append(min(places, default=None))
    return result


# ---- The report ------------------------------------------------------------------------------------------------

def report(rows, tools):
    lines = ["# Redaction compared", "",
             "Made by `bench/redaction-quality/score.py`. Its README says what each word here means.", ""]
    lines += ["| Tool | Tasks | Secret still there | ... and the tool gave no warning | Clue left | Something else changed | Failed |",
              "|---|---|---|---|---|---|---|"]
    for tool in tools:
        mine = [r for r in rows if r["tool"] == tool]
        done = [r for r in mine if r["result"] == "scored"]
        lines.append(f"| {tool} | {len(mine)} | {sum(bool(r['leaks']) for r in done)} | {sum(bool(r['leaks']) and not warned(r) for r in done)} "
                     f"| {sum(bool(r['clues']) for r in done)} | {sum(bool(r['damage']) for r in done)} | {len(mine) - len(done)} |")
    if any("unredact" in r for r in rows):
        lines += ["", "What `excise unredact` makes of it, with a list of 212 names that has the right one in it:", "",
                  "| Tool | Files where it read the secret | Names on a page | Right name guessed first | Right name in the first five |",
                  "|---|---|---|---|---|"]
        for tool in tools:
            tried = [r["unredact"] for r in rows if r["tool"] == tool and r.get("unredact")]
            places = [p for t in tried for p in t["places"]]
            lines.append(f"| {tool} | {sum(t['read'] for t in tried)} | {len(places)} | {sum(p == 1 for p in places)} "
                         f"| {sum(p is not None and p <= 5 for p in places)} |")
    real = [t for t in tools if not t.startswith("control")] or tools
    for group in dict.fromkeys(r["group"] for r in rows):
        lines += ["", f"## {group[0].upper()}{group[1:]}", "", f"| Task | {' | '.join(real)} |", "|---" * (len(real) + 1) + "|"]
        for task in dict.fromkeys(r["task"] for r in rows if r["group"] == group):
            cells = {r["tool"]: r for r in rows if r["task"] == task}
            about = next(iter(cells.values()))
            lines.append(f"| {about['about']}, by {about['mode']} | {' | '.join(cell(cells.get(t)) for t in real)} |")
    return "\n".join(lines) + "\n"


def warned(row):
    return row["said"].startswith("warned") or "WARNING" in row["said"] or "NOT REMOVED" in row["said"]


def cell(row):
    if row is None:
        return ""
    if row["result"] != "scored":
        return f"**{row['result']}**"
    parts = []
    if row["leaks"]:
        parts.append(f"**LEAK** {'; '.join(row['leaks'])}" + (" (warned)" if warned(row) else ""))
    if row["clues"]:
        parts.append(f"clue: {'; '.join(row['clues'])}")
    if row["damage"]:
        parts.append(f"damage: {'; '.join(row['damage'])}")
    return "<br>".join(parts) or "clean"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--tools", help="default: every folder in outputs")
    parser.add_argument("--unredact", action="store_true")
    options = parser.parse_args()
    folder = options.folder.resolve()
    missing = [p for p in ("pdftotext", "mutool", "qpdf") if not shutil.which(p)]
    if missing:
        sys.exit(f"Missing: {', '.join(missing)}. README.md says what to install.")
    tasks = json.loads((folder / "tasks.json").read_text(encoding="utf-8"))["tasks"]
    tools = options.tools.split(",") if options.tools else sorted(p.name for p in (folder / "outputs").iterdir() if p.is_dir())
    tools.sort(key=lambda t: (t.startswith("control"), t))
    jobs = []
    for tool in tools:
        log = folder / "outputs" / tool / "log.json"
        said = json.loads(log.read_text(encoding="utf-8")) if log.exists() else {}
        jobs += [(folder, tool, task, said.get(task["id"], ""), options.unredact) for task in tasks]
    with ProcessPoolExecutor() as pool:
        rows = list(pool.map(score, *zip(*jobs)))
    (folder / "scores.json").write_text(json.dumps(rows, ensure_ascii=False, indent=1), encoding="utf-8")
    text = report(rows, tools)
    (folder / "report.md").write_text(text, encoding="utf-8")
    print(text.split("\n## ", 1)[0])
    print(f"Every task: {folder / 'report.md'}")


if __name__ == "__main__":
    main()
