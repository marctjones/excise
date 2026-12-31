#!/usr/bin/env python3
"""Gives every tool the same tasks. README.md says how the parts fit together.

    run_tools.py <folder> [--tools excise,itext,...]

Writes <folder>/outputs/<tool>/<task>.pdf, and what each tool said to <folder>/outputs/<tool>/log.json.
Tools that need a person, such as Acrobat, put their files in a folder of the same form.
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor
from importlib.metadata import version
from pathlib import Path

import pikepdf
from pikepdf import Array, Dictionary, Name

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
LIMIT = 120     # seconds a tool may take for one task


def newest(pattern):
    found = sorted(ROOT.glob(pattern), key=lambda p: p.stat().st_mtime)
    if not found:
        sys.exit(f"Not built: {pattern}. README.md has the build commands.")
    return str(found[-1])


def run(command, warned=()):
    """What the program said. It starts with "failed" or "warned" where the exit code says so."""
    try:
        done = subprocess.run(command, capture_output=True, text=True, timeout=LIMIT)
    except subprocess.TimeoutExpired:
        return f"failed: no answer in {LIMIT} seconds"
    said = (done.stdout + done.stderr).strip()
    if done.returncode in warned:
        return f"warned: {said}"
    return said if done.returncode == 0 else f"failed: exit {done.returncode}. {said}"


def area_text(area):
    return ",".join(str(v) for v in [area["page"], *area["rect"]])


def excise(profile):
    cli = os.environ.get("EXCISE_CLI") or newest("Excise.Cli/bin/*/net10.0/excise.dll")
    areas = newest("tools/Excise.RedactAreas/bin/*/net10.0/excise-redact-areas.dll")

    def command(path, *arguments):
        return [*(["dotnet"] if path.endswith(".dll") else []), path, *arguments]

    def one(task, source, target):
        if task["mode"] == "area":
            return run(command(areas, str(source), str(target), profile, *map(area_text, task["areas"])))
        said = []
        with tempfile.TemporaryDirectory() as tmp:
            for i, term in enumerate(task["terms"]):
                step = Path(tmp) / f"{i}.pdf"
                said.append(run(command(cli, "redact", str(source), str(step), term, "--profile", profile), warned=[3]))
                if said[-1].startswith("failed") or not step.exists():
                    break
                source = step
            else:
                shutil.copy(source, target)
        return "\n".join(sorted(said, key=lambda text: not text.startswith(("failed", "warned"))))
    return each_task(one)


def pymupdf(*extra):
    def one(task, source, target):
        with tempfile.NamedTemporaryFile("w", suffix=".json", encoding="utf-8") as f:
            json.dump(task, f)
            f.flush()
            return run([sys.executable, str(HERE / "adapters/redact_pymupdf.py"), str(source), str(target), f.name, *extra])
    return each_task(one)


def itext(tasks, folder, out):
    """All tasks in one Java process, because starting Java takes longer than the redaction."""
    jars = os.environ.get("ITEXT_JARS") or str(ROOT / "tools/vendor/itext")
    if not list(Path(jars).glob("cleanup-*.jar")):
        sys.exit("No iText. Run scripts/download-itext.sh, or set ITEXT_JARS to a folder with its jars.")
    with tempfile.NamedTemporaryFile("w", suffix=".tsv", encoding="utf-8") as f:
        for task in tasks:
            wanted = task["terms"] if task["mode"] == "word" else [area_text(a) for a in task["areas"]]
            f.write("\t".join([str(folder / "tasks" / f"{task['id']}.pdf"), str(out / f"{task['id']}.pdf"), task["mode"], *wanted]) + "\n")
        f.flush()
        done = subprocess.run([shutil.which("java") or "/opt/homebrew/opt/openjdk/bin/java", "--class-path", f"{jars}/*",
                               str(HERE / "adapters/ItextRedact.java"), f.name], capture_output=True, text=True, timeout=600)
    said = {Path(k).stem: v for k, _, v in (line.partition("\t") for line in done.stdout.splitlines())}
    if not said:
        sys.exit(f"iText did not run:\n{done.stderr}")
    return {t["id"]: said[t["id"]] if said.get(t["id"]) == "ok" else f"failed: {said.get(t['id'])}" for t in tasks}


def each_task(one):
    def all_tasks(tasks, folder, out):
        with ThreadPoolExecutor(max_workers=min(4, os.cpu_count() or 1)) as pool:
            said = pool.map(lambda t: one(t, folder / "tasks" / f"{t['id']}.pdf", out / f"{t['id']}.pdf"), tasks)
            return {t["id"]: s for t, s in zip(tasks, said)}
    return all_tasks


# Three controls that say whether the scoring itself works.

def untouched(task, source, target):
    """Nothing was redacted: every task must score as a leak."""
    shutil.copy(source, target)
    return "copied"


def covered(task, source, target):
    """A black box on top and nothing removed, the classic mistake: every task must score as a leak. Tools draw
    their boxes in different ways, so the tasks take turns with five of them."""
    style = sum(map(ord, task["id"])) % 5
    with pikepdf.open(source) as pdf:
        for i, page in enumerate(pdf.pages, 1):
            for spot in (s for s in task["ink"] if s["page"] == i):
                l, b, r, t = spot["rect"][0] - 1, spot["rect"][1] - .5, spot["rect"][2] + 1, spot["rect"][3] + .5
                box, corners = f"{l:.2f} {b:.2f} {r - l:.2f} {t - b:.2f} re", f"{l:.2f} {b:.2f} m {r:.2f} {b:.2f} l {r:.2f} {t:.2f} l {l:.2f} {t:.2f} l h"
                draw = [f"0 g {box} f", f"0 g {corners} f*", f"{box} h 0 0 0 RG 0 0 0 rg B", "/Cover Do", ""][style]
                if style == 3:
                    form = pdf.make_stream(f"0 g {box} f".encode(), Type=Name.XObject, Subtype=Name.Form, BBox=[0, 0, 5000, 5000])
                    if "/XObject" not in page.Resources:
                        page.Resources.XObject = Dictionary()
                    page.Resources.XObject.Cover = form
                    page.contents_add(b"q /Cover Do Q")
                elif style == 4:
                    look = pdf.make_stream(f"0 g 0 0 {r - l:.2f} {t - b:.2f} re f".encode(), Type=Name.XObject, Subtype=Name.Form,
                                           BBox=[0, 0, r - l, t - b])
                    if "/Annots" not in page.obj:
                        page.obj.Annots = Array()
                    page.obj.Annots.append(pdf.make_indirect(Dictionary(Type=Name.Annot, Subtype=Name.Square, Rect=[l, b, r, t],
                                                                    F=4, AP=Dictionary(N=look))))
                else:
                    page.contents_add(b"q", prepend=True)
                    page.contents_add(f"Q q {draw} Q".encode())
        pdf.save(target)
    return "covered"


def never_there(task, source, target):
    """The same document made without the secret: no task may score as a leak or as damage. The space where the
    secret would be is still there, so its width is still a clue, as after every redaction that keeps the layout."""
    clean = source.parents[1] / "clean" / source.name
    if not clean.exists():
        return "failed: this document can't be made without the secret"
    shutil.copy(clean, target)
    return "copied"


TOOLS = {
    "excise": lambda: excise("standard"),
    "excise-maximum": lambda: excise("maximum"),
    "itext": lambda: itext,
    "pymupdf": lambda: pymupdf(),
    "pymupdf-scrub": lambda: pymupdf("scrub"),
    "control-untouched": lambda: each_task(untouched),
    "control-covered": lambda: each_task(covered),
    "control-never-there": lambda: each_task(never_there),
}


def version_of(name):
    """The program and its version, as the report names it."""
    if name.startswith("excise"):
        cli = os.environ.get("EXCISE_CLI") or newest("Excise.Cli/bin/*/net10.0/excise.dll")
        said = subprocess.run([*(["dotnet"] if cli.endswith(".dll") else []), cli, "--version"], capture_output=True, text=True).stdout.strip()
        return f"Excise {said}"
    if name == "itext":
        jars = Path(os.environ.get("ITEXT_JARS") or ROOT / "tools/vendor/itext")
        return ", ".join(sorted(p.stem for p in jars.glob("*.jar") if p.stem.startswith(("kernel-", "cleanup-"))))
    return f"PyMuPDF {version('pymupdf')}" if name.startswith("pymupdf") else None


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--tools", default=",".join(TOOLS))
    options = parser.parse_args()
    folder = options.folder.resolve()
    tasks = json.loads((folder / "tasks.json").read_text(encoding="utf-8"))["tasks"]
    for name in options.tools.split(","):
        if name not in TOOLS:
            sys.exit(f"No tool {name}. There are: {', '.join(TOOLS)}")
        tool = TOOLS[name]()
        out = folder / "outputs" / name
        shutil.rmtree(out, ignore_errors=True)
        out.mkdir(parents=True)
        said = tool(tasks, folder, out)
        (out / "log.json").write_text(json.dumps(said, ensure_ascii=False, indent=1), encoding="utf-8")
        versions = folder / "outputs" / "versions.json"
        known = json.loads(versions.read_text(encoding="utf-8")) if versions.exists() else {}
        if version_of(name):
            versions.write_text(json.dumps(known | {name: version_of(name)}, indent=1), encoding="utf-8")
        failed = [t for t, s in said.items() if s.startswith("failed")]
        print(f"{name}: {len(said) - len(failed)} of {len(tasks)} done" + (f", failed: {', '.join(failed)}" if failed else ""))


if __name__ == "__main__":
    main()
