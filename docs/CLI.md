# Command line

The `excise` command. The stable automation contract (JSON output, batch workflows, exit codes) is in [AUTOMATION_API.md](AUTOMATION_API.md).

## CLI (`excise`)
```bash
excise info              <file>           [--json] [--password P]
excise text              <file>           [--json] [--password P]
excise letters           <file>
excise render            <file>           -o out.png  [--page N] [--dpi N] [--password P] [--json]
excise commands          [id]             [--json]
excise batch             <workflow.json>  [--json] [--progress] [--output report.json]
excise draw              <file>                                 # graphics-API demo
excise redact            <input> <output> <text>  [--case-sensitive] [--whole-word]
                                          [--exact-separators] [--match-closed-compounds]
                                          [--exact-accents] [--match-word-forms] [--verbose]
excise optimize          <input> <output> [--preset lossless|high|standard|screen] [--password P] [--json]
excise fill-form         <input> <output> --field Name=Value [...] [--flatten]
excise add-field         <input> <output> --type T --name N --page P --rect "l,b,r,t" [--value v] [--option o]...
excise autodetect-fields <input> [output] [--apply]
excise audit             <file>           [--json]
excise unredact          <file>           [--mode certain|residue|both] [--dictionary w.txt] [--words-from <file|folder>]...
                                          [--guesses N] [--compare other.pdf] [--images] [--restore out.pdf [--restore-guesses]] [--json]
excise scan              <file|folder>... [--json] [--password P] [--time-limit 60]
excise clean             <input> <output> [--password P] [--json] [--ignore-permissions]
excise demo
```

