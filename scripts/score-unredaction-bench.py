#!/usr/bin/env python3
"""Compare what `excise unredact` reads in the unredaction bench with the known answers.

Runs only when someone starts it, through scripts/download-unredaction-bench.sh --score.

The answers are in tests/unredaction-bench/answers.tsv. They hold no text: each one is
the number of letters and digits of a published phrase, and the SHA-256 of those letters
in lower case with everything else left out. This program slides a window of that length
over what unredact read, and compares hashes. Spaces, line breaks and hyphens so make no
difference.

It keeps only verdicts. What unredact read is compared in memory and dropped: it is never
printed or saved, also not when something fails. UnredactionBenchTests in Excise.Cli.Tests
checks that with a made-up answer. The rule is for this benchmark only, because its real
documents hold what a court or an agency withheld. `excise unredact` itself shows what it reads.

The verdicts go to logs/unredaction-bench/, one file for each run, in the same order, so
that `diff` shows what changed between two versions.
"""

import argparse
import datetime
import hashlib
import json
import pathlib
import subprocess
import sys
import unicodedata

ROOT = pathlib.Path(__file__).resolve().parent.parent
BENCH = ROOT / "tests" / "unredaction-bench"
FILES = ROOT / "test-pdfs" / "unredaction-bench"
RESULTS = ROOT / "logs" / "unredaction-bench"
TECHNIQUES = {"1": "text under a box", "3": "text behind a blacked-out scan",
              "5": "same words elsewhere in the file", "8": "two releases of one document"}
FOUND, GUESSED, MISSED, FALSE_ALARM = "right", "right, as a guess", "MISSED", "WRONG, read something"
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


def verdict(row, command, files, reports):
    pdf = files / (row["id"] + ".pdf")
    other = None if row["other"] == "-" else files / (row["other"] + ".pdf")
    if not pdf.exists() or (other and not other.exists()):
        return "not downloaded"
    key = (pdf, other)
    if key not in reports:
        reports[key] = run_unredact(command, pdf, other)
    report = reports[key]
    if isinstance(report, str):
        return report
    if row["expect"] == "nothing":
        return FOUND if read_under_marks(report) == 0 else FALSE_ALARM
    page = None if row["page"] == "-" else int(row["page"])
    wanted = (report, other is not None, page, int(row["letters"]), row["sha256"])
    if holds(*wanted):
        return FOUND
    return GUESSED if other and holds(*wanted, confidence="candidate") else MISSED


def version_of(command):
    try:
        done = subprocess.run(command + ["--version"], capture_output=True, timeout=300)
        return done.stdout.decode("utf-8").split()[-1]
    except (OSError, subprocess.SubprocessError, ValueError, IndexError):
        return "unknown"


def summary(results):
    """Tab-separated counts for each technique. Documents that must report nothing count apart."""
    yield "technique\tanswers\tfound\tguessed\tmissed\tmust report nothing\twrongly reported\tnot scored"
    for technique in sorted({row["technique"] for row, _ in results}):
        mine = [(row["expect"], result) for row, result in results if row["technique"] == technique]
        phrases = [result for expect, result in mine if expect == "phrase"]
        controls = [result for expect, result in mine if expect == "nothing"]
        scored = (FOUND, GUESSED, MISSED, FALSE_ALARM)
        yield "\t".join(str(field) for field in (
            f"{technique} {TECHNIQUES.get(technique, '')}".strip(),
            len(phrases), phrases.count(FOUND), phrases.count(GUESSED), phrases.count(MISSED),
            len(controls), controls.count(FALSE_ALARM),
            sum(result not in scored for _, result in mine)))


def score(command, answers, files, output):
    reports = {}
    results = []
    for row in read_answers(answers):
        try:
            result = verdict(row, command, files, reports)
        except Exception as problem:  # only its type: a message can quote what was read
            result = f"failed: {type(problem).__name__}"
        results.append((row, result))
        print(f"{result:<24} {row['id']}  page {row['page']}  technique {row['technique']}  {row['expect']}")

    now = datetime.datetime.now(datetime.timezone.utc)
    lines = ["verdict\tid\tpage\ttechnique\texpect\tother"]
    lines += ["\t".join((result, *(row[c] for c in ("id", "page", "technique", "expect", "other")))) for row, result in results]
    lines += ["", *summary(results)]
    output.mkdir(parents=True, exist_ok=True)
    saved = output / f"{now:%Y%m%dT%H%M%S}Z.tsv"
    saved.write_text(f"# excise {version_of(command)}, {now:%Y-%m-%d %H:%M} UTC\n" + "\n".join(lines) + "\n", encoding="utf-8")

    print()
    for line in summary(results):
        print("{:<36}{:>8}{:>7}{:>9}{:>8}{:>21}{:>18}{:>12}".format(*line.split("\t")))
    print(f"\nSaved to {saved}")
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--hash-phrase", action="store_true",
                        help="read a phrase from standard input and print its letters and sha256 columns")
    parser.add_argument("--answers", type=pathlib.Path, default=BENCH / "answers.tsv", help="the list of answers")
    parser.add_argument("--files", type=pathlib.Path, default=FILES, help="the folder with the documents")
    parser.add_argument("--output", type=pathlib.Path, default=RESULTS, help="the folder for the results")
    parser.add_argument("command", nargs="*", help="how to start excise; default: dotnet run")
    options = parser.parse_args()
    if options.hash_phrase:
        letters = letters_of(sys.stdin.read())
        print(f"{len(letters)}\t{digest(letters)}")
        return 0
    command = options.command or ["dotnet", "run", "--project", str(ROOT / "Excise.Cli"), "-c", "Release", "--"]
    return score(command, options.answers, options.files, options.output)


if __name__ == "__main__":
    sys.exit(main())
