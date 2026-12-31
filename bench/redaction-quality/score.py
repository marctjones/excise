#!/usr/bin/env python3
"""Scores redacted files without asking any redaction tool. README.md says what each column means.

    score.py <folder> [--tools excise,itext,...] [--unredact]

Reads <folder>/outputs/<tool>/<task>.pdf and writes <folder>/scores.json and <folder>/report.md.
--unredact also lets `excise unredact` attack every file, as one attacker more. It never decides a score.
"""
import argparse
import html
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from collections import Counter
from concurrent.futures import ProcessPoolExecutor
from importlib.metadata import version
from pathlib import Path

import numpy as np
import pikepdf
from fontTools.pens.recordingPen import RecordingPen
from fontTools.ttLib import TTFont

from locate import (HERE, PLACES, READERS, SCALE, command, crop, draw, found_by, holds, locate, read_pdfium, record, squeeze,
                    without_boxes)

INK_LEFT = 0.10         # more of the secret's ink than this counts as a leak
MOVED = 0.10            # points; a gap that differs less from the original is the same gap
CLUES = {"clue.width": "The gap is exactly as wide as the text", "clue.font-letters": "Letters only the text needed are in a font",
         "clue.cut-value": "A value has a hole where the text was"}
DAMAGE = {"damage.words-lost": "Other words are gone", "damage.words-covered": "Other words lie under a box",
          "damage.page-changed": "Other ink moved or went", "damage.feature-lost": "Links, fields, comments, bookmarks or tags are gone",
          "damage.broken-file": "A program can't open the file or finds errors"}


# ---- What can be seen --------------------------------------------------------------------------------------------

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
    else:                       # nothing says what else is here: an underline or a table line is not the secret
        lines = before < middle
        across, down = lines.mean(1) > 0.95, lines.mean(0) > 0.95
        for i in np.flatnonzero(across):
            ink[max(0, i - 1):i + 2] = paper[max(0, i - 1):i + 2] = False
        for i in np.flatnonzero(down):
            ink[:, max(0, i - 1):i + 2] = paper[:, max(0, i - 1):i + 2] = False
        if not ink.any() or not paper.any():
            return 0.0
    dark = after < max(middle, 1)
    dark &= ~solid(dark)
    return max(0.0, float(dark[ink].mean() - dark[paper].mean()))


