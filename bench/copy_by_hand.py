#!/usr/bin/env python3
"""Copies out of PDF readers as a person does, and pastes at once, for bench/run-copy-bench.sh --readers (#2323).

TOOLING, not a gate. macOS only. It TAKES OVER THE SCREEN, THE MOUSE, THE KEYBOARD AND THE CLIPBOARD.
copy_from_readers.py selects parts of a page with Acrobat's scripting, and paste_into_apps.py fills the clipboard
again from saved files. This one checks both: it drags the mouse from the first letter to the last (over a page
break: a click, then a click with Shift), or presses Cmd+A, then Cmd+C, and pastes what the reader itself left on
the clipboard into LibreOffice and Pages.

    bench/copy_by_hand.py --pdfs <dir> --cases <cases.tsv> --out <dir>
    ... --readers acrobat,preview --apps pages --only '*.section'

cases.tsv: <pdf name without .pdf> <selection> <marker> <from> <to>, as in tests/copy-benchmark/selections.tsv; "all"
as the selection, with nothing after it, is Cmd+A. Needs tesseract, pdftotext, numpy and pyobjc-framework-Quartz.

To find a letter on the screen it reads a screenshot with tesseract, matches the words with the positions that
pdftotext gives, and works out where the page lies. Every copy is checked against the text that was asked for, so a
drag that missed is reported and not saved. Writes <out>/<reader>/<source>.<program>.<selection>.{html,rtf,txt},
.paste-libreoffice.docx and .paste-pages.docx, and types.tsv with every format on each clipboard.
"""
import argparse, collections, csv, fnmatch, json, os, pathlib, re, shutil, signal, subprocess, sys, tempfile, time

import numpy

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
# With Cmd, by key code: AppleScript's keystroke "9" also reaches Excise as Cmd+A. 0; 2 (Single Page) and 9; backslash; 9.
# Firefox opens that way.
FIT_PAGE = {"acrobat": [29], "preview": [19, 25], "chrome": [42], "excise": [25]}
Word = collections.namedtuple("Word", "text x0 y0 x1 y1")


def letters(text):
    text = text.replace("\ufb01", "fi").replace("\ufb02", "fl").replace("\ufb00", "ff").replace("\ufb03", "ffi")
    return re.sub(r"[\s\u00ad\u2010\u2011-]", "", text)


def pdf_words(pdf):
    """The words of every page, in points from the top left."""
    page_xml = subprocess.run(["pdftotext", "-bbox", str(pdf), "-"], capture_output=True, text=True, check=True).stdout
    unescape = lambda t: t.replace("&lt;", "<").replace("&gt;", ">").replace("&quot;", '"').replace("&apos;", "'").replace("&amp;", "&")
    pattern = r'<word xMin="([\d.-]+)" yMin="([\d.-]+)" xMax="([\d.-]+)" yMax="([\d.-]+)">(.*?)</word>'
    return [[Word(unescape(m[5]), *map(float, m.groups()[:4])) for m in re.finditer(pattern, page)] for page in page_xml.split("<page ")[1:]]


def locate(pages, marker, start, end):
    """((page, x, y) of the first letter's left edge, the same of the last letter's right edge, letters asked for)."""
    text, owner = "", []
    for number, page in enumerate(pages):
        for word in page:
            part = letters(word.text)
            text += part
            owner += [(number, word, at / len(part), (at + 1) / len(part)) for at in range(len(part))]
    start, end = letters(start), letters(end)
    if text.count(start) != 1 or text.count(end) != 1:
        raise LookupError("its ends were not found once")
    first, last = text.index(start), text.index(end) + len(end) - 1
    if first >= last:
        raise LookupError("pdftotext reads its end before its start")
    if marker != "-":
        pattern = re.escape(marker) + "$" if marker == "•" or "." in marker else rf"\(?{re.escape(marker)}[.)]$"
        if before := re.search(pattern, text[:first]):
            first = before.start()
    (a, wa, fa, _), (b, wb, _, fb) = owner[first], owner[last]
    return ((a, wa.x0 + fa * (wa.x1 - wa.x0), (wa.y0 + wa.y1) / 2), (b, wb.x0 + fb * (wb.x1 - wb.x0), (wb.y0 + wb.y1) / 2),
            text[first:last + 1])


