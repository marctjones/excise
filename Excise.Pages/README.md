# excise-pages

Draws the pages of one PDF for another program, and gives it the text with positions, the links and the outline.
It also gives page labels when the file has them, and it can answer about a page turned by 90, 180 or 270 degrees.
It can add highlights and notes, change and remove marks, and give back the changed file.
It has no window and takes no options. It reads the file and the questions from standard input and answers on
standard output, and does nothing else: no network, no other files, and nothing in the PDF is run.

It was made for [Rackmac](https://github.com/marctjones/rackmac), which runs one for each open file in a sandbox.
**The messages are described in Rackmac's
[docs/PDF.md](https://github.com/marctjones/rackmac/blob/develop/docs/PDF.md), and that text decides.** This is
version 1 of them. Changing an answer means changing that text first.

| File | What |
|---|---|
| `Message.cs` | The form of a message |
| `PageProgram.cs` | Dispatch, the limits, the open file, the JSON answer and the errors |
| `PageOpen.cs` | `open`: the file, page sizes, labels and restrictions |
| `PageDraw.cs` | `draw` |
| `PageWords.cs` | `words` |
| `PageLinks.cs` | `links` |
| `PageOutline.cs` | `outline` |
| `PageMarks.cs` | `marks`, also of a file that takes no changes |
| `PageChange.cs` | `change`: reads and checks each change |
| `PageSave.cs` | `save` |
| `OpenedFile.cs` | The file as it was opened, and the document with the list of changes that holds |
| `Marks.cs` | The marks of a document and their names: adding, changing and removing them |
| `CountedStream.cs` | The length of a saved file, before it is sent |
| `DrawnPages.cs` | Draws, and keeps what it drew: up to 256 MB, whole pages up to 32 million pixels, larger ones in blocks |

- A program that is started by a stranger's file has to go on after a bad page. Whatever goes wrong in one answer
  is an error in that answer, with the reason on standard error.
- An answer that takes 25 seconds is given up, because Rackmac ends the program after 30. Reading one very large
  stream can't be interrupted.
- The engine doesn't enforce a file's restrictions. `open` says what they are, and the
  caller decides.

- The file stays as it was opened. A list of changes that goes on from the one before is added to the document; for
  any other the file is opened again. Either way the result has to be the same, so nothing here asks the clock or
  makes a random name.
- A file without a signature is written anew by `save`, without what was removed. A signed one gets its changes at the
  end (`PdfIncrementalUpdate`), and every byte it had stays, so its signatures still hold. What was removed or replaced
  can then still be read in it, which `old-content` says.
- When a signature forbids comments, or a signed file is too damaged to add to, it is written anew and `signatures` is
  `broken`. The answer to `change` says so before anything is saved.
- A file that opens without a password but restricts its readers takes changes like any other, and keeps its
  encryption, its restrictions and its owner's password. Only `save` with `unrestrict` leaves them out: that copy is
  written anew without encryption, so its signatures are `broken`.
- Files that ask for a password take no changes so far. `open` leaves `changes` and `unrestrict` out for them.
- `save` writes the file twice, first only to count its length, so that a large one isn't held in memory as well.
  An unsigned file of 490 MB takes about 1040 MB that way.

## Build

```bash
scripts/build-pages.py        # the package for this system, in dist/
```

Linux also needs fontconfig, FreeType and ICU from the system, as the app does. Without the system's fonts, text in
Chinese, Japanese or Korean whose font isn't in the file is not drawn. The answer to `draw`
then has the names of those fonts in `missing-fonts`, and each is written to standard error once.
