#!/usr/bin/env python3
"""Like-for-like memory/CPU benchmark: excise vs Preview vs Chrome vs Adobe Acrobat (#1543).

TOOLING, not a gate: it drives three GUI apps on one
machine, and absolute footprint is a property of that machine and its load.

HOW IT STAYS FAIR
  * Same keystrokes for every app, sent through System Events to the app's own
    process (made frontmost first). excise's in-app runner (#1497) cannot drive
    the other two, and its driving-fidelity check showed keystrokes do the same
    render work, so keystrokes are the common denominator.
  * Same window: 1200x800 at (0, 33), set through System Events.
  * No restored state. Every run opens a FRESH COPY of the document at a new
    path, so no app can restore a last page or zoom for it (that exact leak
    made #1497's first calibration measure nothing). Preview and Acrobat are
    opened with `open -F`; excise gets an isolated HOME.
  * Measured from OUTSIDE, summed over every process macOS holds the app
    RESPONSIBLE for (`responsibility_get_pid_responsible_for_pid`, the record
    Activity Monitor uses) plus its descendants. Acrobat's UI is an embedded
    browser plus seven system WebKit content processes, all responsible to
    Acrobat; counting only its main process would understate it by ~1 GB. A
    path-based guess was tried first and charged excise for CGPDFService and
    SafariPlatformSupport, which macOS started to index the copied PDF.
  * Every step is VERIFIED: the page indicator is read back (window title for
    Preview, OCR of the status bar for excise, OCR for Acrobat and for Chrome's
    toolbar page box) and a step that
    did not reach its page is marked failed, not averaged in.
  * Chrome (its PDF viewer is PDFium) opens with a FRESH --user-data-dir and
    keyboard focus outside the page pane, so it gets one click in the page pane
    before paging (bench.json `clickToFocus`); no other app is clicked.
  * Apps are interleaved within each repeat so slow drift in machine state
    lands on all of them, and the run refuses to start beside a test host.

    bench/reader_bench.py --list
    bench/reader_bench.py --apps excise,preview --docs w9 --repeats 1
    bench/reader_bench.py                       # everything, bench.json repeats
    bench/reader_bench.py --summarize logs/reader-bench_<stamp>

MULTI-DOCUMENT SET (#1551-#1554), OPTIONAL: `--multi` runs it INSTEAD of the
single-document rows, which stay the primary comparison and are unchanged.
Each config (bench.json `multiDocument.configs`: excise as windows, excise as
tabs, Preview, Acrobat) opens w9, then irs, then scan into ONE running
instance, one at a time (`open -a` without `-n`, so Launch Services hands the
file to the instance under test), and records the footprint after each open
(the marginal cost of the 2nd and 3rd document), idle CPU with three open,
and the footprint 20 s and 45 s after Cmd+W closes the third. excise's open
mode is seeded into the isolated HOME's window.json, never the real one; the
system tabbing preference is read, never changed. The observed window count
must match the expected layout, so "windows" and "tabs" cannot silently
measure the same thing.

    bench/reader_bench.py --multi --list
    bench/reader_bench.py --multi --repeats 1                   # 4 runs, ~12 min (estimate)
    bench/reader_bench.py --multi --configs excise-windows,excise-tabs
    bench/reader_bench.py --multi                                # bench.json repeats: 20 runs, ~60 min (estimate)

The estimate is ~3 min per run: launch and three settles (up to 60 s each,
usually 5-15 s), 30 s idle, 45 s after the close, quit.

DRIVING NOTES: how each app must be driven and read (learned 2026-09-21; do not relearn)
  GENERAL
  * A run that fails verification is EXCLUDED from the medians, so the "Failed runs"
    list at the foot of SUMMARY.md is part of the result. Before believing a number OR
    blaming an app, open the run's saved <step>.png and <step>.pagebox.png: on
    2026-09-21 most "failures" were our OCR, not the app.
  * If two runs at DIFFERENT settings give the identical wrong reading, the harness is
    misjudging, not the app: check the DOCUMENT (page labels, forms, sizes) before
    tuning the app.
  * OCR: enlarge FIRST, threshold AFTER (thresholding the small crop and enlarging
    turned 455 into 459). A lone "1" has no base serif and reads as i / l / | ; a digit
    whitelist turns that into EMPTY text. Read several variants and take the majority
    (ocr_chrome_page_box); 5/9 are the confusable pair in three-digit numbers.
  * The keys go to whichever app is frontmost and every number is a footprint, so
    NOTHING else may run: no tests, no builds, no other GUI run. Keep the screen
    unlocked (`caffeinate -d -i` plus a `caffeinate -u -t 3` pulse every ~45 s); a
    locked screen makes every window lookup fail ("Invalid index", "no window") and
    wasted the whole 2026-09-18 run.
  * A failed run still has samples. Its footprints are real but UNVERIFIED (the
    step did not do what it claims); quote them only labelled as such.
  * When editing bench.json keep the hand formatting (json.dump reflows the whole file).

  ADOBE ACROBAT (the app that needs the most care)
  * Reading the page: white digits in a bordered box on the right rail
    (ocr_acrobat_page_box, geometry for the 1200x800 window at 2x). Acrobat titles its
    window with the PDF's /Title, never the file name.
  * NOT INTERACTIVE right after a slow open, and the slowness is INTERMITTENT. Acrobat
    normally goes CPU-quiet ~17 s after launch on every document (the others take
    4-9 s), but the FIRST open of the 10 MB, 20-page, 200 dpi scan in a sweep took
    >60 s (step `opened` fails) and every key sent meanwhile was IGNORED (still page 1
    after 30 presses); the second open of the same scan settled in 16 s. Same pattern
    on 2026-09-16 (acrobat scan r1 failed, r2-r5 passed), so it is a cold-first-open
    effect of Acrobat's, not noise and not a fixed property of the file. Adjustment:
    `settleByDoc` gives it 240 s on scan. It only lengthens the wait; a run that
    settles in 16 s is unaffected.
  * PAGE LABELS, NOT PAGE NUMBERS. Acrobat's page box shows the label from the PDF's
    /PageLabels. The 455-page book's labels run i, ii, i, ii, iii ... then restart per
    chapter, so physical page 1 shows "i", physical 31 shows "7" and page 455 shows
    "446". The harness compared those against physical numbers and marked three
    CORRECT Acrobat runs as failures. I first read this as "Acrobat drops keys at 4/s"
    and slowed the cadence; that was WRONG: the outcome was identical at 0.25 s and
    1.0 s (the tell), and computing the labels from the PDF gave 1 / 7 / 446 exactly.
    Expected values for Acrobat now come from the document (shown_page); other apps
    show physical numbers (Preview, Chrome and excise read 455 of 455 on the book).
    `--revalidate DIR` re-judges saved Acrobat results against the labels (originals
    kept as result.orig.json). The "i" the box shows on that book is the ROMAN label,
    not a thin "1": Acrobat reads 1 correctly on every unlabelled document.
  * Its LEFT/RIGHT ARROWS ARE CONSUMED by a focused AcroForm field: on the passport
    form, 30 Right presses left it on page 1 while End and Home worked. Adjustment:
    `nextPageByDoc` uses Page Down for that document.
  * Per-document adjustments (bench.json settleByDoc, nextPageByDoc) exist only where a
    failure was reproduced, and each run records what it used in result.json
    `overrides`. nextPageByDoc (Page Down on the form) is CONFIRMED by a passing retry.
    settleByDoc on scan is precautionary: the scan's slow open did not recur on the
    second open, so a passing retry does not prove it. Extend the knobs per document,
    never the shared defaults.
  * ~25 processes (AcroCEF plus system WebKit helpers) are all charged to Acrobat by
    macOS responsibility. A crash processor and a resource synchronizer (a login item
    that runs for days) also appear; they are not the run's.
  * Its first launch after a self-update is slower than later ones.

  GOOGLE CHROME (its PDF viewer is PDFium)
  * Fresh --user-data-dir every run, or it restores tabs and PDF state.
  * It opens with keyboard focus OUTSIDE the page pane: arrow keys then step the
    thumbnails and Home/End/Up/PageUp do nothing. One click in the page pane fixes it
    (bench.json clickToFocus, the left page margin so a form field or link is never
    hit; the title is checked unchanged afterwards).
  * Cmd+Q only shows a "hold to quit" bubble: quit through the menu.
  * Its page label names the page dominating the viewport, so where the last page is
    much larger than the rest (Altona) the label reads pages-1 at the end (`endLabelLag`,
    per document, recorded in the step note).
  * Closing the document closes Chrome's window, so its "closed" columns are not
    comparable to an app that keeps an empty window open.
"""
import argparse, json, os, pathlib, re, shutil, signal, statistics, subprocess, sys, threading, time

ROOT = pathlib.Path(__file__).resolve().parent.parent
CONFIG = ROOT / "tests/reader-bench/bench.json"
import bench_build_shape  # noqa: E402  (scripts/ is on sys.path: run directly, or inserted by reader_speed_bench)
MB = 1024 * 1024


# ----------------------------------------------------------------- helpers

def sh(cmd, check=False, timeout=60):
    return subprocess.run(cmd, capture_output=True, text=True, check=check, timeout=timeout)


def osa(*lines, timeout=30):
    args = ["osascript"]
    for l in lines:
        args += ["-e", l]
    r = sh(args, timeout=timeout)
    if r.returncode != 0:
        raise RuntimeError(f"osascript failed: {r.stderr.strip()}")
    return r.stdout.strip()


MOD = {"option": "option down", "command": "command down", "shift": "shift down", "control": "control down"}


def front(pid):
    osa(f'tell application "System Events" to set frontmost of (first process whose unix id is {pid}) to true')
    time.sleep(0.3)


def key(pid, code, mods=(), repeat=1, gap=0.25):
    park_pointer()
    front(pid)
    using = f" using {{{', '.join(MOD[m] for m in mods)}}}" if mods else ""
    osa('tell application "System Events"',
        f'repeat {repeat} times',
        f'key code {code}{using}',
        f'delay {gap}',
        'end repeat',
        'end tell', timeout=30 + repeat * (gap + 1))


def keystroke(pid, ch, mods=("command",)):
    front(pid)
    using = f" using {{{', '.join(MOD[m] for m in mods)}}}" if mods else ""
    osa(f'tell application "System Events" to keystroke "{ch}"{using}')