def read_screen(png):
    """The words that tesseract sees, in pixels."""
    run = subprocess.run(["tesseract", str(png), "-", "--psm", "11", "--dpi", "150", "tsv"], capture_output=True, text=True, check=True)
    rows = csv.DictReader(run.stdout.splitlines(), delimiter="\t", quoting=csv.QUOTE_NONE)
    return [Word(r["text"], int(r["left"]), int(r["top"]), int(r["left"]) + int(r["width"]), int(r["top"]) + int(r["height"]))
            for r in rows if r["text"] and r["text"].strip() and float(r["conf"]) > 50]


def place(page, seen):
    """(scale, left, top) that puts this page's points on the screenshot, or None when the page is not there."""
    def rare(words):
        count = collections.Counter(letters(w.text) for w in words)
        return {letters(w.text): w for w in words if count[letters(w.text)] == 1 and len(letters(w.text)) >= 4}
    ours, theirs = rare(page), rare(seen)
    pairs = [(ours[k], theirs[k]) for k in ours.keys() & theirs.keys()]
    if len(pairs) < 6:
        return None
    middle = lambda w: ((w.x0 + w.x1) / 2, (w.y0 + w.y1) / 2)
    points = numpy.array([middle(a) for a, _ in pairs])
    pixels = numpy.array([middle(b) for _, b in pairs])
    best = None
    random = numpy.random.default_rng(1)
    for _ in range(400):
        i, j = random.choice(len(pairs), 2, replace=False)
        apart = numpy.linalg.norm(points[i] - points[j])
        if apart < 80:
            continue
        scale = numpy.linalg.norm(pixels[i] - pixels[j]) / apart
        shift = pixels[i] - scale * points[i]
        near = numpy.linalg.norm(scale * points + shift - pixels, axis=1) < 6
        if best is None or near.sum() > best.sum():
            best = near
    if best is None or best.sum() < 6 or best.sum() < 0.4 * len(pairs):
        return None
    p, q = points[best], pixels[best]
    centre_p, centre_q = p.mean(0), q.mean(0)
    scale = ((p - centre_p) * (q - centre_q)).sum() / ((p - centre_p) ** 2).sum()
    return scale, *(centre_q - scale * centre_p)


def wrong(asked, got):
    """Why the copied text is not what was asked for, or None. A reader may add a page header or a list marker, or read
    the columns in another order, so this looks at both ends and at the length only."""
    got = letters(got)
    simple = lambda t: re.sub(r"\W", "", t).lower()
    asked, got = simple(asked), simple(got)
    if asked[2:14] not in got[:40]:
        return f"starts with {got[:30]!r}, not {asked[:30]!r}"
    if asked[-14:-2] not in got[-40:]:
        return f"ends with {got[-30:]!r}, not {asked[-30:]!r}"
    return None if 0.8 < len(got) / len(asked) < 1.3 else f"{len(got)} letters instead of {len(asked)}"


def window_title(pid):
    import Quartz
    number = sys.modules["reader_bench"].main_window_id(pid)
    windows = Quartz.CGWindowListCopyWindowInfo(Quartz.kCGWindowListOptionOnScreenOnly, Quartz.kCGNullWindowID)
    return next((w.get("kCGWindowName") or "" for w in windows if w["kCGWindowNumber"] == number), "")


