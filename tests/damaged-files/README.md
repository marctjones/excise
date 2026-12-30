# Damaged and hostile files

440 PDFs that Excise must handle at least as well as the best other tool: MuPDF, PDFium (Chrome), pdf.js
(Firefox), Poppler and pypdf.

- `damaged.tsv`: 380 files, each one of the sample files in `../file-types/files/pdf` with some damage: cut
  off, a disk sector lost, zeroed or written twice, sent as text, a few bytes changed. The file itself is not
  stored; the third column is the damage. The next columns say what the best other tool reads of page 1 and
  whether one draws it as before the damage.
- `hostile.tsv` and `hostile/`: 60 files made after published faults of other readers and libraries: things
  that hold themselves, sizes past every limit, small files that unpack or multiply to something huge.
- The last column names the files where Excise does less than another tool, and why. The test expects of
  those only that Excise ends by itself.

All of it is made by `make/make.py`, from Excise's own files. Files of others are not in here.

## Run the test

About three minutes. It does not run with the other tests.

    EXCISE_DAMAGED_FILES=1 dotnet test --project Excise.Cli.Tests --filter-class '*DamagedFileTests'

A dozen damaged and three hostile files are always tested.

## Measure the other tools again

After a new version of one of them, or for new files; about five minutes. `make/measure.py` says what it needs.

    python3 make/measure.py --pdfjs FOLDER --write
    python3 make/measure.py --excise path/to/excise.dll

The lists hold the results of 29 December 2026: MuPDF 1.28.7, PDFium by pypdfium2 5.16.1, pdf.js 6.5.438,
Poppler 24.02 and pypdf 7.4.2, on Linux.

| | Page 1 read whole, of 380 | Drawn as before the damage |
|---|---|---|
| MuPDF | 260 | 185 |
| PDFium | 237 | 169 |
| pdf.js | 211 | 186 |
| Poppler | 206 | 137 |
| pypdf | 212 | does not draw |
| Excise 3.53 | 298 | 271 |

To look at the files, `python3 make/make.py write DIR` writes them all out. Some of them hang or crash other
programs, so open them with care.
