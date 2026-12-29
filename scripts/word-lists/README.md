# Word lists for `excise unredact`

`build-word-lists.py` makes one file for each language the interface has: English, French, German, Spanish, Italian
and Brazilian Portuguese. People download the files they want and pass them on:

```bash
excise unredact file.pdf --words-from en.tsv
```

The files are not part of Excise, and Excise never downloads them. The script runs by hand only:

```bash
python3 scripts/word-lists/build-word-lists.py <output folder> [language ...]
```

Each file holds common words, first names and surnames, marked as such, with how often each was counted. Names are ranked
among names and words among words; the two counts can't be compared. A name that fewer than three people have in Wikidata is left out.

## Sources and licenses

| What | Languages | Source | License | Attribution |
|---|---|---|---|---|
| First names, surnames | all six | [Wikidata](https://www.wikidata.org), the people it describes, by citizenship | CC0 1.0 | none needed |
| Common words | English, French, German, Spanish, Italian | [Google Books Ngram data](https://storage.googleapis.com/books/ngrams/books/datasetsv3.html), version 20200217, as cleaned in [google-books-ngram-frequency](https://github.com/orgtre/google-books-ngram-frequency) | CC BY 3.0 Unported, both | credit, a link to the license and a note of the changes: all three are in the head of each file and must stay there |
| Common words | Brazilian Portuguese | [Mozilla Common Voice](https://github.com/common-voice/common-voice), sentences that volunteers wrote | CC0 1.0 | none needed |

So `pt-BR.tsv` is CC0 throughout. In the other five the names are CC0 and the words CC BY 3.0. None of the data is
share-alike or GPL. The script is under Excise's own MIT license.

Not used: FrequencyWords and wordfreq (CC BY-SA 4.0, partly counted in film subtitles), and the lists of the Leipzig
Corpora Collection, whose site keeps programs out.

## What the lists are and aren't

- Wikidata describes well-known people. Its surnames follow the population less closely than a census would, and it names
  few surnames for Brazil.
- The Common Voice sentences mix Brazilian and European Portuguese.
- A word that fits the gap of a redaction is a possibility, not proof. A long list makes more words fit, so the names
  in the file itself and in related files are tried first.