def front_pid():
    """The owner of the frontmost ordinary window. NSWorkspace's answer goes stale in a script without an event loop."""
    import Quartz
    for w in Quartz.CGWindowListCopyWindowInfo(Quartz.kCGWindowListOptionOnScreenOnly, Quartz.kCGNullWindowID):
        if w.get("kCGWindowLayer", 0) == 0 and w["kCGWindowBounds"]["Height"] > 300:
            return w["kCGWindowOwnerPID"]


def bring_to_front(pid):
    """By process id, and checked: the next keys go to whatever is in front."""
    import AppKit
    for _ in range(10):
        AppKit.NSRunningApplication.runningApplicationWithProcessIdentifier_(pid).activateWithOptions_(2)
        time.sleep(0.4)
        if front_pid() == pid:
            return
    raise RuntimeError("the reader did not come to the front")


class Reader:
    """One reader with one PDF open, its window over the whole screen and one page in view."""

    def __init__(self, name, app, pdf, config, excise, shots):
        import copy_from_readers as cr, reader_bench as rb
        self.cr, self.rb, self.name, self.app, self.pdf, self.shots, self.page = cr, rb, name, app, pdf, shots, 0
        self.area = rb.ROOT / "logs/copy-bench-readers" / name / pdf.stem
        self.pid, _, _ = rb.launch(name, app, pdf, self.area, config, excise)
        if not rb.wait_window(self.pid):
            raise RuntimeError("no window")
        deadline = time.time() + 20
        # System Events finds windows by the app's name, so beside a Chrome that is already open it looks in the wrong one.
        title = window_title if name == "chrome" else rb.front_title
        while not rb.title_shows(name, title(self.pid), pdf.stem.split(".")[0], None) and time.time() < deadline:
            time.sleep(0.3)
        if name != "chrome":
            rb.set_window(self.pid, config["window"])
        time.sleep(2)
        self.box = cr.bounds(self.pid)
        if name in FIT_PAGE:
            if "clickToFocus" in app:
                rb.front(self.pid)
                rb.click_in_window(self.box, 0.6, 0.6)
            for code in FIT_PAGE[name]:
                rb.key(self.pid, code, ["command"])
            time.sleep(1)

    def mouse(self, kind, x, y, shift=False):
        import Quartz
        event = Quartz.CGEventCreateMouseEvent(None, kind, (x, y), Quartz.kCGMouseButtonLeft)
        Quartz.CGEventSetIntegerValueField(event, Quartz.kCGMouseEventClickState, 1)
        Quartz.CGEventSetFlags(event, Quartz.kCGEventFlagMaskShift if shift else 0)
        Quartz.CGEventPost(Quartz.kCGHIDEventTap, event)

    def drag(self, x, y, to_x, to_y):
        import Quartz
        self.mouse(Quartz.kCGEventMouseMoved, x, y)
        time.sleep(0.3)
        self.mouse(Quartz.kCGEventLeftMouseDown, x, y)
        time.sleep(0.2)
        for part in range(1, 26):
            self.mouse(Quartz.kCGEventLeftMouseDragged, x + (to_x - x) * part / 25, y + (to_y - y) * part / 25)
            time.sleep(0.03)
        time.sleep(0.4)
        self.mouse(Quartz.kCGEventLeftMouseUp, to_x, to_y)

    def click(self, x, y, shift=False):
        import Quartz
        for kind in (Quartz.kCGEventMouseMoved, Quartz.kCGEventLeftMouseDown, Quartz.kCGEventLeftMouseUp):
            self.mouse(kind, x, y, shift)
            time.sleep(0.12)

    def show(self, number, pages):
        """Turns to a page and returns where it lies, in screen points: (scale, left, top)."""
        step = self.app["nextPage"]
        for attempt in range(4):
            self.rb.front(self.pid)  # the paste came last, and Stage Manager puts away what is not in front
            if number > self.page:
                self.rb.key(self.pid, step["keyCode"], step["modifiers"], repeat=number - self.page, gap=0.4)
            self.page = number
            time.sleep(1.2)
            png = self.shots / f"{self.name}-{self.pdf.stem}-{number + 1}.png"
            subprocess.run(["screencapture", "-x", "-o", "-l", str(self.rb.main_window_id(self.pid)), str(png)], check=True)
            width = int(subprocess.run(["sips", "-g", "pixelWidth", str(png)], capture_output=True, text=True).stdout.split()[-1])
            seen = read_screen(png)
            if found := place(pages[number], seen):
                pixel = width / self.box["width"]
                return found[0] / pixel, self.box["x"] + found[1] / pixel, self.box["y"] + found[2] / pixel
            # Which page is it, then? A reader may turn two at a time, or not at all.
            here = [n for n in range(len(pages)) if place(pages[n], seen)]
            if not here:
                continue
            self.page = here[0]
            if self.page > number:  # Preview opens a file where it was last left: back to the start with Home
                self.rb.key(self.pid, 115)
                self.page = 0
        raise RuntimeError(f"page {number + 1} was not found on the screen")

    def select(self, pages, case):
        import Quartz
        first, last, asked = locate(pages, *case)
        self.rb.front(self.pid)
        # End an earlier selection: tesseract reads selected text badly, and dragging selected text moves it. Acrobat
        # answers clicks with an offer that takes the page keys away, so it gets its Deselect All.
        if self.name == "acrobat":
            self.rb.key(self.pid, 0, ["command", "shift"])
        else:
            self.rb.click_in_window(self.box, 0.6, 0.6)
        time.sleep(0.6)
        scale, left, top = self.show(first[0], pages)
        x, y = left + scale * first[1] + 0.3, top + scale * first[2]
        self.rb.front(self.pid)
        if first[0] == last[0]:
            self.drag(x, y, left + scale * last[1] + 0.3, top + scale * last[2])
        else:
            self.drag(x, y, x + 25, y)  # a click alone gives Chrome nothing that Shift+click can extend
            scale, left, top = self.show(last[0], pages)
            self.click(left + scale * last[1] + 0.3, top + scale * last[2], shift=True)
        time.sleep(0.5)
        return asked

    def copy(self, pages, case, stem):
        if case is None:
            types, asked = self.cr.copy_all(self.app, self.pid, stem), None
        else:
            asked = self.select(pages, case)
            before = self.cr.clipboard("count")
            self.rb.keystroke(self.pid, "c")
            types = self.cr.copied(before, str(stem))
            subprocess.run(["screencapture", "-x", "-o", "-l", str(self.rb.main_window_id(self.pid)), str(self.shots / f"{self.name}-{stem.name}.selected.png")])
        if not types:
            raise RuntimeError("nothing was copied")
        text = stem.with_name(stem.name + ".txt")
        if asked and (fault := wrong(asked, text.read_text(errors="replace"))):
            for ending in ("html", "rtf", "txt"):
                saved = stem.with_name(f"{stem.name}.{ending}")
                if saved.exists():
                    saved.rename(self.shots / f"{self.name}-{saved.name}")
            raise RuntimeError("the drag missed: " + fault)
        return types

    def quit(self):
        if self.name == "chrome":  # by its process id: a Chrome that was already open must stay
            os.kill(self.pid, signal.SIGTERM)
            time.sleep(1.5)
        else:
            self.rb.quit_app(self.app, self.pid)
        shutil.rmtree(self.rb.app_area(self.area), ignore_errors=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--pdfs", required=True, type=pathlib.Path)
    parser.add_argument("--cases", required=True, type=pathlib.Path)
    parser.add_argument("--out", required=True, type=pathlib.Path)
    parser.add_argument("--readers", default="acrobat,preview,chrome,firefox,excise")
    parser.add_argument("--apps", default="libreoffice,pages")
    parser.add_argument("--only", default="*", help="which cases, as <pdf>.<selection>, such as '*.all'")
    parser.add_argument("--excise-app", default="/Applications/Excise.app")
    args = parser.parse_args()
    import copy_from_readers as cr, paste_into_apps as paste, reader_bench as rb
    config = json.loads(rb.CONFIG.read_text())
    by_name, chrome = rb.front, config["apps"]["chrome"]["processPath"]
    rb.front = lambda pid: (bring_to_front if rb.ps_table()[pid]["comm"].endswith(chrome) else by_name)(pid)
    import Quartz
    screen = Quartz.CGDisplayBounds(Quartz.CGMainDisplayID()).size
    config["window"] = {"x": 0, "y": 33, "width": int(screen.width), "height": int(screen.height) - 33}
    rb.FIREFOX_USER_JS += 'user_pref("pdfjs.defaultZoomValue", "page-fit");\nuser_pref("pdfjs.sidebarViewOnLoad", 0);\n'
    cases = collections.OrderedDict()
    for line in args.cases.read_text().splitlines():
        if line and line[0] != "#":
            pdf, name, *rest = line.split("\t")
            if fnmatch.fnmatch(f"{pdf}.{name}", args.only):
                cases.setdefault(pdf, []).append((name, rest or None))
    readers = args.readers.split(",")
    running = [config["apps"][r]["name"] for r in readers if r not in ("chrome", "firefox")
               and any(row["comm"].endswith(config["apps"][r]["processPath"]) for row in rb.ps_table().values())]
    if running:
        sys.exit(f"close {', '.join(running)} first")
    out = args.out.resolve()
    shots = out / "shots"
    shots.mkdir(parents=True, exist_ok=True)
    old = subprocess.run(["pbpaste"], capture_output=True).stdout
    writer = paste.Writer() if "libreoffice" in args.apps else None
    failed = 0
    try:
        for reader in readers:
            (out / reader).mkdir(exist_ok=True)
            for name, parts in cases.items():
                # A copy of its own under /private/tmp: a reader asks for permission to read Documents.
                stem = lambda part: out / reader / f"{name}.{part}"
                parts = [p for p in parts if not stem(p[0]).with_name(stem(p[0]).name + ".done").exists()]
                if not parts:
                    continue
                pages = pdf_words(args.pdfs.resolve() / f"{name}.pdf")
                opened = None
                # Page order, so that one opening serves them all: this only ever turns forwards.
                def order(part):
                    try:
                        return -1 if part[1] is None else locate(pages, *part[1])[0][0]
                    except LookupError:
                        return 0
                for part, case in sorted(parts, key=order):
                    label = f"{time.strftime('%H:%M:%S')} {reader:8} {name}.{part}"
                    try:
                        if opened is None:
                            opened = Reader(reader, config["apps"][reader], args.pdfs.resolve() / f"{name}.pdf", config, args.excise_app, shots)
                        types = opened.copy(pages, case, stem(part))
                        with open(out / "types.tsv", "a") as log:
                            log.write(f"{reader}\t{name}.{part}\t{types}\n")
                        # The reader stays open: some hand over a format only when it is asked for.
                        if writer:
                            writer.paste(stem(part).with_name(stem(part).name + ".paste-libreoffice.docx"))
                        if "pages" in args.apps:
                            paste.script(paste.PAGES, stem(part).with_name(stem(part).name + ".paste-pages.docx"))
                        stem(part).with_name(stem(part).name + ".done").touch()
                        print(label, "OK", flush=True)
                        # The next selection starts from page one again when this one ended on a later page.
                        if case and locate(pages, *case)[1][0] != locate(pages, *case)[0][0]:
                            opened.quit()
                            opened = None
                    except Exception as error:
                        failed += 1
                        print(label, "FAILED:", str(error)[:300], flush=True)
                        if opened:
                            opened.quit()
                            opened = None
                if opened:
                    opened.quit()
    finally:
        if writer:
            writer.quit()
        subprocess.run(["pbcopy"], input=old)
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
