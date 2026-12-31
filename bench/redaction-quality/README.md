# Redaction compared with other tools

Gives every tool the same PDFs and the same requests, and scores the results the same way. The secrets are planted
when the PDFs are made, so the right answer never comes from a redaction tool, ours included. It runs by hand only:
it is in no test suite, no gate and no CI job. The milestone is
[Redaction quality: compared with professional tools](https://github.com/marctjones/excise/milestone/235).

`RedactionBenchmarkRunner` is the other redaction benchmark. It redacts words in many collected documents; this one
has few documents, each made for one question, and also redacts areas, looks at pictures and drawings, and can score
files that a person made in Acrobat.

## Run it

It needs the .NET SDK, Python 3.11 or later, LibreOffice, Chrome, Java 17 or later, and `pdftotext` (Poppler),
`mutool` and `qpdf` on the path. A run takes about three minutes.

```bash
python3 -m venv logs/redaction-quality/venv
logs/redaction-quality/venv/bin/pip install pymupdf pikepdf pypdf pdfminer.six pypdfium2 fonttools reportlab pillow numpy
scripts/download-itext.sh
dotnet build Excise.Cli -c Release
dotnet build tools/Excise.RedactAreas -c Release

P=logs/redaction-quality/venv/bin/python
$P bench/redaction-quality/make_tasks.py logs/redaction-quality/run
$P bench/redaction-quality/run_tools.py  logs/redaction-quality/run
$P bench/redaction-quality/score.py      logs/redaction-quality/run --unredact
```

`report.md` in that folder has the tables, `scores.json` every number. Without LibreOffice or Chrome their four tasks are
left out. `EXCISE_CLI` names another build of the command line, such as a released one; areas always use the
build of `tools/Excise.RedactAreas`. iText and PyMuPDF are AGPL. They run as programs of their own and are part of nothing that Excise ships.

## Tasks

`make_tasks.py` makes 66 tasks from 53 documents. A **word** task asks for a text everywhere in the file, an **area**
task for what is in a rectangle. Three groups: text on the page, pictures and drawings, and the rest of the file
(links, metadata, comments, forms, tags, attachments, scripts, earlier versions, hidden text). Most documents of the
third group hold the secret in one entry only, so that a result says which entry a tool forgets.

| Tool | What it does |
|---|---|
| `excise`, `excise-maximum` | the two profiles. Words through the command line, areas through the engine call and the safety check of the app |
| `itext` | pdfSweep with its own search. It says it cleans page content, so the third group is not what it is for |
| `pymupdf`, `pymupdf-scrub` | its own search and default settings; the second also runs its cleaning of the whole file |

## Scores

**A leak** is the secret itself. There is one record for each place where it still is, with a name from
[`tests/leak-locations.tsv`](../../tests/leak-locations.tsv). `RedactionBenchmarkRunner` and the leak tests
(`SavedPdfLeakScanner`) report the same names. `locate.py` finds the text, and works on any PDF:

```bash
$P bench/redaction-quality/locate.py some.pdf "Quigley"
```

- Page text is read by five readers: Poppler, MuPDF, PDFium, pdfminer and pypdf. MuPDF is also the engine of PyMuPDF.
  To know whether anybody sees it, the page is drawn with and without that text: `page.text` or `hidden.text`.
- `covered` means that it is only seen once a plain box over it is taken away, the classic failed redaction.
- Everything else in the file is read object by object, also what nothing uses, the bytes between the objects, and earlier versions.
- For pictures and drawings, more than 10% of the secret's ink has to show, on the page without boxes or in a stored picture.

**A clue** helps to guess it: the space between its neighbors is still exactly as wide, letters that only the secret
needed are still in a font, or a longer value, such as an address, has a hole where it was. `--unredact` lets
`excise unredact` guess the names too, from a list of 212 that has the right one in it. It decides no score.

**Damage** is what changed beside it: other words lost or covered, ink that moved or went, links, fields, comments,
bookmarks or tags that are gone, or a file that a reader can't open. Maximum moves the line and removes links and bookmarks on
purpose, so it always shows damage.

Three controls check the scoring in every run. In `control-untouched` it has to find exactly the places where the
secret was put: `PLANTED` in `make_tasks.py`, counted by hand. `control-covered` (a box on top, nothing removed) must
leak in all tasks. `control-never-there`, the same documents made without the secret, must show no leak
and no damage. It does show the exact width, as every redaction that keeps the layout does.
When one of these is not so, the report starts with it, and `score.py` ends with an error.

Not measured: the small letter shifts that Word writes, the order of letters in a font, widths left in a font's
tables, digital signatures, and real scans. A task without a finding means none of the checks above found anything, not that the file is safe.

## Acrobat Pro and Foxit

```bash
$P bench/redaction-quality/make_kit.py logs/redaction-quality/run
```

This makes `kit/`. `files` has the PDFs. Keep the run's folder: its `tasks.json` belongs to exactly these files.

**Acrobat Pro, by script.** Adobe's scripting can [apply redaction marks](https://developer.adobe.com/acrobat-pdfl-sdk/guides/jsapiref/doc),
in Acrobat Pro but not in Reader, and an action can run a script on every file of a folder. It has not been tried in Acrobat yet.

1. In Acrobat Pro, make a custom action with two steps: *Execute JavaScript*, with the text of `kit/acrobat.js`, and
   *Save*, to the new folder `outputs/acrobat` in the run's folder, under the same names.
2. Run it on `kit/files`. The JavaScript console lists each file with its number of marks.
3. If the action can also sanitize the document or remove hidden information, add that step after the script, and
   save to `outputs/acrobat-sanitize`. That is Acrobat's match for `excise-maximum` and `pymupdf-scrub`.

There is no script call for Acrobat's own search, so the script finds the words itself. That tests how Acrobat
removes, not how it searches. For the search, do the word tasks in `kit/by-hand.md` with the mouse and save them to
`outputs/acrobat-by-hand`.

**Foxit PDF Editor.** No script call for redaction was found in its documentation, so use `kit/by-hand.md` and save to `outputs/foxit`.

Then score all of them together; a missing file counts as failed:

```bash
$P bench/redaction-quality/score.py logs/redaction-quality/run --tools excise,itext,pymupdf,acrobat
```

Write the program's version and settings into `outputs/<tool>/log.json` as `{"contract-word": "Acrobat ..., no warning"}`.
A text that starts with `warned` counts as a warning.
