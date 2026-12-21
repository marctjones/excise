#!/usr/bin/env python3
"""Medians from EXCISE_TURN_PROBE=1 logs (#2517).

Each "[probe] KEY" line opens a turn; later lines carry milliseconds since
that key. Per turn:
  composite  first "recompose end" after 1 ms (the new page's tiles placed)
  rendered   first "batchN rendered" after composite (the frame that shows it)
"last page" is the highest page navigated to or composed, so a run whose keys
did not move the document shows it.
The first two turns are dropped (warm-up), as are turns that never recomposed
(the key did not move the page).

    bench/summarize-turn-probe.py logs/irs.log logs/scan.log [--markdown]
"""
import re
import statistics
import sys


def turns(path):
    out, cur = [], None
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            if "[probe] KEY" in line:
                cur = {}
                out.append(cur)
                continue
            m = re.match(r"\[probe\]\s+([\d.]+) (.*)", line.strip())
            page = re.search(r"(?:ScrollToPage |recompose end p)(\d+)", line)
            if page:
                cur["page"] = max(cur.get("page", 0), int(page.group(1)))
            if not m or cur is None:
                continue
            t, what = float(m.group(1)), m.group(2)
            if what.startswith("recompose end") and "comp" not in cur and t > 1:
                cur["comp"] = t
            if re.match(r"batch\d+ rendered", what) and "comp" in cur and "rend" not in cur and t > cur["comp"]:
                cur["rend"] = t
    return out


def p90(xs):
    xs = sorted(xs)
    return xs[min(len(xs) - 1, int(len(xs) * 0.9))]


def main(argv):
    markdown = "--markdown" in argv
    paths = [a for a in argv if a != "--markdown"]
    rows = []
    for path in paths:
        all_turns = turns(path)
        kept = [t for t in all_turns[2:] if "rend" in t]
        last_page = max((t["page"] for t in all_turns if "page" in t), default=None)
        if not kept:
            rows.append((path, len(all_turns), 0, None, None, None, last_page))
            continue
        rows.append((path, len(all_turns), len(kept),
                     statistics.median(t["comp"] for t in kept),
                     statistics.median(t["rend"] for t in kept),
                     p90([t["rend"] for t in kept]), last_page))
    if markdown:
        print("| log | keys | last page | turns measured | key to composite p50 (ms) | key to rendered p50 (ms) | rendered p90 (ms) |")
        print("|---|---|---|---|---|---|---|")
    for path, keys, n, comp, rend, rp90, last in rows:
        if comp is None:
            line = f"{path}: {keys} keys, last page {last}, no measurable turns"
            print(f"| {path} | {keys} | {last} | 0 | | | |" if markdown else line)
            continue
        if markdown:
            print(f"| {path} | {keys} | {last} | {n} | {comp:.1f} | {rend:.1f} | {rp90:.1f} |")
        else:
            print(f"{path}: {keys} keys, reached page {last}, {n} turns, composite p50 {comp:.1f} ms, "
                  f"rendered p50 {rend:.1f} ms, p90 {rp90:.1f} ms")
    return 1 if any(r[2] == 0 for r in rows) else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
