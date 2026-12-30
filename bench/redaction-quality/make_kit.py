#!/usr/bin/env python3
"""Makes the folder for the tools that need a person: Acrobat Pro and Foxit. README.md has the steps.

    make_kit.py <folder>        writes <folder>/kit/

kit/files has the PDFs, kit/acrobat.js is the script for Acrobat's action, and kit/by-hand.md lists the tasks for
someone who does them with the mouse. Where an area has to be drawn, kit/shown has a copy with a red frame.
"""
import json
import shutil
import sys
from pathlib import Path

import pikepdf

HERE = Path(__file__).resolve().parent
# Enough to compare a tool's own search and its drawing by hand, in about half an hour.
SHORT = ["contract-word", "names-word", "line-break-word", "languages-word", "hebrew-word", "scan-word", "form-word", "links-word",
         "properties-word", "comments-word", "tags-word", "hidden-text-word", "dense-table-area", "scan-area", "picture-jpeg-area",
         "signature-picture-area", "outlined-area", "signature-lines-area", "form-area"]


def make(folder):
    tasks = json.loads((folder / "tasks.json").read_text(encoding="utf-8"))["tasks"]
    kit = folder / "kit"
    shutil.rmtree(kit, ignore_errors=True)
    shutil.copytree(folder / "tasks", kit / "files")
    (kit / "shown").mkdir()
    short = {t["id"]: {"terms": t["terms"], "areas": t["areas"]} for t in tasks}
    # Letters outside ASCII are escaped, because Acrobat may read the script in another encoding.
    script = "var TASKS = " + json.dumps(short) + ";\n" + (HERE / "adapters/acrobat.js").read_text(encoding="utf-8")
    (kit / "acrobat.js").write_text(script, encoding="ascii")
    lines = ["# Tasks by hand", "", "Open each file from `files`, do what the table says, and save it under the same name in a new folder.",
             "**Search** means the tool's own search and redact. **Draw** means a rectangle where the copy in `shown` has a red frame.",
             "Keep the tool's normal settings, and write down any warning it gives.", "", "| File | Do this |", "|---|---|"]
    for task in tasks:
        if task["areas"]:
            show(folder / "tasks" / f"{task['id']}.pdf", kit / "shown" / f"{task['id']}.pdf", task["areas"])
        if task["id"] in SHORT:
            todo = "Draw" if task["areas"] else "Search: " + ", ".join(f"`{t}`" for t in task["terms"])
            lines.append(f"| {task['id']}.pdf | {todo} |")
    (kit / "by-hand.md").write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"{len(tasks)} files in {kit}")


def show(source, target, areas):
    with pikepdf.open(source) as pdf:
        for number, page in enumerate(pdf.pages, 1):
            frames = "".join("{:.2f} {:.2f} {:.2f} {:.2f} re S\n".format(a["rect"][0], a["rect"][1], a["rect"][2] - a["rect"][0],
                                                                       a["rect"][3] - a["rect"][1]) for a in areas if a["page"] == number)
            page.contents_add(b"q", prepend=True)
            page.contents_add(f"Q q 1 0 0 RG 1 w {frames} Q".encode())
        pdf.save(target)


if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1].startswith("-"):
        sys.exit(__doc__)
    make(Path(sys.argv[1]).resolve())