def largest_window(pid):
    """AppleScript reference to the app's LARGEST window. `window 1` is not safe:
    Acrobat's hover tooltip is a window and can be first."""
    return (f'(item (my biggest(every window of (first process whose unix id is {pid}))) '
            f'of (every window of (first process whose unix id is {pid})))')


_BIGGEST = """
on biggest(ws)
    set best to 1
    set bestArea to -1
    repeat with i from 1 to count of ws
        set s to size of item i of ws
        set a to (item 1 of s) * (item 2 of s)
        if a > bestArea then
            set bestArea to a
            set best to i
        end if
    end repeat
    return best
end biggest
"""


_FRONTDOC = """
on frontdoc(ws)
    -- The frontmost DOCUMENT-sized window: System Events lists windows front
    -- to back, and a tooltip or popover is a window too.
    repeat with i from 1 to count of ws
        set s to size of item i of ws
        if (item 1 of s) >= 400 and (item 2 of s) >= 300 then return i
    end repeat
    return 1
end frontdoc
"""


def osa_se(body):
    """Run `body` inside `tell application "System Events"` with biggest() and frontdoc() defined."""
    script = _BIGGEST + _FRONTDOC + 'tell application "System Events"\n' + body + '\nend tell'
    r = sh(["osascript", "-e", script], timeout=30)
    if r.returncode != 0:
        raise RuntimeError(f"osascript failed: {r.stderr.strip()}")
    return r.stdout.strip()


def set_window(pid, w, timeout=10.0):
    """A window can be on screen (CGWindowList) a moment before System Events'
    accessibility list contains it; retry briefly instead of failing the run."""
    win = largest_window(pid)
    deadline = time.time() + timeout
    while True:
        try:
            osa_se(f'set position of {win} to {{{w["x"]}, {w["y"]}}}\n'
                   f'set size of {win} to {{{w["width"]}, {w["height"]}}}')
            return
        except RuntimeError:
            if time.time() > deadline:
                raise
            time.sleep(0.5)


def window_title(pid):
    try:
        return osa_se(f'get name of {largest_window(pid)}')
    except RuntimeError:
        return ""


def park_pointer():
    """Move the pointer off every window: a pointer resting on a page makes
    Acrobat pop an accessibility-summary tooltip window mid-measurement."""
    import Quartz
    main = Quartz.CGDisplayBounds(Quartz.CGMainDisplayID())
    pt = (main.size.width - 2, main.size.height - 2)
    Quartz.CGEventPost(Quartz.kCGHIDEventTap,
                       Quartz.CGEventCreateMouseEvent(None, Quartz.kCGEventMouseMoved, pt, 0))


def click_in_window(win, x_frac, y_frac):
    """One left click at a fraction of the bench window (screen points). Chrome's
    PDF viewer opens with keyboard focus outside the page pane; this is the click
    a user makes before scrolling."""
    import Quartz
    x = win["x"] + int(win["width"] * x_frac)
    y = win["y"] + int(win["height"] * y_frac)
    for t in (Quartz.kCGEventLeftMouseDown, Quartz.kCGEventLeftMouseUp):
        Quartz.CGEventPost(Quartz.kCGHIDEventTap,
                           Quartz.CGEventCreateMouseEvent(None, t, (x, y), Quartz.kCGMouseButtonLeft))
        time.sleep(0.1)


def main_window_id(pid):
    import Quartz
    best = None
    for w in Quartz.CGWindowListCopyWindowInfo(Quartz.kCGWindowListOptionOnScreenOnly, Quartz.kCGNullWindowID):
        if w.get("kCGWindowOwnerPID") != pid or w.get("kCGWindowLayer", 0) != 0:
            continue
        b = w["kCGWindowBounds"]
        area = b["Width"] * b["Height"]
        if best is None or area > best[0]:
            best = (area, w["kCGWindowNumber"])
    return best[1] if best else None


# ------------------------------------------------------- multi-document helpers

def front_document_window(pid):
    return (f'(item (my frontdoc(every window of (first process whose unix id is {pid}))) '
            f'of (every window of (first process whose unix id is {pid})))')


def front_title(pid):
    try:
        return osa_se(f'get name of {front_document_window(pid)}')
    except RuntimeError:
        return ""


def set_front_window(pid, w, timeout=10.0):
    """Give the FRONT document window the bench frame. With several windows of
    one size, `largest_window` cannot tell them apart, and excise cascades a new
    window 28 pt from its origin; every window of a multi-document run is put
    on the same frame so page areas (and the speed bench's capture region)
    stay comparable."""
    win = front_document_window(pid)
    deadline = time.time() + timeout
    while True:
        try:
            osa_se(f'set position of {win} to {{{w["x"]}, {w["y"]}}}\n'
                   f'set size of {win} to {{{w["width"]}, {w["height"]}}}')
            return
        except RuntimeError:
            if time.time() > deadline:
                raise
            time.sleep(0.5)


def document_windows(pid):
    """On-screen, document-sized, layer-0 windows of `pid`. A native tab that is
    not selected is ordered out, so N tabs count as one window."""
    import Quartz
    n = 0
    for w in Quartz.CGWindowListCopyWindowInfo(Quartz.kCGWindowListOptionOnScreenOnly, Quartz.kCGNullWindowID):
        if w.get("kCGWindowOwnerPID") != pid or w.get("kCGWindowLayer", 0) != 0:
            continue
        b = w["kCGWindowBounds"]
        if b["Width"] >= 400 and b["Height"] >= 300:
            n += 1
    return n


def system_tabbing():
    """The user's 'Prefer tabs when opening documents' setting. Read only."""
    r = sh(["defaults", "read", "-g", "AppleWindowTabbingMode"])
    return r.stdout.strip() if r.returncode == 0 and r.stdout.strip() else "fullscreen"


def expected_layout(config, tabbing):
    """'tabs' or 'windows'. Preview turns new windows into native tabs when the
    system setting says always; excise has only its own tabs (#2457)."""
    if config["app"] != "excise" and config["layout"] == "windows" and tabbing == "always":
        return "tabs"
    return config["layout"]


def open_more(app, doc_copy, excise_app):
    """Hand a document to the RUNNING instance: `open -a` without `-n`.
    preflight(multi=True) refuses when any other instance of the app is up,
    so the only candidate is the one under test."""
    bundle = str(pathlib.Path(excise_app).resolve()) if app["launch"] == "exec" else app["bundlePath"]
    sh(["open", "-a", bundle, str(doc_copy)], check=True)


def title_shows(app_id, title, stem, previous):
    """Does the front window's title name this document? Acrobat titles a
    window with the PDF's /Title, not the file name, so for Acrobat the test is
    only that the title is a document's and changed."""
    if not title:
        return False
    if app_id == "acrobat":
        return (title not in ("Acrobat", "Adobe Acrobat") and not title.startswith("Welcome")
                and title != previous)
    return stem in title


_LIBC = None


def responsible_pid(pid):
    """The pid macOS holds responsible for `pid` (XPC services map to their client app)."""
    global _LIBC
    import ctypes
    if _LIBC is None:
        _LIBC = ctypes.CDLL(None)
        _LIBC.responsibility_get_pid_responsible_for_pid.argtypes = [ctypes.c_int]
        _LIBC.responsibility_get_pid_responsible_for_pid.restype = ctypes.c_int
    return _LIBC.responsibility_get_pid_responsible_for_pid(pid)


def cpu_seconds(t):
    # ps `time` on macOS: "M:SS.ss" or "H:MM:SS"
    parts = t.strip().split(":")
    try:
        vals = [float(p) for p in parts]
    except ValueError:
        return 0.0
    s = 0.0
    for v in vals:
        s = s * 60 + v
    return s


def ps_table():
    r = sh(["ps", "-axww", "-o", "pid=,ppid=,rss=,time=,comm="])
    rows = {}
    for line in r.stdout.splitlines():
        m = re.match(r"\s*(\d+)\s+(\d+)\s+(\d+)\s+(\S+)\s+(.*)$", line)
        if m:
            pid, ppid, rss, t, comm = m.groups()
            rows[int(pid)] = {"ppid": int(ppid), "rssKB": int(rss), "cpu": cpu_seconds(t), "comm": comm}
    return rows


def footprints(pids):
    """Per-process phys_footprint and its peak, via `footprint -j` (~35 ms)."""
    pids = [p for p in pids if p]
    if not pids:
        return {}
    out = f"/tmp/reader-bench-fp-{os.getpid()}.json"
    args = ["footprint", "-f", "bytes", "--noCategories", "-j", out]
    for p in pids:
        args += ["-p", str(p)]
    sh(args, timeout=30)
    try:
        d = json.load(open(out))
    except Exception:
        return {}
    res = {}
    for proc in d.get("processes", []):
        aux = proc.get("auxiliary", {})
        res[proc["pid"]] = {"fp": aux.get("phys_footprint", proc.get("footprint", 0)),
                            "peak": aux.get("phys_footprint_peak", 0)}
    return res


# ------------------------------------------------------------ page labels
# Acrobat's page box shows the page LABEL (/PageLabels), not the physical index. The
# 455-page book's labels run i, ii, i, ii, iii ... then restart per chapter, so
# physical page 1 shows "i", physical 31 shows "7" and the last page (455) shows "446".
# The harness compared those against physical numbers and marked three correct Acrobat
# runs as failures (2026-09-21). Expected values for Acrobat now come from the PDF.

