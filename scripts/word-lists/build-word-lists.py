#!/usr/bin/env python3
"""Builds the word lists for `excise unredact --words-from`, one file for each language.

Run by hand only:  python3 scripts/word-lists/build-word-lists.py <output folder> [language ...]

It downloads its sources, so it is not part of Excise, which never uses the network. README.md in this folder
lists the sources and their licenses. Needs Python 3.9 and nothing else. It takes half an hour or more, because it asks
Wikidata one question a minute, and keeps the answers in <output folder>/answers, so that a second run goes on
where the first stopped. Delete that folder for new data.
"""

import csv
import datetime
import hashlib
import io
import re
import sys
import time
import urllib.parse
import urllib.request
from collections import Counter
from pathlib import Path

AGENT = "word-list-builder/1.0"
WIKIDATA = "https://query.wikidata.org/sparql"
BOOKS = "https://raw.githubusercontent.com/orgtre/google-books-ngram-frequency/main/ngrams/1grams_{}.csv"
VOICE = "https://raw.githubusercontent.com/common-voice/common-voice/main/server/data/{}/sentence-collector.txt"

BOOKS_CREDIT = [
    "Words: Google Books Ngram Viewer data, version 20200217 (https://books.google.com/ngrams),",
    "  as cleaned in https://github.com/orgtre/google-books-ngram-frequency",
    "  License: Creative Commons Attribution 3.0 Unported, https://creativecommons.org/licenses/by/3.0/",
    "  Changed: only the words and their counts are kept, in another file format.",
]
VOICE_CREDIT = [
    "Words: counted in the sentences that volunteers wrote for Mozilla Common Voice",
    "  (https://github.com/common-voice/common-voice, server/data)",
    "  License: CC0 1.0, no attribution needed",
]
NAMES_CREDIT = [
    "Names: Wikidata (https://www.wikidata.org), first names and surnames of the people it describes, by citizenship",
    "  License: CC0 1.0, no attribution needed",
]

# Code: name, countries as Wikidata numbers, words from.
LANGUAGES = {
    "en": ("English", ["Q30", "Q145", "Q16", "Q408"], "english"),
    "fr": ("French", ["Q142", "Q31"], "french"),
    "de": ("German", ["Q183", "Q40"], "german"),
    "es": ("Spanish", ["Q29", "Q96", "Q414"], "spanish"),
    "it": ("Italian", ["Q38"], "italian"),
    "pt-BR": ("Brazilian Portuguese", ["Q155"], None),
}

KINDS = {"first name": ("P735", 6000), "surname": ("P734", 20000)}   # The Wikidata property, and how many to keep.
SECONDS_BETWEEN_QUESTIONS = 62

FEWEST_PEOPLE = 3      # A name fewer people have is left out, so that no entry points at one person.
FEWEST_SENTENCES = 3   # A word seen less often in the sentences is mostly a slip.

NAME = re.compile(r"[^\W\d_]+(?:[ '\u2019-][^\W\d_]+)*")
WORD = re.compile(r"[^\W\d_]+(?:['\u2019-][^\W\d_]+)*")
LATIN = re.compile(r"[A-Za-z\u00C0-\u024F\u1E00-\u1EFF '\u2019-]+")


def get(url, **headers):
    for attempt in range(8):
        try:
            with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": AGENT, **headers}), timeout=90) as reply:
                return reply.read()
        except OSError as error:
            if attempt == 7:
                raise
            print(f"  again after: {error}", file=sys.stderr)
            time.sleep(SECONDS_BETWEEN_QUESTIONS)


