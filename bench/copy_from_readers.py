#!/usr/bin/env python3
"""Copies whole PDFs out of other readers through the clipboard, for bench/run-copy-bench.sh --readers (#2323).

TOOLING, not a gate. macOS only. It TAKES OVER THE SCREEN, THE KEYBOARD AND THE CLIPBOARD: every PDF is
opened in each reader, selected with Cmd+A and copied with Cmd+C, as a user does, and every format that
the reader put on the clipboard and a word processor reads (HTML, RTF, plain text) is saved. The clipboard
gets its old text back at the end; anything else that was on it is lost. Needs Python with
pyobjc-framework-Quartz, as reader_bench.py does.

    bench/copy_from_readers.py --pdfs <work/pdf of a --keep run> --out <dir>
    bench/copy_from_readers.py --pdfs <dir> --out <dir> --readers acrobat,preview
    bench/copy_from_readers.py --pdfs <dir> --out <dir> --selections tests/copy-benchmark/selections.tsv

With --selections it copies the partial selections out of Acrobat instead, which Acrobat's own scripting
selects, whole words at a time and on one page only. The other readers need no screen for those: Preview's come from
copy-from-preview.swift, and Chrome and Firefox copy plain text only, so run-copy-bench.sh cuts theirs
out of the whole copy.

Writes <out>/<reader>/<source>.<program>.<selection>.{html,rtf,txt} and versions.txt. Acrobat and
Preview are refused when they are already running, because their windows are someone's work; Chrome and
Firefox run beside an open one, with a profile of their own. Launching and window handling are those of
reader_bench.py.
"""
import argparse, json, pathlib, re, shutil, subprocess, sys, time

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import reader_bench as rb  # noqa: E402

READERS = ["acrobat", "preview", "chrome", "firefox"]
# Saves what is on the clipboard, or clears it; prints the types that the reader offered.
CLIPBOARD = """
ObjC.import('AppKit');
function run([verb, stem]) {
  const board = $.NSPasteboard.generalPasteboard;
  if (verb == 'count') return String(board.changeCount);
  if (verb == 'state') {
    const text = board.stringForType('public.utf8-plain-text');
    return (text.isNil() ? 0 : text.length) + ' ' + board.changeCount + ' ' + ObjC.deepUnwrap(board.types).join(' ');
  }
  for (const [type, ending] of [['public.html', 'html'], ['public.rtf', 'rtf'], ['public.utf8-plain-text', 'txt']]) {
    const data = board.dataForType(type);
    if (!data.isNil()) data.writeToFileAtomically(stem + '.' + ending, true);
  }
  return ObjC.deepUnwrap(board.types).join(' ');
}
"""


def clipboard(*args):
    run = subprocess.run(["osascript", "-l", "JavaScript", "-", *args], input=CLIPBOARD, capture_output=True, text=True, timeout=30)
    if run.returncode != 0:
        raise RuntimeError(run.stderr.strip())
    return run.stdout.strip()


def copied(before, stem):
    """Saves what Cmd+C put on the clipboard, or returns None. Acrobat first puts an empty text there and the real one
    seconds later, one format after another, so this waits for text and for the formats to stop changing."""
    deadline = time.time() + 5
    while clipboard("count") == before:
        if time.time() > deadline:
            return None
        time.sleep(0.1)
    deadline, state = time.time() + 40, None
    while time.time() < deadline:
        time.sleep(0.5)
        if state == (state := clipboard("state")) and not state.startswith("0 "):
            return clipboard("save", stem)
    raise RuntimeError("the clipboard stayed empty")


def bounds(pid):
    """Where the reader's window really is: with Stage Manager on, macOS moves it from where it was put."""
    import Quartz
    number = rb.main_window_id(pid)
    window = next(w for w in Quartz.CGWindowListCopyWindowInfo(Quartz.kCGWindowListOptionOnScreenOnly, Quartz.kCGNullWindowID)
                  if w["kCGWindowNumber"] == number)["kCGWindowBounds"]
    return {"x": window["X"], "y": window["Y"], "width": window["Width"], "height": window["Height"]}


def copy_all(app, pid, stem):
    """Cmd+A, Cmd+C, then waits for the clipboard to change instead of a fixed time."""
    if "clickToFocus" in app:
        rb.front(pid)
        rb.click_in_window(bounds(pid), 0.6, 0.6)  # on the page, right of the thumbnails
    before = clipboard("count")
    for _ in range(4):  # the first try can come before the text is ready
        rb.keystroke(pid, "a")
        time.sleep(1.0)
        rb.keystroke(pid, "c")
        if types := copied(before, str(stem)):
            return types
    raise RuntimeError("nothing was copied")


WORDS = r"""
var pages = [];
for (var p = 0; p < this.numPages; p++) {
  var words = [];
  for (var w = 0; w < this.getPageNumWords(p); w++) words.push(this.getPageNthWord(p, w, false));
  pages.push(words.join("\u0001"));
}
pages.join("\u0002");
"""


# Spaces, and hyphens because a line end may divide a word.
IGNORED = "[\\s\u00ad\u2010-]"


def acrobat(*lines):
    return rb.osa('tell application "Adobe Acrobat"', *lines, "end tell", timeout=60)


