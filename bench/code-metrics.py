#!/usr/bin/env python3
"""Measure the shipping code with the .NET SDK's code-metrics rules and compare it with a recorded version.

Complexity of methods, and how many other types a method or type uses. The maintainability index is left out:
it only repeated what complexity already showed.

usage: code-metrics.py [--record VERSION] [--against VERSION] [--source DIR] [--output-dir DIR]

Builds the shipping projects into their own folder, so bin/ and obj/ stay as they are. Writes
latest-code-metrics.md and latest-code-metrics.json to the output folder (logs/benchmarks). Compares with the
newest version recorded in bench/code-metrics/, or with --against. --record saves this measurement there.
--source measures another checkout, such as a git worktree of an older tag. A worse number never fails the run.
"""
import argparse
import collections
import datetime
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys
import urllib.parse

ROOT = pathlib.Path(__file__).resolve().parent.parent
SUPPORT = ROOT / "bench" / "code-metrics"
# Between them these reference every other project that ships, except Excise.Android, which needs its workload.
PROJECTS = ["Excise.Desktop", "Excise.Cli", "Excise.Native", "Excise.Pages", "Excise.XfaJavaScript"]
MESSAGES = {
    "CA1502": re.compile(r"^'(.+)' has a cyclomatic complexity of '(\d+)'"),
    "CA1506": re.compile(r"^'(.+)' is coupled with '(\d+)' different types"),
}
# What a record keeps, so that a change shows before it reaches a limit. The totals count everything.
KEEP = {
    "complexity": lambda value: value > 10,
    "type coupling": lambda value: value > 40,
    "method coupling": lambda value: value > 20,
}
FORWARD = 2  # a method that only passes the call on
ROWS = 15  # the longest list in the report

Item = collections.namedtuple("Item", "metric name file value")


def version_key(version):
    return [int(part) for part in re.findall(r"\d+", version)]


def run(*command, cwd):
    return subprocess.run(command, cwd=cwd, capture_output=True, text=True, check=True).stdout.strip()


def build(source, work):
    """One SARIF file for each shipping project of the checkout."""
    shutil.rmtree(work, ignore_errors=True)
    sarif = work / "sarif"
    sarif.mkdir(parents=True)
    for project in PROJECTS:
        if not (source / project).is_dir():
            continue
        # Style rules and the package audit do not change the numbers, and would stop an older tag from building.
        command = [
            "dotnet", "build", str(source / project), "--artifacts-path", str(work / "build"),
            "-v", "quiet", "-nologo",
            f"-p:CustomAfterMicrosoftCommonTargets={SUPPORT / 'measure.targets'}",
            f"-p:CodeMetricsDirectory={sarif}{os.sep}",
            "-p:TreatWarningsAsErrors=false", "-p:EnforceCodeStyleInBuild=false", "-p:NuGetAudit=false",
        ]
        result = subprocess.run(command, cwd=source, capture_output=True, text=True)
        if result.returncode != 0:
            sys.exit(f"{project} did not build:\n{(result.stdout + result.stderr)[-4000:]}")
    return sorted(sarif.glob("*.sarif"))


def read(source, files):
    """Every number the rules reported for the checkout's own source files."""
    found = {}
    for file in files:
        for sarif_run in json.loads(file.read_text(encoding="utf-8-sig"))["runs"]:
            for result in sarif_run.get("results", []):
                pattern = MESSAGES.get(result["ruleId"])
                match = pattern and pattern.match(result["message"]["text"])
                if not match or not result.get("locations"):
                    continue
                place = result["locations"][0]["physicalLocation"]
                path = urllib.parse.unquote(urllib.parse.urlparse(place["artifactLocation"]["uri"]).path)
                path = re.sub(r"^/(?=[A-Za-z]:)", "", path)  # file:///C:/...
                try:
                    path = pathlib.Path(path).relative_to(source).as_posix()
                except ValueError:
                    continue
                if path.startswith("logs/") or path.endswith(".g.cs"):
                    continue  # generated
                spot = (path, match[1], place["region"]["startLine"], place["region"].get("startColumn"))
                found.setdefault(result["ruleId"], {})[spot] = int(match[2])
    if set(found) != set(MESSAGES):
        sys.exit("The build reported no code metrics.")
    items = []
    for rule, spots in found.items():
        for spot, value in spots.items():
            # Only a method has a complexity. What is left after the methods are types, and fields with small numbers.
            metric = "complexity" if rule == "CA1502" else "method coupling" if spot in found["CA1502"] else "type coupling"
            items.append(Item(metric, spot[1], spot[0], value))
    return sorted(items, key=lambda item: (item.metric, item.file, item.name, -item.value))