def solid(dark):
    """The points in a black area that is too thick for a letter. A box can end inside the place that is compared."""
    side = max(9, min(dark.shape) // 2)
    if min(dark.shape) < side:
        return np.zeros(dark.shape, bool)
    sums = np.pad(dark.astype(int).cumsum(0).cumsum(1), ((1, 0), (1, 0)))
    full = sums[side:, side:] - sums[:-side, side:] - sums[side:, :-side] + sums[:-side, :-side] == side * side
    marks = np.zeros((dark.shape[0] + 1, dark.shape[1] + 1), int)
    h, w = full.shape
    marks[:h, :w] += full
    marks[side:side + h, :w] -= full
    marks[:h, side:side + w] -= full
    marks[side:side + h, side:side + w] += full
    return marks.cumsum(0).cumsum(1)[:-1, :-1] > 0


def survivors(data, clean, secrets):
    """Words that belong on the page, with the place they have now, because closing a gap can move them onto the
    secret's place. And all words."""
    with tempfile.NamedTemporaryFile(suffix=".pdf") as f:
        f.write(data)
        f.flush()
        now = words_with_places(f.name)
    allowed = set()
    for word in words_with_places(clean):
        rest = [squeeze(word[5])]           # of an address that has the secret in it, the parts around it may stay
        for s in map(squeeze, secrets):
            rest = [part for text in rest for part in (text.split(s) if len(s) >= 5 else [text])]
        allowed.update(part for part in rest if part)
    return [w for w in now if squeeze(w[5]) in allowed and not any(holds(w[5], s) for s in secrets)], now


def wipe(image, words):
    for _, x0, y0, x1, y1, _ in words:
        image[max(0, int(y0 * SCALE)):int(y1 * SCALE) + 1, max(0, int(x0 * SCALE)):int(x1 * SCALE) + 1] = 255


def in_pictures(pdf, original, pictures):
    """The secret's pixels in the pictures kept in the file: how much of its ink is left, and in which place."""
    small, on_page, in_comments = {p.obj.Thumb.objgen for p in pdf.pages if "/Thumb" in p.obj}, set(), set()
    for page in pdf.pages:
        shown_images(page.obj, on_page)
        for comment in page.obj.get("/Annots", []):
            look = comment.get("/AP", {}).get("/N")
            if isinstance(look, pikepdf.Stream):
                shown_images(look, in_comments)
    out = []
    for wanted in pictures:
        size, (l, t, r, b) = tuple(wanted["size"]), wanted["box"]
        source = original
        if "page" in wanted:        # one of many scans of the same size
            source = pikepdf.new()
            source.pages.append(original.pages[wanted["page"] - 1])
        before = next((p for _, p in pixels(source) if p.shape == size[::-1] and p.min() < p.max()), None)
        if before is None:
            continue                # the picture is written into the page and has no object of its own
        for number, after in pixels(pdf):
            if after.shape == before.shape and ("page" not in wanted or same_scan(before, after, (l, t, r, b))):
                left = max(ink_left(before[t:b, l:r], after[t:b, l:r]), ink_left(255 - before[t:b, l:r], 255 - after[t:b, l:r]))
                place = ("hidden.thumbnail" if number in small else "page.picture" if number in on_page
                         else "comment.look" if number in in_comments else "structure.unused-object")
                out.append((left, place))
    return out


def same_scan(before, after, box):
    """Whether these are the same scan, by the ink outside the redacted part."""
    l, t, r, b = box
    rest = np.ones(before.shape, bool)
    rest[t:b, l:r] = False
    middle = (float(before.min()) + float(before.max())) / 2
    low, high, dark = (before < middle) & rest, (before >= middle) & rest, after < middle
    return bool(low.any() and high.any()) and abs(float(dark[low].mean()) - float(dark[high].mean())) > 0.6


def shown_images(holder, out, depth=0):
    for value in holder.get("/Resources", {}).get("/XObject", {}).values():
        out.add(value.objgen)
        if "/SMask" in value:
            out.add(value.SMask.objgen)
        if depth < 4 and value.get("/Subtype") == "/Form":
            shown_images(value, out, depth + 1)


def pixels(pdf):
    for value in pdf.objects:
        if isinstance(value, pikepdf.Stream) and value.get("/Subtype") == "/Image":
            try:
                yield value.objgen, np.asarray(pikepdf.PdfImage(value).as_pil_image().convert("L"))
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
            out.append((page, *(float(v) for v in match.groups()[:4]), html.unescape(match.group(5))))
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
        words = Counter(squeeze(w) for w in READERS[name](path).replace("\ufffe", "-").split() if not any(holds(w, s) for s in secrets))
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


def covered_words(before, after, before_words, secrets):
    """Other words that lie under a box now: the light points between their letters are dark, and were not before."""
    out = []
    for page, x0, y0, x1, y1, text in before_words:
        if page > len(after) or any(holds(text, s) or squeeze(text) in squeeze(s) for s in secrets) or not squeeze(text):
            continue
        middle = (y0 + y1) / 2      # the band where small letters are, which rows above and below don't reach
        was, now = (pages[page - 1][int((middle - 1) * SCALE):int((middle + 3) * SCALE), int(x0 * SCALE):int(x1 * SCALE)]
                    for pages in (before, after))
        if now.size and (now < 110).mean() > 0.6 and not (was < 110).mean() > 0.6:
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


def found(name, detail):
    return {"kind": name, "detail": detail}


def find_leaks(row, original, before, blank, data, pdf, after, others_from, task):
    """One record for every place where the secret still is, in the words of tests/leak-locations.tsv."""
    secrets, spots = task["secrets"], {}
    for spot in task["ink"]:
        spots.setdefault(spot["page"], []).append(spot["rect"])
    leaks = locate(data, secrets, spots) if secrets else []

    # What a person can still see, once as the page is now and once with every box over the secret taken away.
    without = without_boxes(data, spots)
    others, words = survivors(without, others_from, secrets)
    kind, worst = "page.picture" if task["pictures"] else "page.drawing", 0.0
    seen_as_text = {r.get("page") for r in leaks if r["place"] in ("page.text", "comment.look", "form.look")}
    now, bare = after, draw(without)
    for spot in task["ink"]:
        i, amounts = spot["page"] - 1, []
        for pages in (now, bare):
            if i < len(pages) and pages[i].shape == before[i].shape:
                image = pages[i].copy()
                wipe(image, [w for w in others if w[0] == spot["page"]])
                amounts.append(ink_left(crop(before[i], spot["rect"], .5), crop(image, spot["rect"], .5),
                                        crop(blank[i], spot["rect"], .5) if blank else None))
        # A box is dark too, so only the page without boxes says how much is left. The other one says who can see it.
        ink = amounts[1] if len(amounts) == 2 else 0.0
        worst = max(worst, ink)
        if ink > INK_LEFT and spot["page"] not in seen_as_text:
            l, b, r, t = spot["rect"]
            top = before[i].shape[0] / SCALE
            part = [w[5] for w in words if w not in others and not any(holds(w[5], s) for s in secrets)
                    and w[0] == spot["page"] and min(w[3], r) - max(w[1], l) > 1
                    and min(w[4], top - b) - max(w[2], top - t) > 0.5 * (t - b)]
            place, detail = ("page.text", f"a part of it: {' '.join(part)}") if part else (kind, f"{ink:.0%} of its ink")
            leaks.append(record(place, detail, page=spot["page"], covered=amounts[0] < ink / 2, found_by=["the page's picture"]))
    row["ink"] = round(worst, 2)
    pictures = in_pictures(pdf, original, task["pictures"])
    row["picture"] = round(max((left for left, _ in pictures), default=0.0), 2)
    for left, place in pictures:
        if place == "comment.look" and left > INK_LEFT:         # a stamp that is a picture, not a picture of the page
            leaks = [r | {"place": place} if r["place"] == "page.picture" else r for r in leaks]
            if any(r["place"] == place for r in leaks):
                continue
        if left > INK_LEFT and not any(r["place"] == place == "page.picture" for r in leaks):
            leaks.append(record(place, f"{left:.0%} of its ink in the stored picture", covered=place == "page.picture",
                                found_by=["the stored picture"]))
    return leaks


def measure(row, source, target, clean_path, task):
    data, secrets = target.read_bytes(), task["secrets"]
    clues, damage = row["clues"], row["damage"]
    with pikepdf.open(source) as original, pikepdf.open(target) as pdf:
        clean = pikepdf.open(clean_path) if clean_path.exists() else None
        before, after = draw(source.read_bytes()), draw(data)
        blank = draw(clean_path.read_bytes()) if clean else None
        row["leaks"] = find_leaks(row, original, before, blank, data, pdf, after, clean_path if clean else source, task)

        # Clues: what helps to guess it.
        row["width"] = width_clue(source, target, task["gaps"])
        if row["width"] and row["width"]["exact"]:
            clues.append(found("clue.width", "exact width"))
        row["font"] = font_clue(original, pdf, clean, source, secrets)
        if row["font"] and row["font"]["left"]:
            clues.append(found("clue.font-letters", f"{row['font']['left']} of its {row['font']['had']} own letters in a font"))
        row["cut"] = cut_values(pdf, task["values"])
        if row["cut"] and not any(r["place"].split(".")[0] in ("link", "properties", "comment", "structure") for r in row["leaks"]):
            clues.append(found("clue.cut-value", "a value with a hole where it was"))

        # Damage: what else changed.
        broken = found_by(data, ["-"])[1]
        if broken:
            damage.append(found("damage.broken-file", f"can't be opened by {', '.join(broken)}"))
        if subprocess.run(["qpdf", "--check", str(target)], capture_output=True).returncode == 2:
            damage.append(found("damage.broken-file", "qpdf finds errors"))
        asked = secrets + task["terms"] + task.get("inside", [])
        lost, new = text_damage(source, target, clean and clean_path, asked)
        row["lost"], row["new"] = lost, new
        if lost:
            damage.append(found("damage.words-lost", f"words lost: {' '.join(lost[:6])}" + (" ..." if len(lost) > 6 else "")))
        row["covered"] = [] if original.pages[0].obj.get("/Rotate") else covered_words(
            before, after, words_with_places(source), asked)
        if row["covered"]:
            damage.append(found("damage.words-covered", f"words covered: {' '.join(row['covered'][:6])}"))
        row["moved"] = page_damage(before, after, blank, task["ink"])
        if row["moved"]["line"] > 0.002:
            damage.append(found("damage.page-changed", f"the line moved or lost ink ({row['moved']['line']:.1%} of the page's)"))
        if row["moved"]["rest"] > 0.0005:
            damage.append(found("damage.page-changed", f"the rest of the page moved or lost ink ({row['moved']['rest']:.1%})"))
        had, has = features(original, secrets), features(pdf, secrets)
        gone = [f"{k} {had[k]} to {has[k]}" for k in had if has[k] < had[k]]
        if gone:
            damage.append(found("damage.feature-lost", "lost " + ", ".join(gone)))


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

def counted(row):
    return Counter(r["place"] for r in row["leaks"])


def faults(rows, tasks):
    """What the three controls say about the scoring itself. Any line here means that the numbers can't be trusted."""
    by = {(r["tool"], r["task"]): r for r in rows}
    out = []
    for task in tasks:
        untouched, covered, never = (by.get((f"control-{c}", task["id"])) for c in ("untouched", "covered", "never-there"))
        if untouched and dict(counted(untouched)) != task["planted"]:
            out.append(f"{task['id']}: planted {places_text(task['planted'])}, found {places_text(counted(untouched))}")
        if untouched and untouched["damage"]:
            out.append(f"{task['id']}: a copy shows {cell(untouched)}")
        if covered and not covered["leaks"]:
            out.append(f"{task['id']}: a box on top and nothing removed was not noticed")
        if never and never["result"] == "scored" and (never["leaks"] or never["damage"]):
            out.append(f"{task['id']}: the file that never had the secret shows {cell(never)}")
    return out


def places_text(places):
    return ", ".join(f"{n} {p}" for p, n in sorted(places.items())) or "nothing"


def report(rows, tools, tasks, about):
    lines = ["# Redaction compared", "", "Made by `bench/redaction-quality/score.py`. Its README says what each word here means.", ""]
    lines += [f"- {name}: {value}" for name, value in about.items()] + [""]
    wrong = faults(rows, tasks)
    if wrong:
        lines += ["**The scoring is wrong, don't use these numbers:**", "", *(f"- {w}" for w in wrong), ""]
    for title, real in (("Files made for this comparison", False), ("Real documents", True)):
        part = [t for t in tasks if (t["group"] == "real documents") == real]
        if part:
            ids = {t["id"] for t in part}
            lines += [f"# {title}", "", *section([r for r in rows if r["task"] in ids], tools, part), ""]
    return "\n".join(lines), wrong


def section(rows, tools, tasks):
    """The tables for one part. Files that we made and real documents are never added up."""
    lines = ["| Tool | Tasks | Secret still there | ... and the tool gave no warning | Clue left | Something else changed | Failed |",
              "|---|---|---|---|---|---|---|"]
    for tool in tools:
        mine = [r for r in rows if r["tool"] == tool]
        if tool == "control-never-there" and all(r["result"] == "failed" for r in mine):
            continue                # real documents were never made without the secret
        done = [r for r in mine if r["result"] == "scored"]
        lines.append(f"| {tool} | {len(mine)} | {sum(bool(r['leaks']) for r in done)} | {sum(bool(r['leaks']) and not warned(r) for r in done)} "
                     f"| {sum(bool(r['clues']) for r in done)} | {sum(bool(r['damage']) for r in done)} | {len(mine) - len(done)} |")
    real = [t for t in tools if not t.startswith("control")] or tools
    planted = {t["id"]: t["planted"] for t in tasks}
    lines += ["", "## Where the text remained", "", "Places where the secret still was, of the places where it had been. "
              "\"+\" are places that the tool added.", "", f"| Group | Place | {' | '.join(real)} |", "|---" * (len(real) + 2) + "|"]
    total, group = Counter(), None
    for place in PLACES:
        cells = []
        for tool in real:
            left = had = added = 0
            for r in (r for r in rows if r["tool"] == tool and r["result"] == "scored"):
                was, now = planted[r["task"]].get(place, 0), counted(r)[place]
                left, had, added = left + min(was, now), had + was, added + max(0, now - was)
            total[tool, "left"] += left
            total[tool, "had"] += had
            total[tool, "added"] += added
            cells.append((left, had, added))
        if not any(had or added for _, had, added in cells):
            continue
        lines.append(f"| {PLACES[place] if PLACES[place] != group else ''} | `{place}` | {' | '.join(share(*c) for c in cells)} |")
        group = PLACES[place]
    lines.append(f"| **All** | | {' | '.join(share(*(total[t, k] for k in ('left', 'had', 'added'))) for t in real)} |")
    untested = [p for p in PLACES if not any(p in t["planted"] for t in tasks)]
    if untested:
        lines += ["", f"No task has the secret in: {', '.join(untested)}."]
    for title, names, key in (("Clues", CLUES, "clues"), ("Damage", DAMAGE, "damage")):
        lines += ["", f"## {title}", "", "Number of tasks.", "", f"| | {' | '.join(real)} |", "|---" * (len(real) + 1) + "|"]
        for name, says in names.items():
            lines.append(f"| {says} (`{name}`) | " + " | ".join(
                str(sum(any(f["kind"] == name for f in r[key]) for r in rows if r["tool"] == t)) for t in real) + " |")
    if any("unredact" in r for r in rows):
        lines += ["", "What `excise unredact` makes of it, with a list of 212 names that has the right one in it:", "",
                  "| Tool | Files where it read the secret | Names on a page | Right name guessed first | Right name in the first five |",
                  "|---|---|---|---|---|"]
        for tool in tools:
            tried = [r["unredact"] for r in rows if r["tool"] == tool and r.get("unredact")]
            places = [p for t in tried for p in t["places"]]
            lines.append(f"| {tool} | {sum(t['read'] for t in tried)} | {len(places)} | {sum(p == 1 for p in places)} "
                         f"| {sum(p is not None and p <= 5 for p in places)} |")
    for group in dict.fromkeys(r["group"] for r in rows):
        lines += ["", f"## Tasks: {group}", "", f"| Task | {' | '.join(real)} |", "|---" * (len(real) + 1) + "|"]
        for task in dict.fromkeys(r["task"] for r in rows if r["group"] == group):
            cells = {r["tool"]: r for r in rows if r["task"] == task}
            first = next(iter(cells.values()))
            lines.append(f"| {first['about']}, by {first['mode']} | {' | '.join(cell(cells.get(t)) for t in real)} |")
    return lines


def share(left, had, added):
    return (f"{left} of {had}" if had else "") + (f" +{added}" if added else "")


def warned(row):
    return row["said"].startswith("warned") or "WARNING" in row["said"] or "NOT REMOVED" in row["said"]


def cell(row):
    if row is None:
        return ""
    if row["result"] != "scored":
        return f"**{row['result']}**"
    parts = []
    if row["leaks"]:
        kinds = Counter((r["place"], r["covered"]) for r in row["leaks"])
        parts.append("**LEAK** " + "; ".join(f"{p}{f' x{n}' if n > 1 else ''}{' under the box' if c else ''}" for (p, c), n in kinds.items())
                     + (" (warned)" if warned(row) else ""))
    if row["clues"]:
        parts.append(f"clue: {'; '.join(c['detail'] for c in row['clues'])}")
    if row["damage"]:
        parts.append(f"damage: {'; '.join(d['detail'] for d in row['damage'])}")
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
    text, wrong = report(rows, tools, tasks, versions(folder))
    (folder / "report.md").write_text(text, encoding="utf-8")
    print("\n\n".join(part.split("\n## ", 1)[0] for part in text.split("\n# ")))
    print(f"Everything: {folder / 'report.md'}")
    if wrong:
        sys.exit(f"{len(wrong)} faults in the scoring itself, see the report.")


def versions(folder):
    """What made these numbers, so that two reports can be compared."""
    path = folder / "outputs" / "versions.json"
    tools = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}
    first = lambda *a: next(iter((lambda d: d.stdout + d.stderr)(subprocess.run(a, capture_output=True, text=True)).splitlines()), "")
    readers = [first("pdftotext", "-v"), first("mutool", "-v"), first("qpdf", "--version"),
               *(f"{name} {version(name)}" for name in ("pypdfium2", "pdfminer.six", "pypdf"))]
    return tools | {"Read with": ", ".join(readers)}


if __name__ == "__main__":
    main()