def ask_wikidata(query, answers):
    """The answer to a query as CSV, from the folder of answers if it is there."""
    saved = answers / (hashlib.sha256(query.encode()).hexdigest()[:16] + ".csv")
    if not saved.exists():
        reply = get(WIKIDATA + "?" + urllib.parse.urlencode({"query": query}), Accept="text/csv")
        # Out of time, the server breaks off in the middle of a good answer and adds its error.
        if b"Exception" in reply:
            sys.exit(f"Wikidata broke off its answer. Run this again later.\n{query}")
        saved.write_bytes(reply)
        time.sleep(SECONDS_BETWEEN_QUESTIONS)
    return csv.DictReader(io.StringIO(saved.read_text("utf-8")))


def names(country, prop, language, answers):
    """How many people of a country have each name. The label is the language's own, else the one for all languages."""
    query = f"""
        SELECT ?itemLabel ?people WHERE {{
          {{ SELECT ?item (COUNT(*) AS ?people) WHERE {{ ?person wdt:P27 wd:{country}; wdt:{prop} ?item }}
             GROUP BY ?item HAVING(COUNT(*) >= {FEWEST_PEOPLE}) }}
          SERVICE wikibase:label {{ bd:serviceParam wikibase:language "{language.split("-")[0]},mul,en" }}
        }}"""
    counts = Counter()
    for row in ask_wikidata(query, answers):
        name = row["itemLabel"].strip()
        if len(name) > 1 and name[0].isupper() and NAME.fullmatch(name) and LATIN.fullmatch(name):
            counts[name] += int(row["people"])
    return counts


def words(language, books):
    """The common words with their counts, and what to say about them."""
    data = get(BOOKS.format(books) if books else VOICE.format(language.split("-")[0]))
    print(f"{language}: words from a file with SHA-256 {hashlib.sha256(data).hexdigest()}")
    text = data.decode("utf-8")
    if books:
        return Counter({row["ngram"]: int(row["freq"]) for row in csv.DictReader(io.StringIO(text))
                        if WORD.fullmatch(row["ngram"])}), BOOKS_CREDIT

    seen = Counter(WORD.findall(text))
    counts = Counter()
    for word, count in seen.items():
        # The first word of a sentence has a capital. Where the small form is common too, both are the one word.
        counts[word.lower() if seen[word.lower()] * 4 >= count else word] += count
    return Counter({w: n for w, n in counts.items() if n >= FEWEST_SENTENCES and len(w) > 1 and LATIN.fullmatch(w)}), VOICE_CREDIT


def build(language, folder):
    title, countries, books = LANGUAGES[language]
    common, credit = words(language, books)
    lines = [f"{word}\tword\t{count}" for word, count in ranked(common)]
    answers = folder / "answers"
    answers.mkdir(exist_ok=True)
    for kind, (prop, most) in KINDS.items():
        people = sum((names(country, prop, language, answers) for country in countries), Counter())
        lines += [f"{name}\t{kind}\t{count}" for name, count in ranked(people)[:most]]

    today = datetime.date.today().isoformat()
    head = ["excise word list", f"{title}, made on {today} for: excise unredact file.pdf --words-from {language}.tsv",
            "Each line: the word, its kind, and how often it was counted, with tabs between them.",
            "", *credit, *NAMES_CREDIT, "",
            "A word that fits the gap of a redaction is a possibility, not proof."]
    path = folder / f"{language}.tsv"
    path.write_text("\n".join([("# " + line).rstrip() for line in head] + lines) + "\n", encoding="utf-8", newline="\n")
    print(f"{path}: {len(lines)} entries, {path.stat().st_size / 1e6:.1f} MB")


def ranked(counts):
    return sorted(counts.items(), key=lambda entry: (-entry[1], entry[0]))


def main():
    if len(sys.argv) < 2 or not set(sys.argv[2:]) <= set(LANGUAGES):
        sys.exit(f"{__doc__}\nLanguages: {', '.join(LANGUAGES)}")
    folder = Path(sys.argv[1])
    folder.mkdir(parents=True, exist_ok=True)
    for language in sys.argv[2:] or LANGUAGES:
        build(language, folder)


if __name__ == "__main__":
    main()