def limits():
    text = (ROOT / "CodeMetricsConfig.txt").read_text(encoding="utf-8")
    values = {key: int(value) for key, value in re.findall(r"^(CA\d+(?:\(\w+\))?):\s*(\d+)", text, re.MULTILINE)}
    return {
        "complexity": values["CA1502"],
        "type coupling": values["CA1506(Type)"],
        "method coupling": values["CA1506(Method)"],
    }


def is_finding(item, limit):
    return item.value > limit[item.metric]


def totals(items):
    complexity = [item.value for item in items if item.metric == "complexity"]
    return {"methods": len(complexity), "complexity": sum(complexity)}


def save(path, header, items):
    """One item on a line, so that git shows what changed."""
    lines = ",\n".join("    " + json.dumps(list(item), ensure_ascii=False) for item in items)
    head = json.dumps(header, indent=2, ensure_ascii=False).rstrip("}").rstrip()
    path.write_text(f'{head},\n  "items": [\n{lines}\n  ]\n}}\n', encoding="utf-8")


def load(path):
    record = json.loads(path.read_text(encoding="utf-8"))
    record["items"] = [Item(*item) for item in record["items"]]
    return record


def pair(old, new):
    """(old, new) for each item, matched by name and never by line number.

    First inside the same file, equal numbers first, so that an unchanged overload is not taken for a changed one.
    Then a method or type that is left over once on each side has moved to another file, also when a call to it stayed
    behind under the old name: moving code does not make it simpler. None stands for "not there".
    """
    pairs, old_left, new_left, forwards = [], [], [], {}

    def group(items, key):
        groups = collections.defaultdict(list)
        for item in items:
            groups[key(item)].append(item)
        return groups

    by_file = lambda item: (item.metric, item.file, item.name)
    before, after = group(old, by_file), group(new, by_file)
    for key in before.keys() | after.keys():
        was, now = list(before[key]), list(after[key])
        for item in list(was):
            same = next((other for other in now if other.value == item.value), None)
            if same:
                pairs.append((item, same))
                was.remove(item)
                now.remove(same)
        was.sort(key=lambda item: -item.value)
        now.sort(key=lambda item: -item.value)
        count = min(len(was), len(now))
        for item, other in zip(was[:count], now[:count]):
            if other.value <= FORWARD < item.value:
                old_left.append(item)
                forwards[item] = other
            else:
                pairs.append((item, other))
        old_left += was[count:]
        new_left += now[count:]

    by_name = lambda item: (item.metric, item.name)
    before, after = group(old_left, by_name), group(new_left, by_name)
    for key in before.keys() | after.keys():
        was, now = before[key], after[key]
        large = [item for item in now if item.value > FORWARD]
        if len(was) == len(large) == 1 and key[1] != ".ctor":
            pairs.append((was[0], large[0]))
            now = [item for item in now if item is not large[0]]
        else:
            pairs += [(item, forwards.get(item)) for item in was]
        pairs += [(None, item) for item in now]
    return pairs


