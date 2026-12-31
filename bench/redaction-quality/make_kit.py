#!/usr/bin/env python3
"""Makes the folder for the tools that need a person: Acrobat Pro and Foxit. README.md has the steps.

    make_kit.py <folder>        writes <folder>/kit/

kit/README.md has the steps for Acrobat, kit/files the PDFs, and kit/acrobat.js is the script for Acrobat's action.
kit/by-hand.md lists the tasks for someone who does them with the mouse. Where an area has to be drawn, kit/shown has
a copy with a red frame.
"""
import json
import shutil
import sys
from pathlib import Path

import pikepdf

HERE = Path(__file__).resolve().parent
STEPS = """# What to do in Acrobat Pro

Everything runs on the {count} PDFs in `files`. Make a folder `outputs` beside this folder `kit`, with the folders
`acrobat`, `acrobat-sanitize` and `acrobat-by-hand` in it. Write down Acrobat's version. Change no other setting.

## Run 1: redaction alone

1. Tools, Action Wizard, Create New Action. Add these two steps:
   - *Execute JavaScript*. Specify Settings, and paste all of `acrobat.js`. Untick *Prompt User*.
   - *Save*, to `outputs/acrobat`, with the same file names.
2. Try it on three files first: `contract-word.pdf`, `scan-area.pdf` and `real-motion-mac.pdf`. Open the results and
   the JavaScript console (Ctrl+J, on a Mac Cmd+J). It has to say "applied" for each.
3. Run it on the whole folder `files`. Copy the text of the console to `outputs/acrobat/console.txt`.

## Run 2: redaction, then removal of hidden information

1. Copy the action. Between the two steps add *Remove Hidden Information*, from the group Protection. Untick
   *Prompt User* and leave everything ticked in its settings.
2. Save to `outputs/acrobat-sanitize`. Run it on the same folder `files`, not on the results of run 1.
   Copy the console to `outputs/acrobat-sanitize/console.txt`.

If your version has no such step, open each result of run 1, use Redact a PDF, Sanitize Document, and save it to
`outputs/acrobat-sanitize`. *Sanitize* removes more than that step, so note which of the two you used.

## Run 3: Acrobat's own search, with the mouse

The script finds the words itself, because Acrobat gives scripts no way to its search. So do the {short} tasks in
`by-hand.md` too, and save them to `outputs/acrobat-by-hand`. When Acrobat offers to remove hidden information as
well, say no, and note that it offered.

A file that Acrobat refuses to change, such as a signed one, is a result: leave it out and note what Acrobat said.
"""
# Enough to compare a tool's own search and its drawing by hand, in under an hour.
SHORT = ["contract-word", "names-word", "line-break-word", "languages-word", "hebrew-word", "scan-word", "form-word", "links-word",
         "properties-word", "comments-word", "tags-word", "hidden-text-word", "dense-table-area", "scan-area", "picture-jpeg-area",
         "signature-picture-area", "outlined-area", "signature-lines-area", "form-area", "real-address-nuance", "real-emails-acrobat", "real-motion-scan-acrobat",
         "real-summons-fields", "real-w9-form", "real-stamp-area", "real-patent-scan-area"]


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
    (kit / "README.md").write_text(STEPS.format(count=len(tasks), short=sum(t["id"] in SHORT for t in tasks)), encoding="utf-8")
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
