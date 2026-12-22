"""Turns the downloaded texts into Markdown for generate.sh."""
import re
import xml.etree.ElementTree as ET


def excerpt(name, title, author, start, end):
    lines = open(f"{name}.txt", encoding="utf-8-sig").read().replace("\r", "").split("\n")
    first, last = lines.index(start), lines.index(end)
    out = []
    for line in lines[first:last]:
        # "CHAPTER I." and "FEDERALIST No. 10" become headings.
        out.append(f"\n# {line}\n" if re.match(r"(CHAPTER|FEDERALIST) ", line) else line.replace("*", r"\*"))
    with open(f"{name}.md", "w", encoding="utf-8") as f:
        f.write(f'---\ntitle: "{title}"\nauthor: "{author}"\nlang: en\n---\n\n' + "\n".join(out))


excerpt("alice", "Alice’s Adventures in Wonderland", "Lewis Carroll", "CHAPTER I.", "CHAPTER III.")
excerpt("federalist", "The Federalist", "James Madison and Alexander Hamilton",
        "FEDERALIST No. 10", "FEDERALIST No. 12")

NS = "{http://efele.net/udhr}"
for key in ("arb", "heb", "hin", "cmn_hans", "jpn", "kor"):
    root = ET.parse(f"udhr_{key}.xml").getroot()
    out = [f'---\ntitle: "{root.find(NS + "title").text}"\n---\n']
    for part in root:
        if part.tag not in (NS + "preamble", NS + "article"):
            continue
        heading = part.find(NS + "title")
        if heading is not None:
            out.append(f"# {heading.text}\n")
        for item in part.iter():
            if item.tag == NS + "listitem":
                text = " ".join(p.text for p in item.iter(NS + "para") if p.text)
                out.append(f"-   {text}\n")
            elif item.tag == NS + "para" and item not in [p for i in part.iter(NS + "listitem") for p in i.iter(NS + "para")]:
                out.append(f"{item.text}\n")
    with open(f"udhr-{key.replace('_', '-')}.md", "w", encoding="utf-8") as f:
        f.write("\n".join(out))