def copy_parts(pid, pdf, parts, out):
    """Copies the partial selections of one open PDF out of Acrobat."""
    pages = acrobat("do script " + json.dumps(WORDS, ensure_ascii=False)).split("\u0002")
    text, owner = "", []  # for each letter, its page and the number of its word there
    for at, word in (((page, number), word) for page, words in enumerate(pages)
                     for number, word in enumerate(words.split("\u0001"))):
        letters = re.sub(IGNORED, "", word.replace("\ufb01", "fi").replace("\ufb02", "fl"))
        text += letters
        owner += [at] * len(letters)
    for name, marker, start, end in parts:
        start, end = (re.sub(IGNORED, "", phrase) for phrase in (start, end))
        if text.count(start) != 1 or text.count(end) != 1:
            print(f"left out: {pdf.stem} {name}: its ends were not found once", flush=True)
            continue
        first, last = text.index(start), text.index(end) + len(end) - 1
        if marker != "-":
            pattern = re.escape(marker) + "$" if marker == "•" or "." in marker else rf"\(?{re.escape(marker)}[.)]$"
            before = re.search(pattern, text[:first])
            first = before.start() if before else first
        (page, first), (last_page, last) = owner[first], owner[last]
        if page != last_page:
            print(f"left out: {pdf.stem} {name}: Acrobat's scripting selects on one page only", flush=True)
            continue
        acrobat(f'do script "this.pageNum = {page};"')
        acrobat(f"select text (PDF Window 1) from words {{{first + 1}, {last - first + 1}}}")
        before = clipboard("count")
        rb.keystroke(pid, "c")
        stem = out / f"{pdf.stem}.{name}"
        print("acrobat ", stem.name, copied(before, str(stem)) or "FAILED", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--pdfs", required=True, type=pathlib.Path)
    parser.add_argument("--out", required=True, type=pathlib.Path)
    parser.add_argument("--readers", default=",".join(READERS))
    parser.add_argument("--selections", type=pathlib.Path, help="copy these partial selections, out of Acrobat only")
    args = parser.parse_args()
    config = json.loads(rb.CONFIG.read_text())
    readers = ["acrobat"] if args.selections else args.readers.split(",")
    rows = [line.split("\t") for line in args.selections.read_text().splitlines() if line[:1] != "#"] if args.selections else []
    apps = {reader: config["apps"][reader] for reader in readers}
    running = [app["name"] for reader, app in apps.items() if reader not in ("chrome", "firefox") and any(row["comm"].endswith(app["processPath"]) for row in rb.ps_table().values())]
    if running:
        sys.exit(f"close {', '.join(running)} first")
    pdfs = sorted(args.pdfs.resolve().glob("*.pdf"))
    old = subprocess.run(["pbpaste"], capture_output=True).stdout
    failed = []
    try:
        for reader, app in apps.items():
            out = args.out.resolve() / reader
            out.mkdir(parents=True, exist_ok=True)
            pid = title = None
            for pdf in pdfs:
                stem = out / f"{pdf.stem}.all"
                if not rows and stem.with_name(stem.name + ".txt").exists():
                    continue
                # Chrome and Firefox get a new profile, and so a new process, for every document.
                fresh = pid is None or reader in ("chrome", "firefox")
                area = rb.ROOT / "logs/copy-bench-readers" / reader / pdf.stem  # names the profile's folder in /private/tmp
                try:
                    if fresh:
                        pid, _, _ = rb.launch(reader, app, pdf, area, config, None)
                        rb.wait_window(pid)
                    else:
                        subprocess.run(["open", "-a", app["bundlePath"], str(pdf)], check=True)
                    # A reader may show the PDF's own title, which starts with the source's name too. In Acrobat any
                    # new title will do.
                    deadline = time.time() + 10
                    while not rb.title_shows(reader, rb.front_title(pid), pdf.stem.split(".")[0], title) and time.time() < deadline:
                        time.sleep(0.3)
                    title = rb.front_title(pid)
                    time.sleep(1.5 if fresh else 0.7)
                    if rows:
                        copy_parts(pid, pdf, [(r[1], r[3], r[4], r[5]) for r in rows if r[0] == pdf.stem.split(".")[0]], out)
                    else:
                        print(f"{reader:8} {pdf.stem:32} {copy_all(app, pid, stem)}", flush=True)
                except (RuntimeError, subprocess.SubprocessError, rb.RunFailed) as error:
                    failed.append(f"{reader} {pdf.stem}")
                    print(f"{reader:8} {pdf.stem:32} FAILED: {error}", flush=True)
                if reader in ("chrome", "firefox") and pid:
                    rb.quit_app(app, pid)
                    shutil.rmtree(rb.app_area(area), ignore_errors=True)
                    pid = None
                elif pid in rb.ps_table():
                    rb.keystroke(pid, "w")
                    time.sleep(0.5)
                    title = rb.front_title(pid)
                else:  # it quit by itself: start it again for the next document
                    pid = title = None
            if pid:
                rb.quit_app(app, pid)
    finally:
        subprocess.run(["pbcopy"], input=old)
    versions = [f"{app['name']} " + rb.sh(["defaults", "read", app["bundlePath"] + "/Contents/Info", "CFBundleShortVersionString"]).stdout.strip()
                for app in apps.values()]
    (args.out / "versions.txt").write_text("\n".join(versions) + "\n")
    sys.exit(f"not copied: {', '.join(failed)}" if failed else 0)


if __name__ == "__main__":
    main()
