"""PyMuPDF on the tasks of the redaction comparison. AGPL: run as a program of its own, never part of Excise.

    redact_pymupdf.py <in.pdf> <out.pdf> <task.json> [scrub]

It finds words with PyMuPDF's own search and applies the redactions with its default settings: text and covered
drawings are removed, and pictures lose the pixels under the area. "scrub" also runs Document.scrub(), which is
its cleaning of metadata, attachments, scripts, links and hidden text.
"""
import json
import sys

import pymupdf

source, target, task_file = sys.argv[1:4]
with open(task_file, encoding="utf-8") as f:
    task = json.load(f)
document = pymupdf.open(source)
marks = 0
for page in document:
    # Search results, areas and marks agree on where things are only while the page is not turned.
    rotation = page.rotation
    page.set_rotation(0)
    found = [q for term in task["terms"] for q in page.search_for(term, quads=True)]
    for area in task["areas"]:
        if area["page"] == page.number + 1:
            found.append((pymupdf.Rect(area["rect"]) * page.transformation_matrix).normalize())
    for spot in found:
        page.add_redact_annot(spot, fill=(0, 0, 0))
    if found:
        page.apply_redactions()
    page.set_rotation(rotation)
    marks += len(found)
if len(sys.argv) > 4:
    document.scrub()
document.save(target, garbage=4, deflate=True)
print(f"{marks} marks")
