#!/usr/bin/env python3
"""Compare what `excise unredact` reads in the unredaction bench with the known answers.

Runs only when someone starts it, through scripts/download-unredaction-bench.sh --score.

The answers are in tests/unredaction-bench/answers.tsv. They hold no text: each one is
the number of letters and digits of a published phrase, and the SHA-256 of those letters
in lower case with everything else left out. This program slides a window of that length
over what unredact read, and compares hashes. Spaces, line breaks and hyphens so make no
difference. It never prints a phrase or anything unredact read.
"""

import argparse
import hashlib
import json
import pathlib
import subprocess
import sys
import unicodedata

ROOT = pathlib.Path(__file__).resolve().parent.parent
BENCH = ROOT / "tests" / "unredaction-bench"
FILES = ROOT / "test-pdfs" / "unredaction-bench"
COLUMNS = ["id", "page", "technique", "expect", "letters", "sha256", "other", "source_url", "note"]


def letters_of(text):
    folded = unicodedata.normalize("NFKC", text).casefold()
    return "".join(c for c in folded if c.isalnum())


def digest(letters):
    return hashlib.sha256(letters.encode("utf-8")).hexdigest()


def read_answers(path):
    rows = []
    for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        if not line or line.startswith("#"):
            continue
        fields = line.split("\t")
        if len(fields) != len(COLUMNS):
            sys.exit(f"{path.name} line {number}: {len(fields)} fields, expected {len(COLUMNS)}")
        row = dict(zip(COLUMNS, fields))
        if row["expect"] not in ("phrase", "nothing"):
            sys.exit(f"{path.name} line {number}: expect must be phrase or nothing")
        rows.append(row)
    return rows


def run_unredact(command, pdf, other):
    arguments = command + ["unredact", str(pdf), "--json"]
    if other:
        arguments += ["--compare", str(other)]
    done = subprocess.run(arguments, capture_output=True, timeout=300)
    if other and b"--compare" in done.stderr:
        return "needs unredact --compare"
    try:
        return json.loads(done.stdout.decode("utf-8")).get("report") or "no report"
    except ValueError:
        return "no report"


def findings(report, compared, confidence="certain"):
    """(page or None, text) of what unredact reads as hidden, without a scan's own searchable text.

    For two releases, confidence "candidate" gives the guesses instead.
    """
    recovery = report.get("recovery") or {}
    if compared:
        for group in ("linked", "unlinked", "documentLevel"):
            for item in recovery.get(group) or []:
                if item.get("channel") == "other-release" and item.get("confidence") == confidence:
                    yield item.get("page"), item.get("text") or " ".join(item.get("candidates") or [])
        return
    for item in report.get("certain") or []:
        if item.get("class") not in ("ScanText", "DocumentFurniture"):
            yield item.get("page"), item.get("text") or ""
    for item in recovery.get("linked") or []:
        if item.get("confidence") == "certain":
            yield item.get("page"), item.get("text") or ""


def holds(report, compared, page, length, wanted, confidence="certain"):
    single = [letters_of(text) for where, text in findings(report, compared, confidence) if page is None or where in (page, None, 0)]
    # A sentence over several lines is several findings, so also read them in order as one.
    for text in single + ["".join(single)]:
        for start in range(len(text) - length + 1):
            if digest(text[start:start + length]) == wanted:
                return True
    return False


def read_under_marks(report):
    recovery = report.get("recovery") or {}
    return (recovery.get("marksRecovered") or 0) + (recovery.get("marksPartiallyRecovered") or 0)


def score(command):
    reports = {}
    counts = {}
    for row in read_answers(BENCH / "answers.tsv"):
        pdf = FILES / (row["id"] + ".pdf")
        other = None if row["other"] == "-" else FILES / (row["other"] + ".pdf")
        if not pdf.exists() or (other and not other.exists()):
            result = "not downloaded"
        else:
            key = (pdf, other)
            if key not in reports:
                reports[key] = run_unredact(command, pdf, other)
            report = reports[key]
            if isinstance(report, str):
                result = report
            elif row["expect"] == "nothing":
                result = "right" if read_under_marks(report) == 0 else "WRONG, read something"
            else:
                page = None if row["page"] == "-" else int(row["page"])
                wanted = (report, other is not None, page, int(row["letters"]), row["sha256"])
                result = ("right" if holds(*wanted)
                          else "right, as a guess" if other and holds(*wanted, confidence="candidate")
                          else "MISSED")
        counts[result] = counts.get(result, 0) + 1
        print(f"{result:<24} {row['id']}  page {row['page']}  technique {row['technique']}  {row['expect']}")
    print()
    print(", ".join(f"{count} {name}" for name, count in sorted(counts.items())))
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--hash-phrase", action="store_true",
                        help="read a phrase from standard input and print its letters and sha256 columns")
    parser.add_argument("command", nargs="*", help="how to start excise; default: dotnet run")
    options = parser.parse_args()
    if options.hash_phrase:
        letters = letters_of(sys.stdin.read())
        print(f"{len(letters)}\t{digest(letters)}")
        return 0
    command = options.command or ["dotnet", "run", "--project", str(ROOT / "Excise.Cli"), "-c", "Release", "--"]
    return score(command)


if __name__ == "__main__":
    sys.exit(main())