def report(record, everything, old, history, limit):
    out = ["# Code metrics", ""]
    name = record["version"] or record["commit"][:9]
    out.append(f"Measured {name} on {record['date']} with the rules of .NET SDK {record['sdk']}."
               + (" The checkout had uncommitted changes." if record["dirty"] else ""))
    out.append("Nothing here fails a build or a benchmark.")
    out += ["", "| Version | Methods | Total complexity | Average | "
            f"Complex methods (over {limit['complexity']}) | Coupled types (over {limit['type coupling']}) | Coupled methods (over {limit['method coupling']}) |",
            "|---|---|---|---|---|---|---|"]
    for row in history + [record]:
        counts = collections.Counter(item.metric for item in row["items"] if is_finding(item, limit))
        methods, complexity = row["totals"]["methods"], row["totals"]["complexity"]
        label = row["version"] or f"{row['commit'][:9]} (now)"
        out.append(f"| {label} | {methods:,} | {complexity:,} | {complexity / methods:.2f} | "
                   + " | ".join(str(counts[metric]) for metric in limit) + " |")
    if old is None:
        return "\n".join(out + ["", "There is no recorded version to compare with.", ""])

    if old["sdk"] != record["sdk"]:
        out += ["", f"{old['version']} was measured with SDK {old['sdk']}. Another SDK can count differently."]
    worse, better, new, gone, added, removed = [], [], [], [], [], []
    for was, now in pair(old["items"], everything):
        if was is None and not KEEP[now.metric](now.value):
            continue  # small, and small or absent before
        item = now or was
        was_finding, now_finding = bool(was) and is_finding(was, limit), bool(now) and is_finding(now, limit)
        row = f"| {item.metric} | `{item.name}` | {was.value if was else '-'} | {now.value if now else '-'} | `{item.file}` |"
        if now_finding and not was_finding:
            new.append((now.value, row))
        elif was_finding and not now_finding:
            gone.append((was.value, row))
        if was is None:
            added.append(now)
        elif now is None:
            removed.append(was)
        elif was.value != now.value:
            change = now.value - was.value
            (worse if change > 0 else better).append((abs(change), row))

    out += ["", f"## Compared with {old['version']}", "",
            f"- Got worse: {len(worse)}. Got better: {len(better)}.",
            f"- Findings (past a limit): {len(new)} new, {len(gone)} gone.",
            f"- Not in the {old['version']} record, because they are new or were small then: {len(added)}.",
            f"- In that record, and since removed, renamed or split: {len(removed)}."]
    for title, rows in ("New findings", new), ("Findings that are gone", gone), ("Got worse", worse), ("Got better", better):
        if not rows:
            continue
        rows.sort(key=lambda entry: (-entry[0], entry[1]))
        out += ["", f"### {title}", "", f"| Measure | Name | {old['version']} | Now | File |", "|---|---|---|---|---|"]
        out += [row for _, row in rows[:ROWS]]
        if len(rows) > ROWS:
            out += ["", f"Smaller changes not listed: {len(rows) - ROWS}."]
    return "\n".join(out + [""])


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--record", metavar="VERSION")
    parser.add_argument("--against", metavar="VERSION")
    parser.add_argument("--source", type=pathlib.Path, default=ROOT)
    parser.add_argument("--output-dir", type=pathlib.Path, default=ROOT / "logs" / "benchmarks")
    options = parser.parse_args()
    source, output = options.source.resolve(), options.output_dir.resolve()

    records = {path.stem: path for path in SUPPORT.glob("*.json") if path.stem != options.record}
    if options.against and options.against not in records:
        parser.error(f"{options.against} is not recorded. Recorded: {', '.join(sorted(records, key=version_key))}")

    everything = read(source, build(source, output / "code-metrics-build"))
    record = {
        "version": options.record,
        "commit": run("git", "rev-parse", "HEAD", cwd=source),
        "dirty": bool(run("git", "status", "--porcelain", "--untracked-files=no", cwd=source)),
        "date": datetime.date.today().isoformat(),
        "sdk": run("dotnet", "--version", cwd=source),
        "totals": totals(everything),
    }
    kept = [item for item in everything if KEEP[item.metric](item.value)]
    shutil.rmtree(output / "code-metrics-build")
    save(output / "latest-code-metrics.json", record, kept)
    if options.record:
        save(SUPPORT / f"{options.record}.json", record, kept)

    history = [load(records[version]) for version in sorted(records, key=version_key)]
    if options.record:
        history = [row for row in history if version_key(row["version"]) < version_key(options.record)]
    old = next((row for row in history if row["version"] == options.against), None) if options.against else (history or [None])[-1]
    text = report({**record, "items": kept}, everything, old, history, limits())
    (output / "latest-code-metrics.md").write_text(text, encoding="utf-8")
    print(text)
    print(f"Written to {output / 'latest-code-metrics.md'}", file=sys.stderr)


if __name__ == "__main__":
    main()
