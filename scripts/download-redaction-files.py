#!/usr/bin/env python3
"""Downloads the real documents for trying redaction: the lists in tests/redaction-files/.

    scripts/download-redaction-files.py                   everything that isn't here yet
    scripts/download-redaction-files.py unredacted        one list only
    scripts/download-redaction-files.py --check           looks at the files that are here, downloads nothing
    scripts/download-redaction-files.py --hash URL ...    prints new lines for a list, keeps nothing

The PDFs go to test-pdfs/redaction-files/<list>/<id>.pdf, which Git ignores. A file whose SHA-256 isn't the one in
the list is deleted, because the notes and answers belong to exactly the listed bytes.
"""
import csv
import hashlib
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LISTS, FILES = ROOT / "tests/redaction-files", ROOT / "test-pdfs/redaction-files"
COLUMNS = ["id", "sha256", "bytes", "source", "made_with", "url", "note"]
AGENT = "excise-redaction-files/1.0"
WAIT = 1            # seconds between two downloads


def read(path):
    with path.open(encoding="utf-8", newline="") as f:
        lines = csv.reader((line for line in f if line.strip() and not line.startswith("#")), delimiter="\t", quoting=csv.QUOTE_NONE)
        header = next(lines, None)
        if header != COLUMNS:
            return None             # another table beside the lists
        rows = [dict(zip(COLUMNS, line)) for line in lines]
    for row in rows:
        if len(row) != len(COLUMNS) or "/" in row["id"] or ".." in row["id"] or not row["url"].startswith("https://"):
            sys.exit(f"{path.name}: this line is wrong: {row}")
    return rows


def fetch(url):
    """The bytes. Tries three times when the server is busy. Follows a redirect to another host."""
    for attempt in range(3):
        try:
            with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": AGENT}), timeout=120) as answer:
                return answer.read()
        except urllib.error.HTTPError as error:
            if attempt == 2 or error.code not in (429, 500, 502, 503, 504):
                raise
        except OSError:
            if attempt == 2:
                raise
        time.sleep(5 * (attempt + 1))


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main(arguments):
    if arguments[:1] == ["--hash"]:
        for url in arguments[1:]:
            data = fetch(url)
            print("\t".join([Path(url).stem, sha(data), str(len(data)), "?", "?", url, "-"]))
        return
    check = "--check" in arguments
    wanted = [a for a in arguments if a != "--check"]
    lists = {p.stem: rows for p in sorted(LISTS.glob("*.tsv")) if (rows := read(p)) is not None}
    if any(w not in lists for w in wanted):
        sys.exit(f"{__doc__}\nLists: {', '.join(lists)}")
    here, new, missing = 0, 0, []
    for name in wanted or lists:
        for row in lists[name]:
            target = FILES / name / f"{row['id']}.pdf"
            if target.exists():
                if sha(target.read_bytes()) == row["sha256"]:
                    here += 1
                    continue
                target.unlink()
            if check:
                missing.append(f"{name}/{row['id']}: not here, or not the listed file")
                continue
            try:
                data = fetch(row["url"])
            except OSError as error:
                missing.append(f"{name}/{row['id']}: {error}. {row['url']}" + (f" Note: {row['note']}" if row["note"] != "-" else ""))
                continue
            finally:
                time.sleep(WAIT)
            if sha(data) != row["sha256"]:
                missing.append(f"{name}/{row['id']}: the file at this address has changed. {row['url']}")
                continue
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
            new += 1
            print(f"{name}/{row['id']}")
    print(f"{here} were here, {new} downloaded, {len(missing)} missing")
    if missing:
        sys.exit("\n".join(missing))


if __name__ == "__main__":
    main(sys.argv[1:])