excise has no OCR (#2413). `redact`, `audit` and `unredact` read the PDF's text, not the
pixels of images, and every report says that text inside images was not checked. Redact a
scanned or pictured area by drawing a box over it in the app.

See [`docs/AUTOMATION_API.md`](AUTOMATION_API.md) for the supported
automation contract, exit codes, batch workflow schema, security boundary, and
platform examples. The public automation path is CLI-first; Release builds do
not enable a background GUI automation listener.

`render` reports embedded CFF font rejection or empty-outline fallback as notes
on stderr, including with `--json`. A substituted font can have different glyph
shapes even when export succeeds. This remains a known macOS limitation for some
malformed Type1C fonts. A font with only its hint data malformed, as in pdf.js
`bug1308536.pdf`, is drawn as itself
([#1937](https://github.com/marctjones/excise/issues/1937)).


## CLI examples

```bash
# Render page 1 of a PDF at 200 DPI
excise render report.pdf -o report-p1.png --page 1 --dpi 200

# Glyph-level redact a phrase. Nothing else on the page moves; the removed text's
# width is still measurable from the file by someone with the font metrics.
excise redact report.pdf report-redacted.pdf "ACCOUNT 9876"

# Close the removed text's width too (the line reflows, keeping its alignment, and a
# box of one fixed size marks the spot); --profile maximum does this as well
excise redact report.pdf report-redacted.pdf "ACCOUNT 9876" --fixed-marker

# Same, listing every per-line "WIDTH NOT CLOSED" layout note (by default they are
# summarised in one line, after the notes about text that was not removed)
excise redact report.pdf report-redacted.pdf "ACCOUNT 9876" --fixed-marker --verbose

# Without --case-sensitive, matching uses Unicode full case folding: this removes
# "Straße", "STRASSE" and "STRAẞE" (no language-specific rules: "ı" is not "i")
excise redact report.pdf report-redacted.pdf "strasse"

# A hyphen and a space inside the term match each other by default: this removes
# "open source", "open-source", "open–source", "open—source" and "open-" / "source"
# hyphenated across a line break. A term with no hyphen or space matches exactly.
excise redact report.pdf report-redacted.pdf "open source"

# Only the spelling typed (each separator matches only itself)
excise redact report.pdf report-redacted.pdf "open source" --exact-separators

# Also the closed compound "opensource" (off by default: "pen nest" would also
# remove the middle of "pennest")
excise redact report.pdf report-redacted.pdf "open source" --match-closed-compounds

# Accents are ignored by default, in the term and in the text: this removes "café",
# "CAFÉ" and "cafe" (Latin, Greek and Cyrillic accents only; marks that are part of
# a letter in Indic scripts, Thai, Japanese and Korean always match exactly)
excise redact report.pdf report-redacted.pdf "cafe"

# Only the spelling typed: an accented letter matches only itself
excise redact report.pdf report-redacted.pdf "cafe" --exact-accents

# Also remove the term's other English forms: "Geese", "geese" and "GOOSE" go too
excise redact report.pdf report-redacted.pdf "goose" --match-word-forms

# Write a smaller copy for email: downsample images above 188 dpi to 150 dpi
excise optimize scan.pdf scan-small.pdf --preset standard

# Audit a "redacted" PDF for hidden text leftovers (text inside images is not checked)
excise audit purportedly-redacted.pdf --json

# Fill an AcroForm and flatten so the result is no longer interactive. Totals and formats that
# use Acrobat's standard functions follow; other scripts never run, and a warning names the
# totals they would have calculated
excise fill-form blank-w9.pdf w9-filled.pdf --field Name=Acme --field EIN=12-3456789 --flatten
# A checkbox or radio value is Off or one of the field's own states (often Yes);
# any other value is refused with the allowed list
excise fill-form application.pdf filled.pdf --field Agree=Yes --field Plan=/Monthly
# A dynamic XFA form is laid out, filled and laid out again (#2029). A field is named by its
# AcroForm name or by a SOM path (xfa.form.form1.Page1.Name, $form..., form1[0].Page1[0]...).
# A choice takes its display text or its save value. A value is read through the field's
# picture clauses: a date bound to date{MM/DD/YYYY} takes that form or YYYY-MM-DD, and is
# stored as the bind picture writes it (#2019). The form's calculations run again, and
# the field's own scripts for changing, clicking, leaving and checking it run once
# (#2690, #2754), within limits; a script that fails or that excise can't run, a value the form's
# check does not accept, and what the scripts tell the person are listed on stderr.
# A field excise cannot fill (read-only, a button, signature or image, a bind
# picture the engine cannot apply, a value the picture would round) is refused with its reason, and so is
# a form with an XML signature. The output says, on stderr, that the form packet was reset
# and which certification (/Perms DocMDP, UR3) was removed.
excise fill-form imm5257e.pdf filled.pdf \
  --field form1[0].Page1[0].PersonalDetails[0].Name[0].FamilyName[0]=Doe \
  --field 'xfa.form.form1.Page1.PersonalDetails.Sex.Sex=Female'

# Add a text field to an existing PDF
excise add-field invoice.pdf invoice-with-form.pdf \
  --type Text --name CustomerNote --page 1 --rect "72,200,540,260"   # the name must be new; the rectangle on the page

# Add a date field. In a PDF/A file it is added without the AFDate format
# actions (PDF/A forbids JavaScript), and the command says so
excise add-field archive.pdf archive-with-date.pdf --type Date --name Dob --page 1 --rect "72,300,200,320"

# Auto-detect form fields on a Word-exported PDF and apply them
excise autodetect-fields exported-from-word.pdf form-ready.pdf --apply

# Audit somebody else's redaction: what did each black box actually keep hidden?
excise unredact purportedly-redacted.pdf --json

# ...including the deferred image channels
excise unredact purportedly-redacted.pdf --images
```

## Hostile and damaged files (`excise scan`)

```bash
excise scan invoice.pdf
excise scan ~/Downloads --json > report.json
```

`scan` looks through files, or folders and the folders in them, and gives each PDF one result. It runs
nothing in the file and contacts nothing.

| Result | Exit | Meaning |
|---|---|---|
| nothing found | 0 | None of the signs below. **It does not mean that the file is safe** |
| damaged | 3 | Excise had to repair the file, or can't read parts of it |
| suspicious | 4 | It has something that is known from attacks and rare in ordinary files |
| not checked | 5 | It needs a password, doesn't open, or took longer than `--time-limit` seconds |

For several files the exit code is that of the worst result: suspicious, then not checked, then damaged. It is 1
when the scan itself failed, for example because a path doesn't exist.

Suspicious are:

- programs, files, addresses and network shares that open without a click, and links that start a program
- attached programs, and attachments whose names hide their type
- scripts that use functions known from attacks, hide what they do, or reach outside the document without a click
- content that is in another file, and form data that asks for one
- data that unpacks to 128 MB or more from a small part of the file, drawings that repeat each other more than a
  million times, and actions that start each other in a loop
- a program or archive before the start or after the end of the PDF

Scripts, attachments and links to files are common in ordinary files, so they are listed but don't change the result.

This is not a virus scan. It doesn't unpack pictures or look inside attachments, fonts and nested PDFs, and it doesn't run
scripts to see what they do. A new kind of attack looks like an ordinary file.

The app looks at every file it opens, after the first page is shown, and names in a banner what it blocked and what it could not. It leaves out
what needs the whole file unpacked: huge data, repeating drawings and content in other files.

### A copy without them (`excise clean`)

```bash
excise clean invoice.pdf invoice_cleaned.pdf
```

`clean` writes a copy without what `scan` finds suspicious or damaged, scans the copy, and lists what it removed and what is
left. The original doesn't change. When nothing is found, no copy is written.

The copy loses:

- every action, link target and outside content that the scan calls suspicious. A link that started a program does nothing
- all scripts, when anything in the file is suspicious. A form keeps what was filled in, but no longer calculates or checks
- all attachments, when one is a program or hides its type, or when a script opens one, saves one in a file that starts a program, or is an attack
- certificate signatures, because they would not match the copy
- damaged data that can't be read, and pages that the file counts but doesn't have

Web links, comments and other attachments stay, and a protected file gives a protected copy.

| Exit | Meaning |
|---|---|
| 0 | Nothing was found, or the scan finds nothing more in the copy. **It does not mean that the copy is safe** |
| 1 | No copy: the file doesn't open, none of its pages can be read, or its restrictions don't allow changes |
| 3 | Something damaged is still in the copy, or something couldn't be removed |
| 4 | Something suspicious is still in the copy |

`clean` has the limits of `scan`: it doesn't look into pictures, fonts, attachments and nested PDFs, and removes only what it
recognises. In the app it is the button **Save Cleaned Copy** in the banner.

## De-redaction audit (`excise unredact`)

Points the redaction engine backwards: given a PDF somebody says is redacted, it
finds the redaction **marks** (black boxes, `/Redact` annotations, emptied
regions) and reports, per mark, how much of what they cover came back.

The marks are the denominator, and that is the point. "12 findings" says nothing
about whether a document is safe; "3 of 11 marks recovered, 8 held" does.

```bash
excise unredact purportedly-redacted.pdf                # what survived, per mark
excise unredact filing.pdf --json                       # machine-readable
excise unredact filing.pdf --mode residue --dictionary names.txt
excise unredact filing.pdf --words-from other-filings/ --words-from article.html
excise unredact filing.pdf --restore reconstructed.pdf  # draw it back in place
excise unredact filing.pdf --compare second-release.pdf # what one release hides and the other still has
```

The printed report keeps what was read apart from what only fits:

- **READ FROM THE FILE**: marks with text that is still in the file, in quotation marks
- **GUESSES**: marks with nothing but words that fit, each with a question mark. The first five are
  printed, or as many as `--guesses` says. A word that more than the width speaks for has its clues below
- **CONTENT LEFT, NOT READ**: something is under the mark, such as a picture
- **NOTHING FOUND**

Exit status is scriptable, and keys on **what kind of evidence** turned up
**under a mark** — not on whether it happened to be text:

| code | meaning |
|---:|---|
| **0** | nothing survives under any redaction mark |
| **3** | text that a redaction left behind was recovered |
| **4** | the value under a mark is constrained: words from the list fit its width, or a word suggested by broken text does |
| **5** | material survives under a mark and nothing decoded it — image pixels, a vector drawing, an opaque attachment |
| **6** | *reserved* — page text held by a carrier with no mark breached (not yet emitted; see #1703) |
| 1 / 2 | the run failed: 1 I/O or unhandled error, 2 usage or a missing dependency |

`--fail-on any|text|constrained|present` picks the threshold: `any` is the
default, and `--fail-on text` restores the older, narrower behaviour of failing
only on a recovered string.

**Ordinary metadata alone gives 0** (#1704). A title, an author, a link's address or a
bookmark's internal name is still listed, but almost every file has some, and it used to
set **3**. So a name that is left only in the metadata doesn't set the code either, unless
the run can tell that it was redacted: name the words to look for with `--dictionary`, and
one that fits a mark and stands in the metadata sets **3**. So does a link under a mark.
Read the list, or `report.certain` in the JSON output, when metadata matters to you.

**White boxes.** Text under a white or nearly white box is found like text under a black one, when the
box is about as large as the text and nothing was written on it since. White backgrounds, table cells
and corrected lines aren't reported. `excise audit` uses the same rule.

**Text that looks cut.** Removing a word from a link address, a script, an internal name or an
attached data file can leave something visibly broken, such as `claim--file` or `app.rt`. The
report lists such places and, where it can, the missing word. The suggestions come from the file
itself and from the names JavaScript and Acrobat use. They are guesses: broken links and scripts
also occur in files that nobody redacted, so a break alone never sets the status. A suggested
word that also fits the width of a mark sets **4**. A long list of suggestions fits almost any
mark by chance. In the JSON output this is the channel `broken-text`.

**White boxes.** Text under a white or nearly white box is found like text under a black one, when the
box is about as large as the text and nothing was written on it since. White backgrounds, table cells
and corrected lines aren't reported. `excise audit` uses the same rule.

**Labels.** A label printed on a redaction to say why it is there, such as `(b)(6)`,
`5 U.S.C. § 552(b)(7)(C)` or `REDACTED`, is shown with its mark and isn't a finding. Other readable
text on a box still is.

**Bookmarks.** A bookmark often repeats a heading or the start of a paragraph. When it has words
where the page has a mark, and agrees with the page beside that mark, the report lists those words
as read, and the status is **3**. Other bookmarks aren't listed. The document's title is compared in
the same way, with every page that has a mark. In the JSON output this is the channel `bookmark`.

### Which words fit a gap

A redaction that keeps the layout keeps the width of the text it removed. For each mark,
`unredact` lists the words that have that width. They come from:

- **the file itself**, always: a name is often removed in one place and missed in another
- **`--words-from`**, as often as you like: other PDFs, saved articles as text or HTML, word lists,
  or a folder of them. Excise reads files only and downloads nothing
- **`--dictionary`**: your own list, one word or name on each line

Words that fit equally well are ranked: those of your own list first, then by how many of the files they
are in, names before other words,
and the report says where each was found.

Words are measured with the widths of the font in the file, with the line's letter spacing, word
spacing, horizontal scaling and the kerning seen on the page. A font in a PDF often holds only the
letters that its text uses. A word with another letter is counted as not tested, never as unfit, and
the report names the missing letters. Words can't be measured on scanned pages. Where
the removed text was in another font or size than the text beside it, such as small capitals, the
widths are wrong.

On a page that sets names in capitals ("Mr. DOE"), names are tested in capitals as well.

A short list for the subject, such as the members of a parliament, helps more than a long one: the more
words, the more fit. Lists for six languages, with common words, first names and surnames, can be made
with [`scripts/word-lists`](../scripts/word-lists/README.md), which also names their sources and licenses.

⚠️ **A word that fits isn't proof.** Many words have the same width, and the right one may not be in
any list. The words Excise collects never change the exit code. Those of `--dictionary` can, and so can
a word that broken text suggests.

A **3** doesn't prove a failed redaction. Text that the page doesn't show, such as the
description of a picture, sets it as well, also in files that nobody redacted (#1669).

⚠️ Present-only material that **no mark covers** — a leftover page thumbnail, an
attachment elsewhere in the file — stays **0**. It is reported, but it is
furniture, not a breach, and failing a pipeline over it would make the status
useless. Before #1707 that reasoning was applied to *every* present-only
finding, so an intact image under an opaque black box — the commonest
viewer-based "redaction" — was reported on screen and then graded clean with
exit 0.

The restored copy has the text that was read, on green. A mark with guesses only keeps its box and
gets an amber frame and a note that lists them. `--restore-guesses` also draws the best guess, on amber
and with a question mark.

**Two releases of one document** (`--compare`): when the same document was redacted twice, each
release can hide what the other still shows. `--compare` lists that text in both directions, with
its page. Text counts as read only when all of this is true:

- the pages are laid out alike;
- the two words before it and the two after it stand in the same place in both files;
- the file shows a mark, a label such as `(b)(6)`, or a hole in a line of text there;
- the two pages show no different text anywhere else, apart from stamps within an inch of the top
  and bottom edge, and the two files hardly any.

Anything less is a guess, printed with its reason. Two filled-in copies of one form are the usual
case: the name in the one isn't the name blacked out in the other. If the hidden text is the only
difference between two such copies, Excise can't tell and calls it read. Read text gives exit
status **3** and guesses give **4**, whichever of the two files hides the text.

A shift, a change of size, added pages and another order of pages don't matter. Pages with other
line breaks, or where a gap was closed up, are compared by the order of their words. That gives
guesses only, and needs four matching words on each side. Scans are compared by their searchable
text, also with a page that isn't a scan. They may lie a little turned and be misread in places, so
that gives guesses only as well. A long hidden passage is listed line by line, also when few words
around it match. A stamp or note that only one release has can look like one. A page where a long
passage differs and can't be placed is listed as not compared, and so are scans without searchable
text.

⚠️ **The reconstruction `--restore` writes CONTAINS the recovered text by
design.** It is watermarked, and it refuses to overwrite the input. Handle it as
you would the unredacted original.

The invisible text that makes a **scanned page** searchable has a class of its own,
`ScanText` (#1669): it is listed apart from failed redactions, shortened in the printed
report and in full with `--json`. Under a black box it counts as a failed redaction. The
exit status is **3** for both, so a clean searchable scan ends with **3** too. That is on
purpose: not every way to cover a word in the picture is found.

A word can be blacked out in the picture alone and still be in that text. So `unredact`
draws each scanned page, looks for even dark areas, and lists the words that lie under
them (channel `scan-box`, mark `picture-box`). This takes about 0.15 to 0.35 seconds a page.
It doesn't look for words covered in white or in a light color. Where most of what lies
under a page's boxes is junk that text recognition read from the boxes themselves, it lists
only longer words that stand together.

**It focuses on TEXT recovery** (#1690). A recovered string either matches or it
does not, and mutool and pdftotext can confirm it independently; nothing else
here can be graded that honestly. The image channels are therefore **deferred — still
implemented, still tested, opt-in, and not counted in the score**:

| deferred channel | flag | why |
|---|---|---|
| raster content under a mark, and orphaned or fully masked image originals | `--images` | reported present-only, never as a value — there is no exact answer to grade a recovery against |

The OCR differential (text painted into an image under a mark) never runs: excise has no
OCR (#2413). Every report lists it as not checked.

⚠️ **What a default run does not cover, stated narrowly:** a page whose redaction
box covers **pixels, with no surviving text layer beneath them**. That document
class is not in the score, and a run that skipped a deferred channel prints so
next to its own result rather than in a footnote. It is *not* "blind to scanned
documents" — a scanned page whose invisible OCR text layer survives under the box
**is** recovered: by the ordinary hidden-text channel when the box is drawn over the
picture, and by `scan-box` when it is part of the picture.