def _roman(n):
    out = ""
    for v, r in [(1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"),
                 (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")]:
        while n >= v:
            out += r
            n -= v
    return out


def _roman_value(text):
    vals = {"i": 1, "v": 5, "x": 10, "l": 50, "c": 100, "d": 500, "m": 1000}
    if not text or any(ch not in vals for ch in text):
        return None
    total = 0
    for i, ch in enumerate(text):
        v = vals[ch]
        total += -v if i + 1 < len(text) and vals[text[i + 1]] > v else v
    return total if _roman(total) == text else None


def page_label_ranges(path):
    """The document's /PageLabels ranges (sorted), or None when it has none."""
    r = sh(["qpdf", "--json", "--json-key=pagelabels", str(path)])
    try:
        ranges = json.loads(r.stdout).get("pagelabels") or []
    except ValueError:
        return None
    return sorted(ranges, key=lambda x: x["index"]) or None


def page_label(ranges, physical):
    """The label string for a 1-based physical page."""
    i = physical - 1
    r = [x for x in ranges if x["index"] <= i][-1]
    lab = r["label"]
    prefix = lab.get("/P", "")
    prefix = prefix[2:] if prefix[:2] in ("u:", "b:") else prefix
    n = lab.get("/St", 1) + (i - r["index"])
    style = lab.get("/S")
    body = {"/D": str(n), "/r": _roman(n), "/R": _roman(n).upper()}.get(style, "")
    return prefix + body


def shown_page(app_id, doc, physical):
    """The number the app's page box will DISPLAY for a physical page. Only Acrobat
    shows labels as its page number; the others show physical numbers (Preview, Chrome
    read 455 of 455 on the book; excise shows the label with the physical page in
    parentheses, which ocr_page reads). None when the label has no numeric value."""
    ranges = doc.get("labelRanges") if doc else None
    if app_id != "acrobat" or not ranges:
        return physical
    label = page_label(ranges, physical)
    return int(label) if label.isdigit() else _roman_value(label.lower())


def ocr_page(png, region):
    """Read the physical page out of a window screenshot region. excise shows a
    document's page label with the physical page in parentheses ("Page iv (4 of
    455)"), so a parenthesised "N of M" wins over 'Page N'; then 'Page N', then a
    bare 'N of M' / 'N / M'. Tesseract reads that "of" as "0f" in the status bar."""
    crop = png.with_suffix(".page.png")
    x, y, w, h = region
    sh(["sips", "-c", str(h), str(w), "--cropOffset", str(y), str(x), str(png), "--out", str(crop)])
    r = sh(["tesseract", str(crop), "-", "--psm", "6"])
    text = r.stdout
    m = (re.search(r"\(\s*(\d+)\s*(?:of|0f|/)\s*\d+\s*\)", text)
         or re.search(r"Page\s+(\d+)", text)
         or re.search(r"(\d+)\s*(?:/|of|0f)\s*\d+", text))
    return (int(m.group(1)) if m else None), text.strip()


def ocr_acrobat_page_box(png, win):
    """Acrobat's current-page box: white digits in a bordered dark box on the
    right rail. Plain OCR misreads it; inverted, thresholded and enlarged it
    read 1, 4, 8, 31, 126 and 1 correctly (2026-09-16). Geometry is for the
    bench's 1200x800 window at 2x."""
    from PIL import Image, ImageOps
    W, H = win["width"] * 2, win["height"] * 2
    box = (W - 74, int(H * 0.65125), W - 22, int(H * 0.65125) + 50)
    im = Image.open(png).convert("L").crop(box)
    im = ImageOps.invert(im).point(lambda v: 255 if v > 150 else 0)
    # The box is not always dark: with two tabs open (2026-09-17, multi-document
    # speed run) Acrobat drew it light with a dark digit, and the inverted crop
    # came out white-on-black, which tesseract reads as nothing. Tesseract wants
    # dark text on a light field, so flip a mostly-dark crop back.
    if sum(im.getdata()) / (255 * im.width * im.height) < 0.5:
        im = ImageOps.invert(im)
    im = ImageOps.expand(im.resize((im.width * 4, im.height * 4)), border=40, fill=255)
    out = png.with_suffix(".pagebox.png")
    im.save(out)
    text = sh(["tesseract", str(out), "-", "--psm", "7",
               "-c", "tessedit_char_whitelist=0123456789"]).stdout.strip()
    if not text.isdigit():
        # On a document with roman page labels (the 455-page book: physical page 1
        # is labelled "i") the box shows a lowercase roman numeral, and the digit
        # whitelist above turns it into NOTHING. Read it without the whitelist and
        # accept only "i" (value 1). NOT a thin "1" (I first misdiagnosed it as
        # that): Acrobat reads 1 correctly on every unlabelled document.
        raw = sh(["tesseract", str(out), "-", "--psm", "7"]).stdout.strip()
        if raw in ("i", "I", "l", "|", "!", "1"):
            return 1, f"1 (read as {raw!r})"
    return (int(text) if text.isdigit() else None), text


def ocr_chrome_page_box(png):
    """Chrome's current-page input in its PDF toolbar: light digits on a dark
    field. Read OFF the 1200x800 bench window at 2x (retina px); the PDF toolbar
    sits at a fixed offset under the tab strip and address bar. Reading the whole
    "N / M" strip returned "1 1126 -" (2026-09-21); this box alone, inverted,
    enlarged and digit-whitelisted, read 4, 7 and 7 correctly against screenshots."""
    from PIL import Image, ImageOps
    from collections import Counter
    base = ImageOps.invert(Image.open(png).convert("L").crop((748, 204, 812, 258)))
    # Hard black-on-white: a lone "1" in the grey-on-grey inverted box read as
    # NOTHING (w9 verify-start and back-at-start, 2026-09-21) while "6" and "7"
    # read fine. One reading is not enough either: the 455-page book's last page
    # read "459" once (a 5 taken for a 9) on a document that has no page 459, so
    # the box is read at several thresholds and sizes and the MAJORITY wins.
    reads = []
    for thr in (110, 90, 130):
        for scale in (5, 7):
            # Enlarge FIRST (smooth), threshold after: thresholding the small
            # crop and then enlarging turns anti-aliased edges into blocks and
            # made 455 read as 459.
            im = base.resize((base.width * scale, base.height * scale), Image.LANCZOS)
            im = im.point(lambda v, t=thr: 0 if v < t else 255)
            im = ImageOps.expand(im, border=40, fill=255)
            out = png.with_suffix(f".pagebox.{thr}.{scale}.png")
            im.save(out)
            text = sh(["tesseract", str(out), "-", "--psm", "7",
                       "-c", "tessedit_char_whitelist=0123456789"]).stdout.strip()
            out.unlink(missing_ok=True)
            if text.isdigit():
                reads.append(int(text))
    if not reads:
        return None, ""
    (page, votes), = Counter(reads).most_common(1)
    return page, f"{page} ({votes}/{len(reads)} readings agree; all: {reads})"


# Firefox profile prefs: nothing that shows a dialog, opens a second tab or
# starts a background update, so the run measures the PDF viewer and nothing else.
# NOTE (2026-10-17): the "Update available" doorhanger that grabs keyboard focus after ~10 s comes from the INSTALLED
# Firefox's own pending-update state, not the profile, so no profile pref turns it off (tried app.update.*, and
# clicking Dismiss). What works: run Firefox in its own bench invocation (`--apps firefox`), where keys land.
# A system-wide fix (policies.json DisableAppUpdate, or installing the update) changes the user's Firefox: ask first.
FIREFOX_USER_JS = """\
user_pref("browser.shell.checkDefaultBrowser", false);
user_pref("browser.shell.didSkipDefaultBrowserCheckOnFirstRun", true);
user_pref("browser.aboutwelcome.enabled", false);
user_pref("browser.startup.homepage_override.mstone", "ignore");
user_pref("startup.homepage_welcome_url", "");
user_pref("startup.homepage_welcome_url.additional", "");
user_pref("trailhead.firstrun.didSeeAboutWelcome", true);
user_pref("browser.tabs.warnOnClose", false);
user_pref("browser.warnOnQuit", false);
user_pref("browser.warnOnQuitShortcut", false);
user_pref("browser.disableResetPrompt", true);
user_pref("browser.uitour.enabled", false);
user_pref("app.update.auto", false);
user_pref("app.update.enabled", false);
user_pref("app.update.disabledForTesting", true);
user_pref("browser.startup.page", 0);
user_pref("browser.startup.homepage", "about:blank");
user_pref("browser.newtabpage.activity-stream.feeds.section.topstories", false);
user_pref("browser.newtabpage.activity-stream.feeds.topsites", false);
user_pref("browser.newtabpage.activity-stream.feeds.weatherfeed", false);
user_pref("browser.newtabpage.activity-stream.showSponsored", false);
user_pref("browser.newtabpage.activity-stream.showSponsoredTopSites", false);
user_pref("browser.newtabpage.activity-stream.showWeather", false);
user_pref("browser.newtabpage.activity-stream.discoverystream.enabled", false);
user_pref("browser.newtabpage.activity-stream.system.showSponsored", false);
user_pref("browser.urlbar.suggest.searches", false);
user_pref("browser.urlbar.suggest.quicksuggest.sponsored", false);
user_pref("browser.urlbar.suggest.quicksuggest.nonsponsored", false);
user_pref("browser.search.suggest.enabled", false);
user_pref("network.captive-portal-service.enabled", false);
user_pref("network.connectivity-service.enabled", false);
user_pref("network.prefetch-next", false);
user_pref("extensions.update.enabled", false);
user_pref("extensions.getAddons.cache.enabled", false);
user_pref("browser.safebrowsing.malware.enabled", false);
user_pref("browser.safebrowsing.phishing.enabled", false);
user_pref("browser.search.update", false);
user_pref("toolkit.telemetry.enabled", false);
user_pref("toolkit.telemetry.unified", false);
user_pref("browser.discovery.enabled", false);
user_pref("browser.vpn_promo.enabled", false);
user_pref("browser.promo.focus.enabled", false);
user_pref("browser.promo.pin.enabled", false);
user_pref("browser.toolbars.bookmarks.visibility", "never");
user_pref("app.update.doorhanger", false);
user_pref("app.update.suppressPrompts", true);
user_pref("app.update.checkInstallTime", false);
user_pref("app.update.background.enabled", false);
user_pref("app.update.staging.enabled", false);
user_pref("browser.messaging-system.whatsNewPanel.enabled", false);
user_pref("browser.bookmarks.addedImportButton", false);
user_pref("datareporting.policy.dataSubmissionEnabled", false);
user_pref("datareporting.healthreport.uploadEnabled", false);
user_pref("toolkit.telemetry.reportingpolicy.firstRun", false);
user_pref("browser.newtabpage.enabled", false);
user_pref("browser.preonboarding.enabled", false);
user_pref("browser.startup.upgradeDialog.enabled", false);
user_pref("termsofuse.bypassNotification", true);
user_pref("termsofuse.acceptedVersion", 99);
user_pref("termsofuse.acceptedDate", "1760000000000");
user_pref("browser.privacySegmentation.preferences.show", false);
user_pref("datareporting.policy.firstRunURL", "");
user_pref("datareporting.policy.dataSubmissionPolicyBypassNotification", true);
user_pref("datareporting.policy.dataSubmissionPolicyAccepted", true);
user_pref("datareporting.policy.dataSubmissionPolicyNotifiedTime", "1760000000000");
user_pref("datareporting.policy.currentPolicyVersion", 99);
user_pref("datareporting.policy.minimumPolicyVersion", 1);
user_pref("datareporting.policy.dataSubmissionPolicyAcceptedVersion", 99);
user_pref("browser.messaging-system.whatsNewPanel.enabled", false);
user_pref("messaging-system.rsexperimentloader.enabled", false);
user_pref("browser.search.serpEventTelemetry.enabled", false);
"""

# Firefox's toolbar page-number box, in retina pixels of the 1200x800 window
# screenshot (x0, y0, x1, y1). CALIBRATED in the probe below; see DRIVING NOTES.
FIREFOX_PAGE_BOX = (378, 198, 460, 226)
FIREFOX_INFOBAR_PX = 78
FIREFOX_INFOBAR_PROBE = (1500, 212)


def ocr_firefox_page_box(png):
    """pdf.js's current-page input. Read at several thresholds, both polarities
    (the toolbar follows the system theme) and sizes, majority wins, as Chrome's."""
    from PIL import Image, ImageOps
    from collections import Counter
    gray = Image.open(png).convert("L")
    # A first-run "Privacy Notice updated" infobar sits above the PDF toolbar in a
    # fresh profile and could not be switched off by any pref tried (three
    # attempts, 2026-10-13). It is 78 px (retina) tall and lighter than the
    # toolbar (luminance 38 against 15 at the sampled point), and it may go away
    # mid-run, so each read checks for it and moves the crop.
    x0, y0, x1, y1 = FIREFOX_PAGE_BOX
    dy = FIREFOX_INFOBAR_PX if gray.getpixel(FIREFOX_INFOBAR_PROBE) > 26 else 0
    base = gray.crop((x0, y0 + dy, x1, y1 + dy))
    reads = []
    # Light digits on a dark field is the system dark theme this bench runs in;
    # the other polarity only adds misreads (3, 4, 8 for a 1, 1, 6), so it is
    # tried only when the first reads nothing at all (a light theme).
    for invert in (True, False):
        if reads:
            break
        src = ImageOps.invert(base) if invert else base
        for thr in (70, 90, 110, 130, 150):
            for scale in (4, 6, 8):
                im = src.resize((src.width * scale, src.height * scale), Image.LANCZOS)
                im = im.point(lambda v, t=thr: 0 if v < t else 255)
                im = ImageOps.expand(im, border=40, fill=255)
                out = png.with_suffix(f".pagebox.{int(invert)}.{thr}.{scale}.png")
                im.save(out)
                text = sh(["tesseract", str(out), "-", "--psm", "7",
                           "-c", "tessedit_char_whitelist=0123456789"]).stdout.strip()
                out.unlink(missing_ok=True)
                if text.isdigit():
                    reads.append(int(text))
    if not reads:
        return None, ""
    (page, votes), = Counter(reads).most_common(1)
    return page, f"{page} ({votes}/{len(reads)} readings agree; all: {reads})"


def collect_app_area(run_dir):
    """Copy the app's log back next to the results, then delete its area."""
    area = app_area(run_dir)
    for f in list(area.glob("*.log")) + list(area.glob("*.jsonl")):
        shutil.copyfile(f, pathlib.Path(run_dir) / f.name)
    shutil.rmtree(area, ignore_errors=True)


def app_area(run_dir):
    """Where the APP under test reads and writes: its isolated HOME, its log and
    the document copy. Never under ~/Documents: macOS protects that folder, and
    every rebuild of the ad-hoc-signed bundle is a new app to it, so the app's
    first file read there blocks on an "Excise would like to access files in
    your Documents folder" prompt (2026-09-17: four launches stuck in
    WindowSettingsFile.Load until killed). Results stay in logs/; only the files
    the app itself touches live here."""
    rel = pathlib.Path(run_dir).resolve().relative_to(ROOT / "logs")
    area = pathlib.Path("/private/tmp/excise-reader-bench") / rel
    area.mkdir(parents=True, exist_ok=True)
    return area


# ----------------------------------------------------------------- sampler

class Tracker:
    """Owns the set of processes attributed to one app and samples them."""

    def __init__(self, app_cfg, main_pid, baseline_pids, t0):
        self.cfg = app_cfg
        self.main = main_pid
        self.baseline = baseline_pids
        self.t0 = t0
        self.known = {}        # pid -> {comm, firstSeen, lastSeen, cpu, rssKB}
        self.samples = []
        self.lock = threading.Lock()
        self.stop = threading.Event()

    def candidates(self, table):
        """Processes macOS holds this app responsible for, plus descendants."""
        owned = {self.main}
        for pid in table:
            if pid != self.main and responsible_pid(pid) == self.main:
                owned.add(pid)
        changed = True
        while changed:
            changed = False
            for pid, r in table.items():
                if pid not in owned and r["ppid"] in owned:
                    owned.add(pid); changed = True
        return owned

    def sample(self, label=None):
        table = ps_table()
        now = time.time() - self.t0
        with self.lock:
            owned = self.candidates(table)
            for pid in owned:
                r = table.get(pid)
                if not r:
                    continue
                k = self.known.setdefault(pid, {"comm": r["comm"], "firstSeen": now})
                k.update(lastSeen=now, cpu=r["cpu"], rssKB=r["rssKB"])
            fps = footprints(sorted(p for p in owned if p in table))
            for pid, f in fps.items():
                k = self.known.get(pid)
                if k is not None:
                    k["peakFp"] = max(k.get("peakFp", 0), f["peak"])
            rec = {"t": round(now, 3), "label": label,
                   "procs": {str(p): {"rss": table[p]["rssKB"] * 1024, "cpu": table[p]["cpu"],
                                      "fp": fps.get(p, {}).get("fp")} for p in owned if p in table}}
            self.samples.append(rec)
            return rec

    def cpu_total(self, pids=None):
        with self.lock:
            return sum(k.get("cpu", 0) for p, k in self.known.items() if pids is None or p in pids)

    def loop(self, interval):
        while not self.stop.wait(interval):
            try:
                self.sample()
            except Exception as e:                      # a sampler must not kill a run
                self.samples.append({"t": time.time() - self.t0, "error": str(e)})


def wait_settled(tracker, settle):
    """Wait until the app's summed CPU stays under the threshold."""
    deadline = time.time() + settle["timeoutSeconds"]
    quiet = 0
    last_cpu, last_t = tracker.cpu_total(), time.time()
    while time.time() < deadline:
        time.sleep(1.0)
        tracker.sample()
        cpu, t = tracker.cpu_total(), time.time()
        pct = (cpu - last_cpu) / max(1e-6, t - last_t) * 100
        last_cpu, last_t = cpu, t
        quiet = quiet + 1 if pct < settle["cpuPercentBelow"] else 0
        if quiet >= settle["quietSeconds"]:
            return True
    return False


# ----------------------------------------------------------------- one run

class RunFailed(Exception):
    pass


def launch(app_id, app, doc_copy, run_dir, cfg, excise_app, extra_env=None, settings=None):
    """Launch every app the same way: `open -n -F -a <bundle>`.

    Launching excise directly (Popen) made this script's own process tree
    responsible for excise's helper services, so they would have been charged
    to nobody. Through `open`, launchd is the parent and each app is
    responsible for itself. excise's state goes to an isolated HOME (`--env`).
    `settings` adds keys to excise's seeded window.json (the multi-document
    set's DocumentOpenMode); it is written into that isolated HOME only.
    """
    before = set(ps_table())
    t0 = time.time()
    args = ["open", "-n", "-F"]
    if app["launch"] == "exec":
        bundle = str(pathlib.Path(excise_app).resolve())
        home = app_area(run_dir) / "home"
        conf = home / "Library/Application Support/Excise.App"
        conf.mkdir(parents=True, exist_ok=True)
        w = cfg["window"]
        (conf / "window.json").write_text(json.dumps(
            {"X": w["x"], "Y": w["y"], "Width": w["width"], "Height": w["height"], "IsMaximized": False,
             **(settings or {})}))
        log = str(app_area(run_dir) / "app.log")
        args += ["-a", bundle, "--env", f"HOME={home}", "--stdout", log, "--stderr", log]
        for k, v in (extra_env or {}).items():
            args += ["--env", f"{k}={v}"]
        # READER_BENCH_EXTRA_ENV="K=V K2=V2": experiments with an app setting without editing the bundle.
        for kv in os.environ.get("READER_BENCH_EXTRA_ENV", "").split():
            args += ["--env", kv]
        match = bundle + "/Contents/MacOS/Excise.App"
    elif app_id == "chrome":
        # A fresh profile per run, inside the deleted-after-run app area, so no
        # tab, zoom or PDF state carries between runs (or from the user's Chrome).
        profile = app_area(run_dir) / "chrome-profile"
        args += ["-a", app["bundlePath"], "--args", f"--user-data-dir={profile}",
                 "--no-first-run", "--no-default-browser-check",
                 f"--window-position={cfg['window']['x']},{cfg['window']['y']}",
                 f"--window-size={cfg['window']['width']},{cfg['window']['height']}"]
        match = None
    elif app_id == "firefox":
        # Same rule as Chrome: a fresh profile inside the deleted-after-run app
        # area, so nothing carries between runs or from the user's Firefox, and
        # -no-remote so the new instance never hands the file to a running one.
        profile = app_area(run_dir) / "firefox-profile"
        profile.mkdir(parents=True, exist_ok=True)
        (profile / "user.js").write_text(FIREFOX_USER_JS)
        args += ["-a", app["bundlePath"], "--args", "-no-remote", "-profile", str(profile)]
        match = None
    else:
        args += ["-a", app["bundlePath"]]
        match = None
    if doc_copy:
        target = doc_copy.as_uri() if app_id == "firefox" else str(doc_copy)
        args += (["--args"] if app["launch"] == "exec" else []) + [target]
    if app["launch"] == "exec" and os.environ.get("READER_BENCH_DIRECT") == "1":
        # EXPERIMENT: run the bundle's executable directly instead of through LaunchServices (`open`). Apple Developer
        # Forums thread 841189 reports one frame LESS input-to-display latency that way. Not how a user starts the app,
        # and it changes who is "responsible" for the process: for A/B measurement only.
        env = dict(os.environ, HOME=str(home))
        for k, v in (extra_env or {}).items():
            env[k] = v
        for kv in os.environ.get("READER_BENCH_EXTRA_ENV", "").split():
            k, _, v = kv.partition("=")
            env[k] = v
        proc = subprocess.Popen([bundle + "/Contents/MacOS/Excise.App"] + ([target] if doc_copy else []), env=env,
                                stdout=open(log, "ab"), stderr=subprocess.STDOUT, start_new_session=True)
        return proc.pid, before, t0
    sh(args, check=True)
    pid = None
    for _ in range(60):
        for p, r in ps_table().items():
            if p in before:
                continue
            if (match and r["comm"] == match) or (not match and r["comm"].endswith(app["processPath"])):
                pid = p
                break
        if pid:
            break
        time.sleep(0.5)
    if not pid:
        raise RunFailed("app process never appeared")
    return pid, before, t0


def wait_window(pid, timeout=60):
    deadline = time.time() + timeout
    while time.time() < deadline:
        if main_window_id(pid):
            return True
        time.sleep(0.5)
    return False


def quit_app(app, pid):
    try:
        if app["name"] == "Google Chrome":
            # Cmd+Q only shows Chrome's "hold Cmd+Q to quit" bubble.
            osa('tell application "System Events" to tell (first process whose unix id is '
                f'{pid}) to click menu item "Quit Google Chrome" of menu 1 of menu bar item '
                '"Chrome" of menu bar 1')
        else:
            keystroke(pid, "q")
    except RuntimeError:
        pass
    for _ in range(40):
        if pid not in ps_table():
            return True
        time.sleep(0.5)
    return False


def wait_helpers_exit(known, cap_seconds=10.0, poll_seconds=0.5):
    """After quit, give every process the run saw up to `cap_seconds` to exit, and return
    the pids still alive then. Returns as soon as all have gone, so a clean quit no longer
    costs a fixed 10 s; a helper that outlives the app is still found only after the full
    cap, the same rule the fixed sleep applied."""
    deadline = time.time() + cap_seconds
    while True:
        alive = set(ps_table())
        if not any(p in alive for p in known) or time.time() >= deadline:
            return alive
        time.sleep(poll_seconds)


def read_page(app_id, pid, run_dir, label, win_cfg):
    """Return (page, evidence). Preview reports it in the title; others by OCR."""
    wid = main_window_id(pid)
    png = run_dir / f"{label}.png"
    if wid:
        sh(["screencapture", "-x", "-o", "-l", str(wid), str(png)])
    if app_id == "preview":
        title = window_title(pid)
        m = re.search(r"Page (\d+) of (\d+)", title)
        if not m and re.search(r"\u2013 1 page$", title or ""):
            return 1, title  # a one-page document's title carries no "Page N of M"
        return (int(m.group(1)) if m else None), title
    if not png.exists():
        return None, "no screenshot"
    scale = 2
    if app_id == "excise":
        # status bar page indicator, bottom right (retina pixels)
        region = (int((win_cfg["width"] - 350) * scale), int((win_cfg["height"] - 45) * scale), 350 * scale, 45 * scale)
    elif app_id == "chrome":
        return ocr_chrome_page_box(png)
    elif app_id == "firefox":
        return ocr_firefox_page_box(png)
    else:
        return ocr_acrobat_page_box(png, win_cfg)
    return ocr_page(png, region)


def tolerated_start(app_id, label, page):
    """Preview reports the page occupying most of the view. Resizing its window
    right after opening shifts the scroll position, and on Altona's short
    landscape pages that makes page 2 the reported one (5 of 5 runs on
    2026-09-16; Home still reads page 1 later in the same run). The document is
    open and at its start, which is all verify-start is for."""
    return app_id == "preview" and label == "verify-start" and page == 2


def tolerated_end(app_id, page, expect, doc):
    """Chrome labels the page dominating the viewport. Altona ends in one large
    landscape page after sixteen tiny ones, so at the very end the label reads 16
    of 17 (2026-09-21: End -> 16). A document opts in with `endLabelLag` in
    bench.json (app -> pages), so a one-page under-step on any other document
    still FAILS. The tolerated step is recorded in the step's note."""
    lag = (doc.get("endLabelLag") or {}).get(app_id, 0)
    return bool(lag) and expect == doc["pages"] and page is not None and 0 < expect - page <= lag


def one_run(app_id, app, doc, repeat, out, cfg, excise_app, extra_env=None):
    run_dir = out / app_id / (doc["id"] if doc else "empty") / f"r{repeat}"
    run_dir.mkdir(parents=True, exist_ok=True)
    doc_copy = None
    if doc:
        # A fresh path per run: no app can restore a last page or zoom for it.
        doc_copy = app_area(run_dir) / f"{doc['id']}-{app_id}-r{repeat}-{int(time.time())}.pdf"
        shutil.copyfile(ROOT / doc["path"], doc_copy)

    steps, failures = [], []
    # Per-app, per-document adjustments (bench.json settleByDoc / pageStepSecondsByDoc):
    # they only ever GIVE AN APP MORE TIME on a document where it demonstrably could
    # not keep up (Acrobat never went quiet within 60 s of opening the 10 MB scan, and
    # dropped page-turn keys sent 4 per second on the 455-page book), so nothing is
    # tuned to flatter an app. A run that used an override records it in result.json.
    settle = {**cfg["settle"], **((app.get("settleByDoc") or {}).get(doc["id"], {}) if doc else {})}
    nk = app["nextPage"]              # replaced below for a document with a nextPageByDoc override
    step_gap = ((app.get("pageStepSecondsByDoc") or {}).get(doc["id"], cfg["pageStepSeconds"])) if doc else cfg["pageStepSeconds"]
    park_pointer()
    pid, before, t0 = launch(app_id, app, doc_copy, run_dir, cfg, excise_app, extra_env)
    tracker = Tracker(app, pid, before, t0)
    sampler = threading.Thread(target=tracker.loop, args=(1.0,), daemon=True)
    sampler.start()

    def boundary(label, ok=True, note=None, page=None, expect=None):
        rec = tracker.sample(label)
        steps.append({"step": label, "t": rec["t"], "ok": ok, "note": note,
                      "page": page, "expectPage": expect})
        if not ok:
            failures.append(label)

    def verify_open(label):
        """The document must really be open: a page indicator alone reads "Page 1"
        on excise's empty window too."""
        stem = doc_copy.stem
        if app_id == "preview":
            title = window_title(pid)
            ok, evidence = stem in title, title
        elif app_id == "excise":
            png = run_dir / f"{label}.png"
            wid = main_window_id(pid)
            if wid:
                sh(["screencapture", "-x", "-o", "-l", str(wid), str(png)])
            crop = png.with_suffix(".title.png")
            # The title bar right of the traffic-light buttons (which end near x=135
            # px and confuse OCR). The ReadyToRun build centers the title (x~1000)
            # but the NativeAOT build left-aligns it (x~168), so a crop that started
            # 300 px in cut "w9-excise" off the NativeAOT title and every document
            # run failed document-open (2026-10-15).
            sh(["sips", "-c", "70", str(cfg["window"]["width"] * 2 - 600), "--cropOffset", "0", "150",
                str(png), "--out", str(crop)])
            evidence = sh(["tesseract", str(crop), "-", "--psm", "7"]).stdout.strip()
            ok = "No document" not in evidence and stem.split("-")[0] in evidence
        elif app_id in ("chrome", "firefox"):
            # The tab is titled with the PDF's /Title (or the file name); a failed
            # load or a blank tab reads "New Tab" / "Untitled" or shows the URL.
            # Firefox names a window with no page "Mozilla Firefox" alone.
            title = window_title(pid)
            ok = bool(title) and not title.startswith(("New Tab", "Untitled", "Mozilla Firefox", "Welcome")) \
                and stem not in ("",) and "chrome://" not in title and "about:" not in title
            evidence = title
        else:
            # Acrobat titles the window with the PDF's /Title, not the file name,
            # and names its Home window "Acrobat".
            title = window_title(pid)
            ok = bool(title) and title not in ("Acrobat", "Adobe Acrobat") and not title.startswith("Welcome")
            evidence = title
        boundary(label, ok=ok, note=None if ok else f"document not open: {evidence[:80]!r}")
        if not ok:
            raise RunFailed(f"{label}: document not open")

    def verify(label, expect):
        physical = expect
        expect = shown_page(app_id, doc, physical)
        if expect is None:
            boundary(label, ok=False, note=f"physical page {physical} has a label with no numeric value; cannot verify")
            return
        page, evidence = read_page(app_id, pid, run_dir, label, cfg["window"])
        tolerated = page != expect and tolerated_end(app_id, page, expect, doc)
        ok = page == expect or tolerated_start(app_id, label, page) or tolerated
        boundary(label, ok=ok, page=page, expect=expect,
                 note=("tolerated: end-of-document label reads pages-%d (endLabelLag)" % (expect - page)) if tolerated
                 else None if ok else f"expected page {expect}, read {page!r} from {evidence[:80]!r}")

    try:
        # An EMPTY launch is each app's natural empty state, whatever that is:
        # excise shows its window, Acrobat its Home screen, and Preview only an
        # Open panel -- which belongs to a helper process, not to Preview. So
        # only a document run requires, and sizes, a window of the app's own.
        if doc is not None:
            if not wait_window(pid):
                raise RunFailed("no window within 60 s")
            try:
                set_window(pid, cfg["window"])
            except RuntimeError as e:
                raise RunFailed(f"could not size the window: {e}")
        else:
            time.sleep(5)
        settled = wait_settled(tracker, settle)
        boundary("opened", ok=settled, note=None if settled else "never settled")

        if doc is None:
            time.sleep(30); boundary("idle-30s")
        else:
            verify_open("document-open")
            if app.get("clickToFocus"):
                # Left page margin: a click on page content can hit a form field
                # (ds11) or a link (business) and move focus or the tab. The title
                # must be unchanged afterwards, or the run is void.
                focus = app["clickToFocus"]
                title_before = window_title(pid)
                front(pid)
                click_in_window(cfg["window"], focus["xFraction"], focus["yFraction"])
                time.sleep(1.0)
                if window_title(pid) != title_before:
                    raise RunFailed("the focus click changed the window title")
            verify("verify-start", 1)
            # A per-document key where the app's normal one is consumed by the page:
            # Acrobat's Right arrow moves inside a focused AcroForm field instead of
            # turning the page (ds11: still page 1 after 30 presses, while End and
            # Home worked), so `nextPageByDoc` swaps in Page Down for that document.
            nk = (app.get("nextPageByDoc") or {}).get(doc["id"], app["nextPage"])
            key(pid, nk["keyCode"], nk["modifiers"], repeat=30, gap=step_gap)
            wait_settled(tracker, settle)
            verify("paged-30", 31 if doc["pages"] >= 31 else doc["pages"])
            time.sleep(20); boundary("idle-20s-after-paging")

            key(pid, 119)                               # End
            wait_settled(tracker, settle)
            verify("at-end", doc["pages"])
            key(pid, 115)                               # Home
            wait_settled(tracker, settle)
            verify("back-at-start", 1)
            time.sleep(30); boundary("idle-30s")

            keystroke(pid, "w")                         # close the document
            wait_settled(tracker, settle)
            time.sleep(20); boundary("closed-idle-20s")
            # A second, later after-close sample: Altona's 20 s figure caught the
            # idle trim mid-flight on 2026-09-17 (render-ahead lane), so 20 s alone
            # can read a still-falling footprint as the settled one (#1496).
            time.sleep(25); boundary("closed-idle-45s")
    except (RunFailed, RuntimeError, subprocess.TimeoutExpired) as e:
        failures.append(f"aborted: {e}")
    finally:
        if any("no window" in f for f in failures) and pid in ps_table():
            # A launch that never shows a window is a finding, not noise: excise
            # hung once in ~10 launches on 2026-09-16 right after "Creating main
            # window", at 0.28 s CPU in 77 s. Capture where it is stuck before
            # the process is killed.
            sh(["sample", str(pid), "3", "-file", str(run_dir / "hang.sample.txt")], timeout=60)
            if app_id == "excise":
                stack = sh([os.path.expanduser("~/.dotnet/tools/dotnet-stack"), "report", "-p", str(pid)], timeout=60)
                (run_dir / "hang.dotnet-stack.txt").write_text(stack.stdout + stack.stderr)
        pre_quit = tracker.sample("pre-quit")
        quit_t = time.time() - t0
        clean = quit_app(app, pid)
        tracker.stop.set()
        sampler.join(timeout=5)
        if not clean:
            failures.append("did not quit within 20 s; killed")
            try:
                os.kill(pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        alive_after = wait_helpers_exit(tracker.known)
        collect_app_area(run_dir)

    # Attribution was decided per sample by responsibility, so every process
    # ever seen is owned. Helpers that OUTLIVED the app are reported, because
    # a pooled service still holding memory after quit is worth knowing.
    owned = list(tracker.known)
    excluded = [{"pid": p, "comm": k["comm"]} for p, k in tracker.known.items()
                if p != pid and p in alive_after]
    result = {
        "app": app_id, "doc": doc["id"] if doc else "empty", "repeat": repeat,
        "mainPid": pid, "failures": failures, "steps": steps,
        "owned": {str(p): tracker.known[p] for p in owned},
        "ownedButOutlivedApp": excluded,
        "samples": tracker.samples, "quitAt": quit_t,
        "load1": os.getloadavg()[0],
        "overrides": {"settle": settle if settle != cfg["settle"] else None,
                      "pageStepSeconds": step_gap if step_gap != cfg["pageStepSeconds"] else None,
                      "nextPage": nk if doc and nk != app["nextPage"] else None},
    }
    (run_dir / "result.json").write_text(json.dumps(result, indent=1))
    print(f"  {app_id:8} {result['doc']:7} r{repeat}  "
          f"{'OK' if not failures else 'FAIL ' + '; '.join(failures)}", flush=True)
    return result


# ------------------------------------------------------- one multi-document run

MULTI_DOC_KEY = "multi3"
MULTI_LABELS = ["opened-1", "opened-2", "opened-3", "idle-30s-3open", "closed-one-20s", "closed-one-45s"]


def multi_config(cfg, config_id):
    return next(c for c in cfg["multiDocument"]["configs"] if c["id"] == config_id)


def multi_settings(config):
    """excise's Preferences > Documents > Open Documents In, as window.json spells it."""
    return {"DocumentOpenMode": config["openMode"]} if config.get("openMode") else None


def open_and_verify(app_id, app, pid, doc_copy, k, layout, previous_title, excise_app, cfg, first=False, timeout=60):
    """Open the k-th document (the first came with the launch) and wait until
    the front window names it AND the window count matches the layout.
    Returns (ok, title, windows, note)."""
    if not first:
        open_more(app, doc_copy, excise_app)
    want_windows = k if layout == "windows" else 1
    deadline = time.time() + timeout
    title, windows = "", 0
    while time.time() < deadline:
        park_pointer()
        title, windows = front_title(pid), document_windows(pid)
        if title_shows(app_id, title, doc_copy.stem, previous_title) and windows == want_windows:
            break
        time.sleep(0.5)
    else:
        return False, title, windows, (f"document {k} not shown as expected within {timeout} s: "
                                       f"front title {title[:60]!r}, {windows} window(s), wanted {want_windows} ({layout})")
    try:
        set_front_window(pid, cfg["window"])
    except RuntimeError as e:
        return False, title, windows, f"could not size window {k}: {e}"
    return True, title, windows, None


def multi_run(config, app, docs, repeat, out, cfg, excise_app, tabbing):
    app_id = config["app"]
    layout = expected_layout(config, tabbing)
    run_dir = out / config["id"] / MULTI_DOC_KEY / f"r{repeat}"
    run_dir.mkdir(parents=True, exist_ok=True)
    stamp = int(time.time())
    copies = []
    for d in docs:
        c = app_area(run_dir) / f"{d['id']}-{config['id']}-r{repeat}-{stamp}.pdf"
        shutil.copyfile(ROOT / d["path"], c)
        copies.append(c)

    steps, failures, layout_seen = [], [], []
    park_pointer()
    pid, before, t0 = launch(app_id, app, copies[0], run_dir, cfg, excise_app,
                             settings=multi_settings(config))
    tracker = Tracker(app, pid, before, t0)
    sampler = threading.Thread(target=tracker.loop, args=(1.0,), daemon=True)
    sampler.start()

    def boundary(label, ok=True, note=None, **extra):
        rec = tracker.sample(label)
        steps.append({"step": label, "t": rec["t"], "ok": ok, "note": note, **extra})
        if not ok:
            failures.append(f"{label}: {note}")
            raise RunFailed(f"{label}: {note}")

    try:
        if not wait_window(pid):
            raise RunFailed("no window within 60 s")
        try:
            set_window(pid, cfg["window"])
        except RuntimeError as e:
            raise RunFailed(f"could not size the window: {e}")
        title = ""
        titles = []
        for k, copy in enumerate(copies, start=1):
            ok, title, windows, note = open_and_verify(
                app_id, app, pid, copy, k, layout, title, excise_app, cfg, first=(k == 1))
            layout_seen.append(windows)
            titles.append(title)
            if ok and not wait_settled(tracker, cfg["settle"]):
                ok, note = False, "never settled"
            boundary(f"opened-{k}", ok=ok, note=note, title=title, windows=windows)

        time.sleep(30); boundary("idle-30s-3open")

        keystroke(pid, "w")                             # close the front (third) document
        want = (len(copies) - 1) if layout == "windows" else 1
        deadline = time.time() + 30
        while time.time() < deadline:
            park_pointer()
            title, windows = front_title(pid), document_windows(pid)
            # The front window must now show an EARLIER document, and a tabs
            # layout keeps one window either way. Acrobat titles by /Title,
            # never the file name, so "the third's stem is gone" could not
            # fail there: it must show a title seen for an earlier document.
            # excise and Preview name the file (Preview adds the page).
            if app_id == "acrobat":
                earlier = title in titles[:-1] and title != titles[-1]
            else:
                earlier = (any(c.stem in title for c in copies[:-1])
                           and copies[-1].stem not in title)
            if title and earlier and windows == want:
                break
            time.sleep(0.5)
        else:
            boundary("closed-one", ok=False,
                     note=f"third document still shown or wrong layout: {title[:60]!r}, {windows} window(s), wanted {want}")
        wait_settled(tracker, cfg["settle"])
        time.sleep(20); boundary("closed-one-20s", title=title, windows=windows)
        time.sleep(25); boundary("closed-one-45s")
    except (RunFailed, RuntimeError, subprocess.TimeoutExpired) as e:
        if not any(str(e) in f for f in failures):
            failures.append(f"aborted: {e}")
    finally:
        tracker.sample("pre-quit")
        quit_t = time.time() - t0
        clean = quit_app(app, pid)
        tracker.stop.set()
        sampler.join(timeout=5)
        if not clean:
            failures.append("did not quit within 20 s; killed")
            try:
                os.kill(pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        alive_after = wait_helpers_exit(tracker.known)
        collect_app_area(run_dir)

    result = {
        "kind": "multi", "config": config["id"], "app": config["id"], "appId": app_id,
        "doc": MULTI_DOC_KEY, "docs": [d["id"] for d in docs], "repeat": repeat,
        "systemTabbing": tabbing, "layoutExpected": layout, "windowsAfterOpen": layout_seen,
        "mainPid": pid, "failures": failures, "steps": steps,
        "owned": {str(p): k for p, k in tracker.known.items()},
        "ownedButOutlivedApp": [{"pid": p, "comm": k["comm"]} for p, k in tracker.known.items()
                                if p != pid and p in alive_after],
        "samples": tracker.samples, "quitAt": quit_t, "load1": os.getloadavg()[0],
    }
    (run_dir / "result.json").write_text(json.dumps(result, indent=1))
    print(f"  {config['id']:15} {MULTI_DOC_KEY} r{repeat}  "
          f"{'OK' if not failures else 'FAIL ' + '; '.join(failures)}", flush=True)
    return result


def summarize_multi(out, results):
    """Markdown lines and JSON rows for the multi-document set."""
    rows = {}
    for r in results:
        owned = set(r["owned"])
        row = rows.setdefault(r["config"], {"runs": 0, "failed": 0, "at": {}, "idleCpu": [], "peakFp": [],
                                            "procCount": [], "layout": set(), "tabbing": set()})
        row["runs"] += 1
        row["layout"].add(f"{r['layoutExpected']} {r['windowsAfterOpen']}")
        row["tabbing"].add(r["systemTabbing"])
        if r["failures"]:
            row["failed"] += 1
            continue
        labelled = {s["label"]: s for s in r["samples"] if s.get("label")}
        for lb in MULTI_LABELS:
            if lb in labelled:
                row["at"].setdefault(lb, []).append(totals(labelled[lb], owned)[0] / MB)
        a, b = labelled.get("opened-3"), labelled.get("idle-30s-3open")
        if a and b:
            ca = sum(v["cpu"] for p, v in a["procs"].items() if p in owned)
            cb = sum(v["cpu"] for p, v in b["procs"].items() if p in owned)
            row["idleCpu"].append((cb - ca) / max(1e-6, b["t"] - a["t"]) * 100)
        row["peakFp"].append(max((totals(s, owned)[0] for s in r["samples"] if "procs" in s), default=0) / MB)
        row["procCount"].append(len(owned))

    def med(xs):
        return statistics.median(xs) if xs else None

    def cell(v, sign=False):
        return "—" if v is None else (f"{v:+.0f}" if sign else f"{v:.0f}")

    def diff(row, a, b):
        pairs = list(zip(row["at"].get(a, []), row["at"].get(b, [])))
        return med([y - x for x, y in pairs]) if pairs else None

    order = next((r.get("docs") for r in results if r.get("docs")), [])
    lines = [f"## Multi-document set ({', then '.join(order)}; Cmd+W closes the last)", "",
             "Footprint in MB, summed over every owned process, median over successful repeats. "
             "`+2nd`/`+3rd` = marginal cost of that document (opened-k minus opened-(k-1)). "
             "`released` = opened-3 minus closed-one-45s: what closing the third gave back. "
             "Idle CPU is measured over the 30 s after the third document settled.", "",
             "| config | layout expected [windows seen] | system tabbing | runs ok | procs | "
             "opened-1 | +2nd | +3rd | 3 open, idle 30 s | closed-one 20 s | closed-one 45 s | released | peak | idle CPU % (3 open) |",
             "|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|"]
    json_rows = []
    for cid, row in rows.items():
        m = {lb: med(row["at"].get(lb, [])) for lb in MULTI_LABELS}
        lines.append(
            f"| {cid} | {'; '.join(sorted(row['layout']))} | {', '.join(sorted(row['tabbing']))} | "
            f"{row['runs'] - row['failed']}/{row['runs']} | {med(row['procCount']) or '—'} | "
            f"{cell(m['opened-1'])} | {cell(diff(row, 'opened-1', 'opened-2'), True)} | "
            f"{cell(diff(row, 'opened-2', 'opened-3'), True)} | {cell(m['idle-30s-3open'])} | "
            f"{cell(m['closed-one-20s'])} | {cell(m['closed-one-45s'])} | "
            f"{cell(diff(row, 'closed-one-45s', 'opened-3'))} | {cell(med(row['peakFp']))} | "
            + (f"{med(row['idleCpu']):.2f}" if row["idleCpu"] else "—") + " |")
        json_rows.append({"config": cid, **{k: (sorted(v) if isinstance(v, set) else v) for k, v in row.items()}})
    lines.append("")
    fails = [(r["config"], r["repeat"], r["failures"]) for r in results if r["failures"]]
    if fails:
        lines += ["### Failed multi-document runs (excluded from the medians)", ""]
        lines += [f"- {c} r{k}: {'; '.join(f)}" for c, k, f in fails]
        lines.append("")
    return lines, json_rows


# ----------------------------------------------------------------- summary

def totals(sample, owned):
    fp = rss = 0
    for p, v in sample.get("procs", {}).items():
        if p in owned:
            fp += v.get("fp") or 0
            rss += v.get("rss") or 0
    return fp, rss


def summarize(out):
    everything = [json.loads(p.read_text()) for p in sorted(out.glob("*/*/r*/result.json"))]
    multi = [r for r in everything if r.get("kind") == "multi"]
    results = [r for r in everything if r.get("kind") != "multi"]
    rows = {}
    for r in results:
        owned = set(r["owned"])
        main = str(r["mainPid"])
        key_ = (r["app"], r["doc"])
        row = rows.setdefault(key_, {"runs": 0, "failed": 0, "at": {}, "peakFp": [], "peakFpMain": [],
                                     "cpu": [], "idleCpu": [], "procCount": []})
        row["runs"] += 1
        tolerated = {st["step"] for st in r["steps"]
                     if not st["ok"] and tolerated_start(r["app"], st["step"], st.get("page"))}
        r["failures"] = [f for f in r["failures"] if f not in tolerated]
        # An app that would not quit (Acrobat) was killed AFTER its open/paged/idle samples were taken: those
        # stay valid. Only the "closed" samples (taken after the quit) are meaningless, so they are skipped.
        killed = "did not quit within 20 s; killed" in r["failures"]
        r["failures"] = [f for f in r["failures"] if f != "did not quit within 20 s; killed"]
        if r["failures"]:
            row["failed"] += 1
            continue
        for s in r["samples"]:
            if killed and str(s.get("label", "")).startswith("closed"):
                continue
            if s.get("label"):
                fp, rss = totals(s, owned)
                mfp = (s["procs"].get(main) or {}).get("fp") or 0
                row["at"].setdefault(s["label"], []).append((fp, rss, mfp))
        row["peakFp"].append(max((totals(s, owned)[0] for s in r["samples"] if "procs" in s), default=0))
        row["peakFpMain"].append(r["owned"][main].get("peakFp", 0))
        row["cpu"].append(sum(k.get("cpu", 0) for k in r["owned"].values()))
        row["procCount"].append(len(owned))
        # idle CPU: the last idle window before quit
        labelled = [s for s in r["samples"] if s.get("label")]
        for a, b in zip(labelled, labelled[1:]):
            if b["label"] in ("idle-30s",) and a["label"] in ("back-at-start", "opened"):
                ca = sum(v["cpu"] for p, v in a["procs"].items() if p in owned)
                cb = sum(v["cpu"] for p, v in b["procs"].items() if p in owned)
                row["idleCpu"].append((cb - ca) / max(1e-6, b["t"] - a["t"]) * 100)

    def med(xs):
        return statistics.median(xs) if xs else None

    def spread(xs):
        return (max(xs) - min(xs)) if len(xs) > 1 else None

    summary = {"generated": time.strftime("%Y-%m-%dT%H:%M:%S"), "rows": []}
    shape_line = None
    meta_path = out / "run-meta.json"
    if meta_path.exists():
        eb = json.loads(meta_path.read_text()).get("exciseBuild")
        if eb:
            shape_line = (f"**Excise build shape: {eb['shape']}** ({eb['evidence']}"
                          f"{', bundle %s MB' % eb['bundleMB'] if eb.get('bundleMB') else ''}); bundle `{eb.get('app', '?')}`. "
                          "Numbers from different build shapes are not comparable.")
    lines = ["# Reader benchmark: excise vs Preview vs Chrome vs Adobe Acrobat (#1543)", "",
             f"Run: `{out}`", "",
             *([shape_line, ""] if shape_line else []),
             "Footprint = macOS physical footprint, summed over every process the app owns "
             "(main + children + per-app helper services that exit with it). Medians over "
             "successful repeats; ± is the min–max spread. MB.", ""]
    # EVERY document in bench.json, in its order: a hard-coded list here silently
    # dropped the three documents added on 2026-09-21 from the summary tables.
    order = ["empty"] + [d["id"] for d in json.loads(CONFIG.read_text())["documents"]]
    labels = ["opened", "paged-30", "idle-20s-after-paging", "idle-30s", "closed-idle-20s", "closed-idle-45s"]
    for doc in order:
        present = [(a, d) for (a, d) in rows if d == doc]
        if not present:
            continue
        lines += [f"## {doc}", "",
                  "| app | runs ok | procs | " + " | ".join(labels) + " | peak (all) | peak (main) | CPU s | idle CPU % |",
                  "|---|---|---:|" + "---:|" * len(labels) + "---:|---:|---:|---:|"]
        for app in ["excise", "preview", "chrome", "firefox", "acrobat"]:
            row = rows.get((app, doc))
            if not row:
                continue
            cells = []
            for lb in labels:
                vals = [v[0] / MB for v in row["at"].get(lb, [])]
                cells.append("—" if not vals else f"{med(vals):.0f}" + (f" ±{spread(vals):.0f}" if spread(vals) is not None else ""))
            pk = [v / MB for v in row["peakFp"]]
            pkm = [v / MB for v in row["peakFpMain"]]
            lines.append(f"| {app} | {row['runs'] - row['failed']}/{row['runs']} | {med(row['procCount']) or '—'} | "
                         + " | ".join(cells)
                         + f" | {med(pk):.0f} | {med(pkm):.0f} | {med(row['cpu']):.1f} | "
                         + (f"{med(row['idleCpu']):.2f}" if row["idleCpu"] else "—") + " |"
                         if pk else f"| {app} | 0/{row['runs']} | — |" + " — |" * (len(labels) + 4))
            summary["rows"].append({"app": app, "doc": doc, **{k: v for k, v in row.items() if k != "at"},
                                    "at": {lb: [list(x) for x in v] for lb, v in row["at"].items()}})
        lines.append("")
    fails = [(r["app"], r["doc"], r["repeat"], r["failures"]) for r in results if r["failures"]]
    tolerated_runs = sum(1 for r in results for st in r["steps"]
                         if not st["ok"] and tolerated_start(r["app"], st["step"], st.get("page")))
    if tolerated_runs:
        lines += [f"Note: {tolerated_runs} Preview start check(s) read page 2 after the window resize and were "
                  "accepted (see tolerated_start).", ""]
    if fails:
        lines += ["## Failed runs (excluded from the medians)", ""]
        lines += [f"- {a} {d} r{k}: {'; '.join(f)}" for a, d, k, f in fails]
        lines.append("")
    if multi:
        multi_lines, multi_rows = summarize_multi(out, multi)
        lines += multi_lines
        summary["multiDocument"] = multi_rows
    (out / "summary.md").write_text("\n".join(lines) + "\n")
    (out / "summary.json").write_text(json.dumps(summary, indent=1))
    print("\n".join(lines))


# ----------------------------------------------------------------- main

def preflight(apps, multi=False):
    busy = sh(["pgrep", "-fl", r"dotnet (test|build)|run-full-suite|Excise\.[A-Za-z]+\.Tests"]).stdout.strip()
    # A shell whose script only names one of these is not one: what it really starts has a line of its own.
    busy = "\n".join(line for line in busy.splitlines() if re.match(r"\d+ (\S*/)?(dotnet|run-full-suite\S*|Excise\.\S+|(ba|z)?sh \S*run-full-suite\S*)( |$)", line))
    if busy:
        sys.exit(f"refusing to run beside test/build processes:\n{busy}")
    table = ps_table()
    for app_id, app in apps.items():
        if app["launch"] == "open":
            running = [p for p, r in table.items() if r["comm"].endswith(app["processPath"])]
            if running:
                sys.exit(f"{app['name']} is already running (pid {running}); quit it first")
    if multi and "excise" in apps:
        # The multi-document set hands documents 2 and 3 to the running
        # instance with `open -a`. Another excise (a developer's own session,
        # a leftover bench launch) could receive them instead.
        others = [p for p, r in table.items() if r["comm"].endswith("/Contents/MacOS/Excise.App")
                  or re.search(r"bin/(Debug|Release)/net10\.0/Excise\.App$", r["comm"])]
        if others:
            sys.exit(f"an Excise.App process is already running (pid {others}); quit it first")
    if not any(r["comm"].rsplit("/", 1)[-1] == "caffeinate" for r in table.values()):
        print("WARNING: no caffeinate running; the screen may lock and block keystrokes", flush=True)


def revalidate(out):
    """Re-judge saved Acrobat results against the PDF's page labels. Runs marked
    failed only because the page box showed a LABEL ("446") where the harness expected
    the physical number (455) are corrected; the original is kept as result.orig.json
    and every changed step says so in its note."""
    cfg = json.loads(CONFIG.read_text())
    docs = {d["id"]: d for d in cfg["documents"]}
    fixed = 0
    for f in sorted(pathlib.Path(out).glob("**/result.json")):
        r = json.loads(f.read_text())
        d = dict(docs.get(r["doc"]) or {})
        if r["app"] != "acrobat" or not r["failures"] or not d:
            continue
        d["labelRanges"] = page_label_ranges(ROOT / d["path"])
        if not d["labelRanges"]:
            continue
        changed = []
        for st in r["steps"]:
            if st["ok"] or st.get("expectPage") is None:
                continue
            shown = shown_page("acrobat", d, st["expectPage"])
            read = st.get("page")
            png = f.parent / f"{st['step']}.png"
            if read is None and png.exists():
                # Recorded as "no reading": look at the saved screenshot again with
                # the current reader (a roman label such as "i" read as nothing before).
                read = ocr_acrobat_page_box(png, cfg["window"])[0]
                st["page"] = read
            if shown is not None and read == shown:
                st["ok"] = True
                st["note"] = (f"revalidated: physical page {st['expectPage']} is labelled "
                              f"{page_label(d['labelRanges'], st['expectPage'])!r}, Acrobat showed {shown}")
                changed.append(st["step"])
        if changed:
            orig = f.with_name("result.orig.json")
            if not orig.exists():
                shutil.copyfile(f, orig)
            still_bad = {st["step"] for st in r["steps"] if not st["ok"]}
            r["failures"] = [x for x in r["failures"] if x in still_bad or x not in {st["step"] for st in r["steps"]}]
            f.write_text(json.dumps(r, indent=1))
            fixed += 1
            print(f"  revalidated {f.parent.relative_to(out)}: {changed}; failures now {r['failures'] or 'none'}")
    print(f"{fixed} result(s) corrected")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--apps", default="excise,preview,acrobat")
    ap.add_argument("--docs", default="empty,w9,irs,altona,scan")
    ap.add_argument("--repeats", type=int)
    ap.add_argument("--excise-app", default=str(ROOT / "logs/reader-bench-bundle-aot/excise.app"),
                    help="the excise bundle to measure; default is the NativeAOT bundle. Its build shape is printed and "
                         "recorded in run-meta.json and the summary (bench/bench_build_shape.py).")
    ap.add_argument("--out")
    ap.add_argument("--list", action="store_true")
    ap.add_argument("--summarize")
    ap.add_argument("--resume", action="store_true", help="skip runs whose result.json already exists in --out (continue a paused run)")
    ap.add_argument("--revalidate", help="re-judge saved Acrobat results in this directory against the PDF page labels, then summarize")
    ap.add_argument("--multi", action="store_true",
                    help="run the multi-document set (bench.json multiDocument) instead of the single-document rows")
    ap.add_argument("--configs", help="multi-document configs to run (default: all in bench.json)")
    a = ap.parse_args()

    if a.revalidate:
        revalidate(pathlib.Path(a.revalidate).resolve()); summarize(pathlib.Path(a.revalidate).resolve()); return
    if a.summarize:
        summarize(pathlib.Path(a.summarize)); return

    cfg = json.loads(CONFIG.read_text())
    apps = {k: v for k, v in cfg["apps"].items() if k in a.apps.split(",")}
    repeats = a.repeats or cfg["repeats"]
    if a.multi:
        return main_multi(a, cfg, apps, repeats)
    want = a.docs.split(",")
    docs = [d for d in cfg["documents"] if d["id"] in want]
    for d in docs:
        p = ROOT / d["path"]
        if not p.exists():
            sys.exit(f"missing fixture {p}" + (f" (run {d['make']})" if d.get("make") else ""))
        d["pages"] = int(sh(["qpdf", "--show-npages", str(p)], check=True).stdout)
        d["labelRanges"] = page_label_ranges(p)
    plan_docs = ([None] if "empty" in want else []) + docs
    runs = [(r, d, app) for r in range(1, repeats + 1) for d in plan_docs for app in apps]
    if a.list:
        for r, d, app in runs:
            print(f"r{r} {app:8} {d['id'] if d else 'empty'}")
        print(f"{len(runs)} runs (~{len(runs) * 2.2:.0f} min)"); return
    if "excise" in apps and not (pathlib.Path(a.excise_app) / "Contents/MacOS/Excise.App").exists():
        sys.exit(f"no excise bundle at {a.excise_app}; build the NativeAOT one with "
                 "scripts/build-macos-app.sh --aot --output logs/reader-bench-bundle-aot")
    exc_build = None
    if "excise" in apps:
        exc_build = {**bench_build_shape.detect(a.excise_app), "app": str(pathlib.Path(a.excise_app).resolve())}
        print(bench_build_shape.banner(a.excise_app), flush=True)

    preflight(apps)
    # ABSOLUTE: `open` starts the app from "/", so a relative HOME, log or
    # document path silently points nowhere (the first excise test opened no
    # document at all and still read "Page 1" from the empty window).
    out = pathlib.Path(a.out or ROOT / f"logs/reader-bench_{time.strftime('%Y%m%d_%H%M%S')}").resolve()
    out.mkdir(parents=True, exist_ok=True)
    (out / "run-meta.json").write_text(json.dumps(run_meta(cfg, exciseBuild=exc_build), indent=1))
    print(f"==> {len(runs)} runs -> {out}", flush=True)
    for r, d, app in runs:
        if a.resume and (out / app / (d["id"] if d else "empty") / f"r{r}" / "result.json").exists():
            print(f"  {app:8} {d['id'] if d else 'empty':7} r{r}  skipped (already done: --resume)", flush=True)
            continue
        one_run(app, apps[app], d, r, out, cfg, a.excise_app)
    summarize(out)


def run_meta(cfg, **extra):
    return {"sha": sh(["git", "-C", str(ROOT), "rev-parse", "--short", "HEAD"]).stdout.strip(),
            "machine": sh(["sysctl", "-n", "machdep.cpu.brand_string"]).stdout.strip(),
            "memGB": int(sh(["sysctl", "-n", "hw.memsize"]).stdout) // 2**30,
            "macOS": sh(["sw_vers", "-productVersion"]).stdout.strip(),
            "preview": sh(["defaults", "read", "/System/Applications/Preview.app/Contents/Info", "CFBundleShortVersionString"]).stdout.strip(),
            "acrobat": sh(["defaults", "read", "/Applications/Adobe Acrobat DC/Adobe Acrobat.app/Contents/Info", "CFBundleShortVersionString"]).stdout.strip(),
            "chrome": sh(["defaults", "read", "/Applications/Google Chrome.app/Contents/Info", "CFBundleShortVersionString"]).stdout.strip(),
            "firefox": sh(["defaults", "read", "/Applications/Firefox.app/Contents/Info", "CFBundleShortVersionString"]).stdout.strip(),
            "config": cfg, "started": time.strftime("%Y-%m-%dT%H:%M:%S"), **extra}


def resolve_multi_docs(cfg, ids):
    by_id = {d["id"]: d for d in cfg["documents"]}
    docs = []
    for i in ids:
        d = dict(by_id[i])
        p = ROOT / d["path"]
        if not p.exists():
            sys.exit(f"missing fixture {p}" + (f" (run {d['make']})" if d.get("make") else ""))
        d["pages"] = int(sh(["qpdf", "--show-npages", str(p)], check=True).stdout)
        docs.append(d)
    return docs


def select_multi_configs(cfg, apps, wanted):
    configs = [c for c in cfg["multiDocument"]["configs"] if c["app"] in apps]
    if wanted:
        names = wanted.split(",")
        known = {c["id"] for c in cfg["multiDocument"]["configs"]}
        unknown = [n for n in names if n not in known]
        if unknown:
            sys.exit(f"unknown multi-document config(s) {unknown}; known: {sorted(known)}")
        configs = [c for c in configs if c["id"] in names]
    if not configs:
        sys.exit("no multi-document config selected")
    return configs


def main_multi(a, cfg, apps, repeats):
    configs = select_multi_configs(cfg, apps, a.configs)
    tabbing = system_tabbing()
    runs = [(r, c) for r in range(1, repeats + 1) for c in configs]
    if a.list:
        for r, c in runs:
            print(f"r{r} {c['id']:15} {'+'.join(cfg['multiDocument']['documents'])}  "
                  f"layout {expected_layout(c, tabbing)} (system tabbing: {tabbing})")
        print(f"{len(runs)} runs (~{len(runs) * 3:.0f} min, estimated at ~3 min per run)")
        return
    docs = resolve_multi_docs(cfg, cfg["multiDocument"]["documents"])
    if any(c["app"] == "excise" for c in configs) and not (pathlib.Path(a.excise_app) / "Contents/MacOS/Excise.App").exists():
        sys.exit(f"no excise bundle at {a.excise_app}; build it with scripts/build-macos-app.sh --output logs/reader-bench-bundle")
    preflight({c["app"]: apps[c["app"]] for c in configs}, multi=True)
    out = pathlib.Path(a.out or ROOT / f"logs/reader-bench-multi_{time.strftime('%Y%m%d_%H%M%S')}").resolve()
    out.mkdir(parents=True, exist_ok=True)
    (out / "run-meta.json").write_text(json.dumps(run_meta(cfg, multi=True, systemTabbing=tabbing), indent=1))
    print(f"==> {len(runs)} multi-document runs -> {out} (system tabbing: {tabbing})", flush=True)
    for r, c in runs:
        multi_run(c, apps[c["app"]], docs, r, out, cfg, a.excise_app, tabbing)
    summarize(out)


if __name__ == "__main__":
    main()
