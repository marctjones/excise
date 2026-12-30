# Files for the test bench that opens every file type

`Excise.App.Tests/UI/OpenEveryFileTypeTests.cs` opens each file listed here the way File > Open does and checks what
shows. Run it with:

```bash
dotnet build Excise.App.Tests
dotnet test --project Excise.App.Tests --no-build --filter-class '*OpenEveryFileTypeTests'
```

It needs qpdf. For each file it checks the page count, the text, the picture on page 1, that nothing asks or
complains, and that the file itself isn't changed. A file that is not a PDF is also saved as one, which qpdf checks.
Files that Excise can't read must be refused with the right message. Each type is also opened cut short, empty and
with something else in it.

A type that File > Open offers and that has no file here fails `EveryKindOfFile_ThatOpenOffers_IsInTheList`.

## The lists

`files.tsv` is for the files in `files/`, `found.tsv` for those that are downloaded. One line a file, tabs between
the columns, `-` for nothing.

| Column | Holds |
|---|---|
| file | Its place in the folder |
| pages | How many pages show. 0 for a file that is refused |
| text | Words of page 1, page 2 and so on, with `\|` between them |
| look | Page 1. `color`, `gray`, `bilevel` or `see-through`: the sample picture, four quarters of which each has its own color. `@left,top,right,bottom` says where it is, in parts of the page. `like:` another file. `drawn`: anything at all |
| more | `password=`; `with=` files that must be beside it; `shows=` the name of the document that opens; `field=name:answer` |
| refused | Words of the message, for a file that Excise can't read |

To add a file, put it in `files/`, add its line, and say below where it comes from if `make/make.py` doesn't make it.

## Where the files come from

| Files | Source and license |
|---|---|
| `files/png/pngsuite/` | PngSuite by Willem van Schaik, from libpng 1.6.43. Free to use, copy, change and pass on; see its `README` |
| `files/bmp/bmpsuite/` | bmpsuite by Jason Summers, public domain. `expected/` holds its own pictures of how they look |
| All others in `files/` | Made for Excise by `make/make.py`, with sample text only. The font in them is Liberation Sans, SIL Open Font License 1.1 |

The made files come from other programs, never from Excise: Ghostscript, Cairo, MuPDF, Chromium, LibreOffice and qpdf for
PDF, DjVuLibre, libtiff, libjpeg-turbo, Pillow, OpenSSL for signed files, ofdrw for OFD, PDFBox for FDF and XFDF. The XPS files
with text, and the TIFFs with old-style JPEG, are written part by part in `make.py`, because no free program writes them; Ghostscript turns an XPS file's text into shapes.
The certificate of the signed files is made on the spot and its key thrown away. Running `make.py` again gives files with other
bytes, so run it only for a file you want to change: `make.py pictures`, `pdfs`, `xps`, `djvu`, `signed` or `java`
(OFD and forms).

`scripts/corpus.sh fetch file-types` downloads the files of `found.tsv` into `test-pdfs/file-types/`, which git ignores:

- XPS files that Windows' own XPS printer and Microsoft Office wrote, and signed .p7m files with an XML invoice inside, from Apache Tika
  (Apache-2.0). They stay out of the repository because Microsoft's fonts, names and certificates are in them.
- DjVu books, scans and letters from DjVuLibre (GPL).
- TIFFs with old-style JPEG, which a Kofax program wrote, and with CMYK JPEG, from Pillow (HPND).

Without them, those tests are skipped. No real OFD file is used here, because the ones there are hold personal data. `scripts/corpus.sh
fetch xps-ofd` downloads them, and more XPS files, to try by hand. `scripts/corpus.sh fetch djvu` does the same for DjVu files.

What a format can hold is tested beside its reader, in `Excise.Formats.Tests` and the PDF tests.
