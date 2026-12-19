#!/usr/bin/env python3
"""Markdown summary of a damaged-recovery results.tsv (#2194). usage: summarize-damaged-recovery.py results.tsv"""
import csv, sys, re, collections

rows = list(csv.reader(open(sys.argv[1], encoding="utf-8"), delimiter="\t"))
hdr = rows[0]
recs = []
for r in rows[1:]:
    d = {h: "0" for h in hdr}
    d.update(zip(hdr, r))
    d["pages_considered"] = d["pages_considered"] or "0"
    recs.append(d)
n = lambda d, k: int(d[k]) if re.fullmatch(r"-?\d+", d.get(k, "")) else 0
TOOLS = ["excise", "mutool", "cairo", "pdfium"]
INK = {t: f"{t}_ink" for t in TOOLS}
TEXT = {"excise": "excise_text", "mutool": "mutool_text", "cairo": "cairo_text"}
PAGES = {"excise": "excise_pages", "mutool": "mutool_pages", "cairo": "cairo_pages", "pdfium": "pdfium_pages", "qpdf": "qpdf_pages"}
MARGIN, INK_FLOOR, TEXT_FLOOR = 0.8, 500, 10   # ink in ppm of page, text in non-space chars

out = []
p = out.append
p("# Damaged-file recovery benchmark (#2194)\n")
p(f"{len(recs)} files. Ink = inked-pixel share of the first pages (ppm, 50 dpi); text = non-space characters "
  "(excise, mutool, pdftotext); pages = pages the reader could open/render. Pages measured per file: up to 3.\n")

fails = [d for d in recs if re.match(r"(HANG|CRASH)", d["excise_status"])]
opens = [d for d in recs if d["excise_status"].startswith("OPEN_ERROR")]
p(f"Excise outcome: {sum(d['excise_status']=='OK' for d in recs)} OK, "
  f"{sum(d['excise_status']=='REPAIRED' for d in recs)} repaired with a load warning, {len(opens)} open errors, "
  f"{len(fails)} hang/crash (per-file process timeout).\n")

def pct(x): return f"{100*x:.0f}%"

# ---- synthetic: share of the clean file's content each reader still draws ----
syn = [d for d in recs if d["set"] == "synthetic"]
clean = {d["file"].split(".")[0]: d for d in syn if d["file"].endswith(".clean.pdf")}
by_fault = collections.defaultdict(list)
for d in syn:
    m = re.match(r"(.+)\.([a-z0-9]+)\.pdf$", d["file"])
    if m and m.group(2) != "clean" and m.group(1) in clean:
        by_fault[m.group(2)].append((clean[m.group(1)], d))
if by_fault:
    p("## Seeded damage: share of the undamaged render's ink each reader still draws\n")
    p("Mean over files whose clean copy has ink for that reader; ratio capped at 100%. `pages` = share of files "
      "where the reader still gets every page the clean copy has.\n")
    p("| fault | files | excise ink | mutool | pdftocairo | PDFium | excise text | mutool text | pdftotext | excise pages | mutool pages | PDFium pages |")
    p("|---|---|---|---|---|---|---|---|---|---|---|---|")
    for fault, pairs in sorted(by_fault.items()):
        def ratio(key):
            xs = [min(1.0, n(dd, key) / n(c, key)) for c, dd in pairs if n(c, key) > 0]
            return pct(sum(xs) / len(xs)) if xs else "n/a"
        def pg(key):
            xs = [n(dd, key) >= n(c, key) for c, dd in pairs if n(c, key) > 0]
            return pct(sum(xs) / len(xs)) if xs else "n/a"
        cols = [ratio("excise_ink"), ratio("mutool_ink"), ratio("cairo_ink"), ratio("pdfium_ink"),
                ratio("excise_text"), ratio("mutool_text"), ratio("cairo_text"),
                pg("excise_pages"), pg("mutool_pages"), pg("pdfium_pages")]
        p(f"| {fault} | {len(pairs)} | " + " | ".join(cols) + " |")
    p("")

# ---- per-file comparison (found + synthetic damaged) ----
def judge(d):
    refs_ink = [n(d, INK[t]) for t in TOOLS[1:]]
    refs_txt = [n(d, TEXT[t]) for t in ("mutool", "cairo")]
    ref_pages = [n(d, PAGES[t]) for t in ("mutool", "cairo", "pdfium", "qpdf")]
    ex = {"ink": n(d, "excise_ink"), "text": n(d, "excise_text"), "pages": n(d, "excise_pages")}
    best_ink, best_txt, best_pg = max(refs_ink), max(refs_txt), max(ref_pages)
    less = []
    if best_ink >= INK_FLOOR and ex["ink"] < MARGIN * best_ink: less.append(f"ink {ex['ink']} vs {best_ink}")
    if best_txt >= TEXT_FLOOR and ex["text"] < MARGIN * best_txt: less.append(f"text {ex['text']} vs {best_txt}")
    if ex["pages"] < best_pg: less.append(f"pages {ex['pages']} vs {best_pg}")
    below_all = (min(refs_ink) >= INK_FLOOR and ex["ink"] < MARGIN * min(refs_ink)) or \
                (min(refs_txt) >= TEXT_FLOOR and ex["text"] < MARGIN * min(refs_txt))
    cand = {t: n(d, INK[t]) for t in TOOLS}
    top = max(cand.values())
    winners = [t for t, v in cand.items() if top > 0 and v >= 0.95 * top] or ["none"]
    return less, below_all, winners

scored = [(d, *judge(d)) for d in recs if not re.match(r"(HANG|CRASH)", d["excise_status"])
          and not d["file"].endswith(".clean.pdf")]
for label, pred in (("Known-damaged corpus files", lambda d: d["set"] == "found"),
                    ("Seeded damaged copies", lambda d: d["set"] == "synthetic")):
    grp = [s for s in scored if pred(s[0])]
    if not grp: continue
    lower = [s for s in grp if s[1]]
    silent = [s for s in grp if s[2] and s[0]["excise_status"] == "OK"]
    wins = collections.Counter(w for s in grp for w in s[3])
    p(f"## {label}: {len(grp)} files\n")
    p(f"- excise below the best reference on at least one measure: **{len(lower)}**; "
      f"below *every* reference with no error (silent): **{len(silent)}**; open errors: "
      f"{sum(s[0]['excise_status'].startswith('OPEN_ERROR') for s in grp)}")
    p("- most ink drawn (within 5% of the top, so ties count for each): "
      + ", ".join(f"{t} {c}" for t, c in wins.most_common()) + "\n")
    if lower:
        p("| file | excise status | excise < best reference | silent |")
        p("|---|---|---|---|")
        for d, less, below, _ in sorted(lower, key=lambda s: (not s[2], s[0]["file"])):
            p(f"| {d['file']} | {d['excise_status']} | {'; '.join(less)} | {'**yes**' if below and d['excise_status']=='OK' else ''} |")
        p("")
for d in fails:
    p(f"- **{d['excise_status']}**: {d['file']}")
print("\n".join(out))
