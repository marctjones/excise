#!/usr/bin/env python3
"""Adds the tasks on real documents to a folder made by make_tasks.py. README.md says more.

    add_real.py <folder>

real-tasks.json says what to redact in each document, and in how many places it is. The documents come from
scripts/download-redaction-files.py. They were never made without the secret, so there is no clean copy to compare with.
"""
import html
import io
import json
import shutil
import sys
from pathlib import Path

import pikepdf

from locate import HERE, content_only, occurrences
from score import words_with_places

DOCUMENTS = HERE.parents[1] / "test-pdfs/redaction-files/unredacted"
GROUP = "real documents"


def seen_text(data):
    """The file with the text of fields, comments and stamps moved into the page, where PDFium finds its place."""
    with pikepdf.open(io.BytesIO(data)) as pdf:
        pdf.flatten_annotations("all")
        out = io.BytesIO()
        pdf.save(out)
    return content_only(out.getvalue())


def inside(source, area):
    """The words that the area takes with it, so that they don't count as damage."""
    with pikepdf.open(source) as pdf:
        height = float(pdf.pages[area["page"] - 1].mediabox[3])
    l, b, r, t = area["rect"]
    return [html.unescape(w) for page, x0, y0, x1, y1, w in words_with_places(source)
            if page == area["page"] and min(x1, r) > max(x0, l) and min(y1, height - b) - max(y0, height - t) > 0.3 * (y1 - y0)]


def scanned(data, spot):
    """Where the text is in the pixels of the scan that fills its page."""
    with pikepdf.open(io.BytesIO(data)) as pdf:
        page = pdf.pages[spot["page"] - 1]
        width, height = (float(page.mediabox[2]), float(page.mediabox[3]))
        images = [x for x in page.obj.Resources.XObject.values() if x.get("/Subtype") == "/Image"]
        scan = max(images, key=lambda x: int(x.Width) * int(x.Height))
        w, h = int(scan.Width), int(scan.Height)
        l, b, r, t = spot["rect"]
        return {"size": [w, h], "page": spot["page"],
                "box": [int(l / width * w), int((height - t) / height * h), int(r / width * w), int((height - b) / height * h)]}


def add(folder):
    path = folder / "tasks.json"
    tasks = [t for t in json.loads(path.read_text(encoding="utf-8"))["tasks"] if t["group"] != GROUP] if path.exists() else []
    (folder / "tasks").mkdir(parents=True, exist_ok=True)
    wanted = json.loads((HERE / "real-tasks.json").read_text(encoding="utf-8"))
    missing = sorted({t["file"] for t in wanted if not (DOCUMENTS / f"{t['file']}.pdf").exists()})
    if missing:
        sys.exit(f"Not here: {', '.join(missing)}. Run scripts/download-redaction-files.py")
    for real in wanted:
        source = DOCUMENTS / f"{real['file']}.pdf"
        data = source.read_bytes()
        shutil.copy(source, folder / "tasks" / f"{real['id']}.pdf")
        area = real.get("area")
        if area:
            ink = [{**area, "text": ""}]
        else:
            ink = [{"page": f["page"], "rect": [round(v, 2) for v in line], "text": real["terms"][0]}
                   for f in occurrences(seen_text(data), real["terms"]) for line in f["lines"]]
        grown = [{"page": area["page"], "rect": [v + d for v, d in zip(area["rect"], (-1, -1, 1, 1))]}] if area else []
        tasks.append({"id": real["id"], "about": real["about"], "group": GROUP, "mode": "area" if area else "word",
                      "terms": real.get("terms", []), "areas": grown, "secrets": real.get("secrets", real.get("terms")),
                      "ink": ink, "gaps": [], "inside": inside(source, area) if area else [], "pictures": real.get("pictures") or ([scanned(data, s) for s in ink] if real.get("scan") else []), "values": [],
                      "planted": real["places"]})
    path.write_text(json.dumps({"tasks": tasks}, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"{len(wanted)} tasks on real documents added, {len(tasks)} in {folder}")


if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1].startswith("-"):
        sys.exit(__doc__)
    add(Path(sys.argv[1]).resolve())
