# Changelog

All notable changes to excise are documented here. Format roughly follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/); this project uses
semantic versioning.

## [Unreleased]

## [3.59.0-rc1] - 2026-12-31

This is a prerelease of the folder work already on this branch: Excise.Objects, Excise.Rendering, Excise.Redaction and the app, and a smaller main window (#3039, #3038, #3037, #3036, #3030). It is not meant to change how Excise works, except for the library note below.

### Changed

- **Library, breaking: three exceptions have a shorter namespace.** `PdfParseException`, `PdfEncryptionNotSupportedException` and `PdfPasswordException` are in `Excise.Objects` instead of `Excise.Objects.Parsing` (#3039).

## [3.58.0] - 2026-12-31

3.37.0 to 3.57.0 were not published on their own, so this version brings their changes as well: read the sections below, first the one on redaction in 3.37.0.

### Changed

- **Library, breaking: drawing, comments, forms and attachments are packages of their own.** `Excise.Core` still reads the form fields and comments of a document. Changing them, drawing on a page and handling attachments need the package and its `using` line:

  | Was in `Excise.Core` | Is now in | Examples |
  |---|---|---|
  | `Graphics` (without `PdfFont`), `PdfRasterPageAuthoring` | `Excise.Drawing` | `page.GetGraphics()`, `PdfGraphics`, `PdfImage`, `PdfPen` |
  | `PdfAnnotationAuthoring`, `PdfAnnotationLocator`, `PdfComment`, `PdfCommentInventory`, `PdfFreeTextQuadding`, `PdfReviewState`, `PageAnnotationsSnapshot` | `Excise.Annotations` | `document.AddHighlightAnnotation(...)` |
  | `AcroFormAuthoring`, `PdfFormAutoDetector`, `SuggestedField` | `Excise.Forms` | `field.SetValue(...)`, `field.Fill(...)`, `field.DisplayText`, `document.FlattenAcroForm()` |
  | `PdfEmbeddedFile`, `PdfEmbeddedFileAuthoring`, `AttachmentRedactionResult`, `AttachmentDisposition`, and the two exceptions of attachments | `Excise.Attachments` | `document.GetEmbeddedFiles()`, `document.HasEmbeddedFiles`, `document.RemoveAllAttachments()`, `document.ScrubMetadata()` |
  | `SignatureAppearanceAuthoring` | `Excise.Signatures` | |
  | `PdfFont` | `Excise.Fonts` | |
  | `PdfOcg`, `PdfOcgConfig` | `Excise.Content.Layers` | |

  The calls in the last column that were members of `PdfDocument`, `PdfPage` or `PdfField` are extension members now and are written as before. `PdfDocument.RemoveMetadata()` is new: `ScrubMetadata()` without the attachments.
- **Library: `Excise.Rendering` no longer brings `Excise.Assembly`, `Excise.Unredact`, `Excise.HiddenContent` and `Excise.Xfa` with it** (#3029), and neither does `Excise.Avalonia`. A program that uses one of them needs its package. Breaking: `IPdfJpegCodec` moved from `Excise.Assembly` to `Excise.Objects.Filters`.

### Fixed

- **A form whose script meets a fault in Excise still opens.** Only that script stops; the rest of the form can be filled in.
- **A word that is hyphenated at the end of a line is found and redacted whole** (#1372): searching for "Anderson" also finds "Ander-" with "son" on the next line. Until now Find missed it, and redaction left it with a warning. One that goes on in another column still gives the warning.
- **Find and redaction find phrases in small capitals, and phrases over a line end, in more files.** Files that set the font size in an unusual way could hide them.
- **Marking an area over a form field changes only that field.** Until now the file asked readers to draw the whole form again, which could move or restyle the other answers. An area over a checkbox or radio button still does.
- **Redacting a part of a JPEG picture blanks that part** instead of removing the whole picture, for an area as well as for a word of a searchable scan. The rest of the picture keeps its quality and the file doesn't grow. This also works for CMYK JPEGs and, under a marked area, for pictures with a mask and pictures written into the page itself. JPEG 2000 pictures still go whole, and the report says so. A part of a picture whose colors come from a profile can be blanked now too.
- **Special letters of a removed name leave the font also when it holds all plain letters**, as fonts written by ReportLab, tFPDF and similar libraries do. Until now nothing was taken out of such a font.
- **Marking one row of a table with tight rows leaves the row below it.** An area that ended between the two rows also removed the text of the lower one, although it didn't touch its letters. This also works for turned text, for text in a drawing that pages share, and for Helvetica, Times and Courier that aren't in the file. With any other font that isn't in it, an area still takes such a row.
- **A scripted save removes marked areas also when words are waiting to be redacted** (#3023). It removed only the words and recorded the areas as redacted. A second scripted save could also bring back words that the first had removed. The app's own Save never did either.
- **DjVu pages drawn with many colored shapes look right** (#2766). Where such shapes touch, light lines showed, and text on a colored ground was hard to read.
- **DjVu files with long recognized text or many colored shapes open** (#2766), instead of now and then being called damaged.
- **DjVu files that are a single picture open** (#2766), as do single pages taken from a book that is spread over several files, when the shared file is beside them.
- **A DjVu page whose recognized text, links or bookmarks are damaged still shows** (#2766), without them, instead of an empty page or an error.
- **On a Mac, the Chinese, Japanese and Korean font in the download opens every face** (#3066). Until now only the Japanese face loaded, so a computer without its own font for those languages could not use the Simplified Chinese, Traditional Chinese or Korean faces.
- **Checking one of several boxes that a form binds to one value unchecks the others on screen** (#2285). In the single-page view the first box could stay ticked after another was chosen, although the file held only the new choice.

### Tests

- **`bench/redaction-quality` compares redaction with iText pdfSweep and PyMuPDF**, and with Acrobat Pro or Foxit files made by hand: 105 tasks on made and real documents, scored for leaks, clues and damage. It names every place where text is left. It runs by hand only.
- **`scripts/corpus.sh fetch djvu` downloads 233 real DjVu files** (#2766). About 1,100 pages of them were compared with DjVuLibre.

## [3.57.0] - 2026-12-31

### Added

- **Review Hidden Content lists pictures that are drawn fully transparent**, with their size, and Save Cleaned Copy removes them.
- **Review Hidden Content shows the hidden words of a scan**, page by page, so they can be compared with the picture. Words where the picture shows no text are listed apart. They can be marked for redaction or left out of a cleaned copy. Checking a scan takes longer, because each scanned page is drawn. Wrong words over real print are not found, and text that lies far beside its print can be listed too.
- **Chinese, Japanese and Korean text shows on a computer without a font for it.** The Windows, Linux, macOS and Android downloads now hold Noto Sans CJK, for OFD files and for PDFs that name such a font without including it, on screen and on paper. A font on the computer still comes first. Every style is drawn in this one sans-serif face. The downloads grow by 11 to 16 MB. The NuGet libraries come without this font.
- **Excise includes fonts for Symbol and ZapfDingbats** on every system: Foxit's, from PDFium. Greek letters, mathematical signs, check marks and other symbols in these two standard fonts now have the right shapes and widths on Linux and Windows, where another symbol font stood in for a missing one. The computer's own Symbol and Zapf Dingbats still come first.

### Changed

- **Excise decodes every JPEG itself** (#3017): in PDFs, picture files, stamps, TIFF and DjVu files. Until now SkiaSharp decoded most of them. Pictures look the same. Pages with large photos draw a little faster on Windows. On a Mac they take about 16% longer, and a large progressive photo about 80 ms longer.
- **`excise unredact` no longer counts ordinary text as recovered** (#2975). The searchable text of a scan and ordinary metadata stay listed, and the line with the counts names them apart. In the JSON, `recovered` and `fullyRecoverable` leave them out too.
- **`excise unredact` ends with code 0 for an ordinary searchable scan** (#1669), instead of 3. It is still 3 when words lie under a dark box in the picture, or when the picture of a page couldn't be checked. Words covered in white or a light color in the picture are missed, and the report says so.
- **`excise unredact` finds more pictures hidden by their soft mask**: also masks with a few nearly invisible dots, and masks that do not have 8 bits.
- **The Redactions pane draws the edges of white boxes on the page** (#3010), because such a box can't be seen there, and calls them white boxes in its list.
- **`excise unredact --compare` names more pages it couldn't compare** (#2978): also a page with other line breaks where the other release has a long passage more at the top or bottom.

### Fixed

- **A progressive JPEG that is cut short shows the part that is there** (#3017). Its place on the page stayed empty.
- **A damaged DjVu page with a picture more than 65,500 pixels long is refused with a clear message** (#2766), instead of an internal error. Found by 15 minutes of fuzzing.
- **OFD: pictures in documents that Foxit's programs wrote show again.** They were cut away.
- **OFD: letters in fonts that hold only the characters of the document are the right ones.** Some were missing, wrong or drawn with another font.
- **OFD: text that stands outside its box is cut off,** as the standard says.
- **OFD: a document with ZIP records for very large files opens,** instead of being called damaged.
- **OFD: seals of some tax offices and of Founder's programs show again,** instead of a note that the seal can't be shown.
- **OFD: a document whose file names are in the Chinese encoding of Windows opens.**
- **Letters whose parts overlap keep their openings.** Some Chinese characters in fonts cut from variable fonts were partly filled in, in PDFs too.
- **An OpenType font in a PDF that numbers its characters itself shows the right letters** (ISO 32000-2, 9.7.4.2). Some programs embed fonts this way.

### Tests

- **`scripts/corpus.sh fetch xps-ofd` downloads real XPS and OFD files,** among them policy documents of the Chinese government, and the fuzzer has targets for both formats (#3020). Every page was compared with another reader where there is one.
- **The benchmark of real failed redactions saves its verdicts** (#1602), with counts for each technique, so that two versions can be compared. A test with a made-up answer checks that nothing it prints or saves holds recovered text.
- **The fuzzer starts again and has a target for DjVu files** (#2766). Since the libraries were split it stopped before the first file.

## [3.56.0] - 2026-12-31

### Changed

- **Library: `Excise.Content` holds page content, text, search and copying**, which were part of Excise.Core. `Excise.Core` brings it with it.
- **Library, breaking: a namespace now starts with the name of its library.** The types that left Excise.Core in 3.54.0 and later no longer keep their old `Excise.Core` namespaces, and Excise.Core no longer forwards them. A program that uses them has to change its `using` lines and be compiled again:

  | In `Excise.Core` | Is now | Except |
  |---|---|---|
  | `Authoring` | `Excise.Authoring` | `PageSize`, `PageMargins` and `PdfAConformance` are in `Excise.Core.Document` |
  | `Automation` | `Excise.Commands` | |
  | `ColorSpaces` | `Excise.Objects.ColorSpaces` | |
  | `Content` | `Excise.Content` | `PdfFormAutoDetector` and `SuggestedField` are in `Excise.Core.Forms` |
  | `Document` | `Excise.Core.Document`, as before | `PdfMarkedContentReference` and `PdfStructElement` are in `Excise.Content`, `PdfDictionaryResolveExtensions` is in `Excise.Objects.Primitives` |
  | `Editing` | `Excise.Authoring.Editing` | |
  | `Encryption` | `Excise.Objects.Encryption` | |
  | `Graphics` | `Excise.Core.Graphics`, as before | `ContentTransform` and `PdfColor` are in `Excise.Content`, `Letter` is in `Excise.Content.Text` |
  | `IO` | `Excise.Objects.IO` | |
  | `Operations` | `Excise.Assembly` | |
  | `Parsing` | `Excise.Objects.Parsing` | |
  | `Primitives` | `Excise.Objects.Primitives` | |
  | `Redaction` | `Excise.Redaction` | `HyphenatedTermCandidate` and `WordWrapTermCandidate` are in `Excise.Content.Text.Search`; `CarrierTextRecovery`, `HiddenTextDetector` and `HiddenTextRecord` are in `Excise.HiddenContent` |
  | `Redaction.Recovery` | `Excise.Unredact` | |
  | `Signatures` | `Excise.Signatures` | |
  | `Text` | `Excise.Content.Text` | |
  | `Validation` | `Excise.Validation` | |
  | `Writing` | `Excise.Core.Writing`, as before | `PdfDocumentOptimizer`, its options and results, and `IPdfJpegCodec` are in `Excise.Assembly` |
  | `Xfa` | `Excise.Xfa` | |

### Fixed

- **`excise scan` recognizes more scripts that hide what they do**: scripts that turn a text they unpacked into a new script, that run what they joined from many scraps, or that put a comment inside a call. A cleaned copy also loses its attachments when a script saves one and the file starts a program.

## [3.55.0] - 2026-12-31

### Changed

- **Library, breaking: XFA forms are in the new package `Excise.Xfa`.** A program that fills in XFA forms needs a reference to it and calls `XfaForms.Enable()` once when it starts. Without that, `Excise.Core` shows the fields of such a form and throws when one is set. The app and the command line work as before.
- **Library: `Excise.Objects` and `Excise.Fonts` hold the lower part of Excise.Core**: the parser, filters, encryption and color spaces, and the fonts. `Excise.Core` brings both with it, so programs need no change.
- **Library: `ContentStreamParser` and `TextExtractor` take a page through the new interface `IPdfPageContent`**, which `PdfPage` implements. Code that calls them stays the same but has to be compiled again.

## [3.54.0] - 2026-12-31

### Changed

- **Library, breaking: Excise.Core is split by purpose.** Ten new packages hold what was in it: `Excise.Redaction`, `Excise.HiddenContent`, `Excise.Unredact`, `Excise.Safety`, `Excise.Signatures`, `Excise.Interchange` (FDF, XFDF and invoices), `Excise.Validation`, `Excise.Authoring` (making PDFs, Bates numbers), `Excise.Assembly` (merging, splitting, Reduce File Size) and `Excise.Commands`. The types keep their names and namespaces. A program that uses them needs a reference to the new package and has to be compiled again. The app and the command line work as before.
- **Library: color spaces and dictionary readers take any source of objects.** `PdfColorSpace.Parse` and the `Resolve...` methods for dictionaries take the new interface `IPdfObjectSource`, which `PdfDocument` implements. Code that calls them stays the same but has to be compiled again.

### Fixed

- **More pages look right, where another PDF tool did better than Excise.** Each case was checked against the PDF specification:
  - Transfer functions change the colors of pictures, text and lines. Some old printing files came out black without them.
  - The rows of a list box and the caption of a button are drawn when the file leaves that to the reader, as LibreOffice 6 does for lists.
  - Very thin lines are one full pixel wide when the file asks for stroke adjustment, slanted lines and curves included.
  - The rest of a damaged black and white scan stays empty instead of turning into a black block.
  - A shape whose numbers are garbled by damage is left out instead of covering the page.
  - Chinese letters of a font that isn't in the file are drawn when the font's name is Chinese, also when the text is mostly Latin.
  - A picture stored inside another object is drawn, and a saved copy stores it correctly.
  - A stencil picture whose `/Decode` entry holds only one of its two numbers is no longer inverted.
  - Dots drawn as lines of no length appear when the line is dashed, and no longer as squares when its ends are square.
  - Pictures with a color profile are no longer darker by one step of 255.
  - A page that states an impossible size is shown as a Letter page.
- **Redacting a small file that unpacks to millions of drawing commands no longer uses up all memory.** The report says that the page couldn't be checked.

## [3.53.0] - 2026-12-31

### Added

- **`excise scan` looks for hostile and damaged PDFs**, in single files or whole folders. It reports programs, addresses and files that open by themselves, attached programs, scripts that use known attacks, data that unpacks to a huge size and more, each with a plain sentence, and what is damaged. The exit code tells the result, and `--json` lists everything. It is not a virus scan, and a file with nothing found can still be harmful. See `docs/CLI.md`.
- **The app blocks harmful content and says so.** The file opens and can be read. A banner over the page names what Excise blocked, such as a program that would start by itself, and apart from that what it can't block, such as an attached program. Details lists everything that was found. The check runs after the first page is shown. Scripts in forms and ordinary links don't set it off.
- **Harmful and damaged files can be cleaned.** `excise clean` and the button Save Cleaned Copy in the app's banner write a copy without what the scan finds, scan it again and list what was removed and what is left. The original doesn't change. In a file with signs of an attack all scripts go, so its forms no longer calculate, and certificate signatures are left out. Only what Excise recognises is removed, so the copy can still be harmful.
- **`excise-pages` marks up restricted PDFs.** A file that opens without a password but restricts its readers takes highlights and notes, and keeps its encryption, its restrictions and its owner's password. When it is signed, they are added to its end and the signatures stay valid, as in other signed files. `open` also says when comments, form filling and page changes are restricted.
- **`excise-pages` saves a copy without restrictions**, as Document > Remove Restrictions does in the app. `open` says when it can.

### Fixed

- **A redaction says what it couldn't check.** When a damaged file holds data that Excise can't read, such as a comment, a tag, a script or another program's data, the report now names each place, with its page where it has one. `excise unredact` and the Hidden Content panel also say when they couldn't read something. Healthy files get no new messages.
- **Excise opens and shows many more damaged files.** It now finds the pages of files whose table of contents points to the wrong places, whose first or last part is lost, or that have damaged bytes in the middle. A page with damaged content shows what comes before the damage. Find also says when it could not read a page to its end. Redaction is as strict as before: it reports content that it can't read.
- **More pages of real files look right.** Each of these was found by comparing damaged and unusual PDFs with other PDF tools:
  - Colors that a table of 24-bit or 32-bit numbers defines are no longer black. Some journal articles have tables like this.
  - Text no longer closes up when a line has a code that its font has no letter for.
  - Chinese, Japanese and Korean text whose embedded font is damaged is drawn with the right letters instead of empty boxes, when the system has a font for them.
  - An image with damaged data shows the rows before the damage.
  - Pictures with a mask that isn't marked as one are drawn, instead of their outside.
  - Small capitals and old-style figures of older Adobe fonts, and the signs Ω, Δ and µ of the Symbol font, are drawn.
  - Fax scans that start each row on a new byte and mark its end are no longer garbled.
  - Some scans in the JBIG2 format that came out blank are drawn (#656).
- **Excise opens files that lost the line ends between their parts,** and shows what is left of page content whose hex or base-85 digits are damaged. A damaged compressed object no longer takes the place of a readable one, which could leave a page empty. A document catalog written in the file's trailer is read, with everything in it.
- **Excise opens protected files that lack a file identifier or a key length,** as other PDF tools do, and reads names with a lone number sign.
- **Files built to hang a reader no longer do.** Drawings that repeat each other, very long pages and filters, and numbers beyond any limit now end quickly, in the app and on the command line.
- **`excise text` keeps the pages it can read** when another page can't be read. It names that page as an error and exits with 1.
- **Text whose embedded font is damaged is drawn with a similar font** and the right letters. Before, it could show wrong letters or none.
- **Saving a protected PDF keeps its owner's password.** When you opened the file with the password to open it, or without one, the password to change permissions stopped working in the saved copy. It now stays, in the app, on the command line and for programs that use the library. Files with 128-bit RC4 encryption become AES-128 for this, and AES-256 when both passwords are known or the same. Files with 40-bit RC4 keep it when they open without a password; when they ask for one, they get AES-256 and still lose the owner's password. Merging files works as before (#2967).
- **Find sees what you just wrote.** New and changed notes, replies, text boxes, text typed onto a page, values typed in a form and Bates numbers are found right away, and text that was typed over no longer is. Before, some of them were found only after another edit or a save. Results that are open follow the edit, and the page you are reading stays in place.
- **Thumbnails show edits at once**, also a typed form value and a new note. Only the changed pages are drawn again, so the strip no longer goes blank after an edit to a comment.
- **Library: a page's text follows form fields and annotations.** `PdfPage.Text`, `Letters` and everything that reads them see a field's new value, and a field, text box or stamp that was added or removed, in the open document. Before, a page that had been read once kept its old text.

## [3.52.0] - 2026-12-31

### Added

- **`excise unredact` suggests words from text that looks cut.** When someone removed a word from a link address, a script, an internal name or an attached data file and left the rest, the report shows the place and, where it can, the missing word. The suggestions come from the file itself and from the names JavaScript and Acrobat use. Each is a guess. The exit status changes, to 4, only when a suggested word also fits a black box.
- **`excise unredact` finds its own words to test.** It tries the words and names of the redacted file itself against each gap, and with `--words-from` those of other PDFs, saved articles (text or HTML) and word lists, or a folder of them. Names that are in several files come first, and the report says where each was found. A word that fits is still a guess, and the report says so. Nothing is downloaded, and `--dictionary` works as before; its words come first among those that fit alike.
- **A script makes word lists for six languages** to use with `--words-from`: English, French, German, Spanish, Italian and Brazilian Portuguese, with common words, first names and surnames. Their sources are CC0 or CC BY 3.0. Excise doesn't contain the lists. See `scripts/word-lists/README.md`.
- **Review Redactions shows its results on the page.** Text that was read from the file can appear in its box, on solid green (blue on a green page). A box with guesses stays black and gets a tag such as "3 words fit", which opens the words and what speaks for each. A word can be tried in the box, where it is slanted and has a question mark. Both are off until you tick them, and nothing is saved.
- **`excise unredact --compare` compares two releases of the same document.** When they were redacted differently, it lists the text that one hides and the other still has, in both directions. So you can check a new release against an earlier one before it goes out. Text that may not be what was removed is listed apart as a guess, with the reason. Pages with other line breaks, and scans with searchable text, give guesses only. Pages that can't be compared, such as scans without searchable text or pages with a long passage that can't be placed, are listed.
- **Apply Redactions can hide the width of removed words.** Each gets a box of the same size, and the rest of its line moves. The choice is kept for the next time; the default still moves nothing on the page.
- **`excise unredact` and Review Redactions find words blacked out in a scan that its searchable text still holds.** When a word is covered only in the scanned picture, the text recognised before is still in the file, and anyone can copy it. Each such box is now listed with the words under it. Junk that text recognition reads from the black box itself is left out. A scan takes longer to check, about 0.15 to 0.35 seconds a page, because its pages are drawn. Words covered in white are not looked for.
- **`excise unredact` reads redacted words from bookmarks and the document's title.** A bookmark or title that repeats a heading or paragraph can still have the words that are blacked out on the page. The report lists them with their boxes (#3009).

### Changed

- **`excise unredact` measures words in the file's own font.** Before, it could only test words in the standard PDF fonts and fonts made to match them. It now uses the widths in the file, with the line's letter spacing, word spacing and scaling and the kerning seen on the page. When the font no longer has a letter, the report says which words it couldn't test.
- **Gaps are measured more exactly on justified lines**, and when a redaction tool moved the rest of the line under its box. The gap list of `--mode residue` also allows for the spaces beside a word that went with it.
- **`excise unredact` prints what it read and what it guesses in separate parts.** Text from the file is in quotation marks, a guess has a question mark, and `--guesses` says how many to print. In the JSON, each mark has its `guesses` with the clues for each word.
- **A copy written with `--restore` no longer shows guesses as text.** The box stays, with an amber frame and a note that lists them. `--restore-guesses` draws the best one, with a question mark.
- **A single word that fits a gap is no longer called recovered.** The report says that only this word of the list fits, and the count of recovered texts leaves it out. The exit code is unchanged.
- **Restrictions need a password of their own.** In Document > Security, a copy that restricts printing, copying or anything else now needs a password to change permissions, and it must differ from the password to open. Without one, anyone who could open the copy could also lift its restrictions. A file that is already set up that way still opens and saves as before. `excise encrypt --permissions` asks for the same, and takes names now, such as `--permissions print,copy`, beside the number.
- **The Document metadata choice under Redaction in Preferences is gone**, because it never had an effect: a redacted copy never keeps its metadata. For the same reason `excise redact --carrier-policy` refuses `report-only` where the content is removed anyway, as with `info=report-only`.
- **The command line refuses input that it used to skip or misread:**
  - `excise split --boundaries` names an entry that is not a page of the document. `1,5x,10` used to lose the `5x`.
  - `excise add-field --type Checkbox --value` takes `Yes` or `Off`. Anything else, such as `true`, used to add an empty box. `--option` is only for `--type Choice`, and `--value` is not for `--type Signature`.
  - `excise redact --box-color` can't be combined with `--close-width` or `--quantize-gap`, which draw no box.
  - `excise batch` refuses a workflow with a setting that it doesn't know or that the step doesn't use, before the first step runs.
- For programs that use the library:
  - `PdfDocument.AddTextAnnotation` no longer has `withPopup`: pass `popupRect` to give the note a pop-up.
  - `PdfPage.GetTextWithPositions(onlyAsShown: true)` is now `GetShownTextWithPositions()`.
  - `HiddenTextDetector.ScanPage` and `PdfFormAutoDetector.ScanPage` no longer take a page number; they use the page's own.
  - `PdfPageRect` needs `unitsPerPoint` for the viewer spaces and refuses it for the spaces in points. `WithSpace` is now `Relabel`, because it converts nothing.
  - Only `PdfOptimizationOptions.ForPreset` sets `Preset`, and `TargetImageDpi` below 1 or `JpegQuality` outside 1 to 100 throws.
  - `AddTextField` and `PdfDocumentBuilder.TextField` throw for `comb` without `maxLength` or together with `multiline`, and for `maxLength` below 1. They used to ignore `comb`.
  - `PdfDocumentBuilder.Table` and `FillableTable` throw when `columnWeights` doesn't have one width for each column. A missing one used to hide its column in `Table`.
  - `PdfDocumentSplitter` throws for a boundary that is not a page of the document.
  - The readers of `PdfDictionary` and `PdfArray` that take only a value written in place now say so in their name (#3018): `GetDirectNumber`, `GetDirectInt`, `GetDirectString`, `GetDirectName`, and in `PdfDictionary` also `GetDirectStringOrNull`, `TryGetDirectString`, `GetDirectNameOrNull` and `GetDirectBool`. Before, they had the same names without `Direct`. A PDF may store any value as an object of its own, and to these readers it looks missing.
  - `ResolveNumber`, `ResolveInt`, `ResolveString`, `ResolveName` and `ResolveBool` are new and find such values too (#3018). Use them for a dictionary from a file: `dictionary.ResolveInt(document, "Rotate", 0)`. For an array from a file, use `document.Resolve(array[index])`.
  - `PdfDictionary.GetArray`, `TryGetArray` and `GetDictionary` are now `GetDirectArray`, `TryGetDirectArray` and `GetDirectDictionary` (#3018), for the same reason. `ResolveArray` and `ResolveDictionary` find values stored separately.

### Fixed

- **A label on a redaction no longer counts as text left behind.** `excise unredact` and `excise audit` took exemption codes such as "(b)(6)", sections of a law and words such as "REDACTED" for a failed redaction. They are now shown with their box, and a proper redaction with a label passes (#3011).
- **`excise unredact` counts every box of a passage over several lines** (#2982), and lists the passage once. Before, only its first box counted as read, and the others said that nothing was found.
- **The bits that a gap gives away were counted the wrong way round** in `excise unredact`: a gap that fits every word scored highest. `bitsLeaked` is now how far the gap narrows the list. The number of words that fit is no longer cut off at 50.
- **Form steps in `excise batch` use the step's `password`,** so they can fill in and extend a file that needs one to open. The copy stays encrypted.
- **Preferences, the command line's help and the documents say what the default box shows**: within a line it is about as wide as the removed text. Before, they said its width was no measure.
- **Fonts after a redaction look as if the removed letters had never been in them**: the lists of widths and characters are written again in one plain form, and a font whose letters were numbered in the order of the text gets them numbered by the alphabet. The page looks and copies as before.

## [3.51.0] - 2026-12-31

### Added

- **The page program for Rackmac adds highlights and notes** (#2968). It lists the marks of a page, changes and removes them, and gives back the changed file. In a signed file they are added at the end, so the signatures stay valid; where a signature forbids comments, the program says before saving that it will break. Files with a password stay read-only there. Nothing about the person or the computer goes into the file except what Rackmac sends.
- **After a redaction, Excise looks through the whole saved file once more** (#2970) for the redacted words. The checks before this one know a list of places, such as bookmarks and comments; this one reads every text, name and text stream in the file, and the report says where a word still is, with the page and the object number. It only reports and removes nothing. It skips PDF's own words, fonts, color profiles, certificates and dates, so false alarms are rare: 2 in 744 test redactions. Finding nothing is no proof, because text in pictures or in unusual encodings can't be read this way. `excise redact` prints the same note, and its exit code stays as it was.

### Changed

- **Find shows exactly what redaction removes** (#2969). Both now search a page the same way. Find marks the letters it found, not the whole words around them. It no longer joins a phrase over two table cells, or from the foot of one column to the head of the next.
- **Find, redaction, copying and word lists agree on where a word ends** (#2969) when a page has no space there. The gap is measured against the size of the letters. Before, words set close together in a small font came out as one, so a search for whole words or by regular expression could miss them.
- **Numbers, names, texts and yes/no values that a PDF keeps as objects of their own are read everywhere** (#2971). PDF allows that for any value, though few programs write such files. Excise took many of them for missing, so a picture, a comment or a form field could look different or stay out. In a test that stored one kind of entry at a time separately, 34 of 492 kinds were read wrongly before and none after. Of 1,122 sample PDFs, two now use the color calibration they ask for and one shows its hatching; the others look and read as before.
- **Redaction removes a whole value where the rest of it would show the word.** Cutting "your" out of `irs.gov/your-account` left `irs.gov/-account`, which is easy to complete. The redaction report now lists each of these by its place:
  - **Link addresses** go whole, so such a link stays on the page but no longer opens anything. To cut only the word as before, choose it under Link URLs in Preferences, or use `--carrier-policy uri=strip`. If Preferences still had the old default, Excise changes it once to the new one.
  - **Names inside the file**, of form fields, their buttons' values, comments and places that links jump to, are replaced by neutral ones or removed. Links inside the document and buttons that reset or hide fields still work.
  - **Names in the document structure** that a file's author made up, such as a tag called `ClientTable`, get neutral names too, with their IDs, classes and custom properties. Each tag still leads to its standard type, so the structure stays readable to assistive technology. Standard tags such as `Table` stay.
  - **Kept attachments**: in JSON, XML, HTML and CSV files the whole entry goes when the word is in a key, a tag, an attribute, a code or an address. The file stays valid. In sentences only the word goes.
  - **Scripts** that a program using the library keeps go whole.
  - For programs that use the library, `CarrierScrubPolicy.Default` now sets `RemoveWhole` for link addresses, internal names and scripts. `CarrierScrubPolicy.Uniform(CarrierScrubMode.Strip)` gives the old behavior, except for field names. `CarrierScrubResult.RemovedWhole` lists the places.
  - Sentences, such as bookmark titles, image descriptions, tooltips and comments, still lose only the word.
- **Redacting a word on a scanned page goes by the picture as well as by the searchable text.** When the two don't match well, the report asks you to look at that page.
- **PNG, BMP and GIF pictures are read by Excise's own code** (#2974) instead of Skia's, and look the same.
- **Pictures copied to the clipboard are ready faster** (#2974), because Excise writes PNG files itself.

### Fixed

- **Text under a white box is found.** `excise unredact` and `excise audit` took every white box for a background. A white box of about the text's size, with nothing written on it since, now counts like a black one (#3010).
- **Area redaction also removes drawings**: lines, shapes, letters drawn as shapes, and shadings. What reaches beyond the area is cut at its edge, and backgrounds and frames around it stay. Redacting a word does the same with letters drawn as shapes in its place. The report counts them, and names patterns and masks that can't be cut.
- **The Maximum profile marks a selected word like one found by search**: with a box of a fixed size, one on each line of a longer selection. An area you draw keeps its own box.
- **A script of a dynamic XFA form that fails leaves nothing behind** (#2973). Colors, borders and messages it had set, which Excise keeps for scripts but doesn't show, could still be read by the form's next script.
- **A highlight on a turned page stays on its line** (#2968). On text that runs up or down in the page's own space, as in many landscape scans, its rounded ends were a fifth as long as the line and covered the lines beside it. Highlights, underlines and strikeouts on a turned page whose text can't be read now follow the page as it shows.
- **Notes stay upright when Rackmac turns a page.** The page program turned their signs with the page.

## [3.50.0] - 2026-12-31

### Added

- **Excise speaks French, German, Spanish, Italian and Brazilian Portuguese** (#2946 to #2952). It follows the computer's language, and Language in Preferences > General picks another, from the next start on. On Android it is in Settings. Dates and numbers follow the language too. A computer set to Portugal's Portuguese shows the Brazilian texts. The user guide, what Excise writes into a PDF, and the command line stay in English. No native speaker has checked the translations yet.
- **Review Redactions** (#2962), in Tools > Audit, goes through every black box and redaction mark in a document and shows the text that can still be read there. Previous and Next go from place to place and mark it on the page. Guesses, such as how many characters fit a gap, are shown apart. Text that is hidden without a box is listed below. The check runs only when you ask for it, and you can stop it. Finding nothing does not prove that a redaction is safe, and the pane says so.
- **Pictures in the JPEG XR format show in XPS documents** (#2929). A note took their place before. Kinds that XPS documents hardly ever hold still leave the note.
- **Excise says when an XPS document is digitally signed** (#2930), and that it didn't check the signature. Before, such a file opened without a word about it.
- **Two more kinds of TIFF scans open** (#2965): those with CMYK JPEG inside, as print shops use, and those with old-style JPEG, which older scanning programs wrote. An old-style file that is too damaged to read is still refused with a message.

### Fixed

- **Some text whose font isn't in the PDF showed the wrong letters.** The file names such letters by number, and Excise took the number for a place in the font it used instead.
- **ZapfDingbats symbols, such as check marks and arrows, show on Linux computers that have the font under its free name (D050000L).** They were missing or came from another font.
- **Text in older PostScript fonts (Type 1) is no longer too light on Linux.**
- **The text in a form field sits at the same height on every computer.** It moved a little with the fonts that were installed.
- **A PDF that was cut off while its last changes were being saved opens with those changes, as far as they are in the file.** For some newer files Excise showed the version before.
- **Choice lists in forms store the answer the form expects** (#2966). Some lists show words but store a code, such as "Canada" for CA. Excise stored the words, so a program that reads the form got an answer it doesn't know. The page still shows the words. `excise fill-form` takes either.
- **A damaged BMP picture no longer closes Excise.** A file whose header points far beyond its end stopped the whole program when it was opened, inserted, or shown in an XPS or OFD document or a form. It gets the usual message now, or is left out of the page.

## [3.49.0] - 2026-12-31

### Added

- **More scripts in dynamic XFA forms run** (#2920, #2633, #2924).
  - Buttons run their scripts too, for example to clear a section (#2920). When the script asks something, such as "Remove this row?", Excise shows the question with its buttons, and one Undo takes back all that the button did. A button that sends the form does nothing here and says so when you point at it. One that opens a web page or prints is stopped, and the notice says what it wanted to do.
  - Scripts add and remove rows (#2920), so a form's own "Add row" and "Delete" buttons work. The rows are saved in the form's data, and one Undo takes them back. Rows that the form's data has no place for can't be added, and neither can rows that a script adds by itself when the form opens.
  - A script can start another field's or button's script, remember a result while the form is open, and write to the form's data (#2633). An insurance form and two Indian company forms do this. One Undo still takes everything back, and scripts that start each other without end are stopped.
  - Scripts fill choice lists, set captions, and check dates with Acrobat's own date functions (#2924). In an Indian company form, for example, choosing a state now lists its registrars.
  - Not every script runs yet. Excise names a script that did not run after an entry.
- **OFD documents open like PDFs** (#2760), from File > Open, a drop on the window or the command line, and Insert Pages and Combine Files take them too. OFD is China's own page format, in which its tax invoices and official papers come. Text can be searched and copied, and links and bookmarks work. The original is never changed, and Save as PDF writes a new file.
  - Electronic seals are shown where they are. A notice says when a file holds signatures or seals, and that Excise can't check them.
  - Chinese text whose font isn't in the file needs a Chinese font on the computer.
- **Print as image** in Preferences, under Printing, sends whole pages to the printer as pictures (#2374), for a printer that prints letters or lines wrong. On the Mac and Linux; Windows always prints pictures.
- **Comments and form data go in and out on Android too** (#2933), as FDF and XFDF files, under Comments and Form Data in More.
- **`excise unredact` looks at the spacing on redacted lines** (#1689). It lists lines on which the remaining letters have small shifts of their own, which some programs work out from the whole line, the removed text included. It also lists a gap that is made of several numbers, one for each piece of text a redaction took out. A gap like that under a mark sets exit code 5; the shifts set none. In 892 test PDFs it lists shifts in 13 and such gaps in none.

### Changed

- **Links and bookmarks go to the place on the page that they name** (#2781), not only to the top of that page, also when it is the page you are on. A link that runs over two lines is only where its words are.
- **Long XFA forms no longer hold the window after each entry** (#2925). Excise wrote all pages of the form while the window waited, up to 0.7 seconds for a form of 82 pages. It now writes them beside the window and only puts them in place, which takes about 0.03 seconds.
- **Long DjVu books show their first page at once** (#2922). A dictionary of 1,702 pages opens in about 1 second; it took 16. The other pages are prepared in the background, and one you go to comes first. The status bar shows how far it is. Search looks through the whole book, and saving, printing, sharing and signing wait until every page is ready, while the window keeps working. Closing the book stops the work. It also takes about a third less memory for that dictionary.
- **A DjVu book with a damaged page opens without that page** (#2922). Before, it didn't open at all. Excise says which pages are empty, and asks before it saves the book without them.
- **Copying documents with many tables is faster** (#2921). Most of the time that reading tables without tags took in 3.48.0 is won back, and what is pasted is the same.
- **The Maximum profile gives the letters that remain in a redacted line even distances** (#1689). The kerning in that line is lost. The other settings keep every distance as it was. For programs that use `Excise.Core`, the option is `RedactionOptions.EvenOutLetterShifts`.
- **Detailed map pages get ready for printing in about 40% less time** (#2941). A map page that took 12 seconds takes 7, and needs a third less memory. Only the parts that have to go in as pictures are drawn as pictures, and large CMYK areas are drawn on all processors, on screen too.
- **Opening a PDF with a very large attachment holds the window about half as long** (#2932). With a 200 MB attachment the longest wait was about 0.4 seconds, and is now about 0.2.
- **The window stays usable while a document is saved** (#2890), which shows on a slow or network drive and with large files. Scrolling works meanwhile; editing and closing wait for the save.
- **The window stays usable during a large import of comments or form data, and while Auto-detect Form Fields reads the pages** (#2896).

### Fixed

- **A letter that is a drawing goes completely** (#2944). In a Type 3 font each letter is a small drawing, which can show a picture or text of its own. When a redaction took such a letter out, Excise left the font as it was and said so, and the font's character table could still spell the word. Now the letter goes with its entry in that table, and with the pictures and letters of other fonts that only it drew.
- **Redaction cleans more kinds of embedded fonts** (#2167). A font keeps the shape and name of each letter it was made with, so Excise takes out the letters that only the redacted text used. It now also does that in compact (CFF) fonts that store their codes as ranges, that build accented letters from two others, that carry an old hint, or that are made of several fonts, as Asian ones are. In 892 test PDFs that leaves about 35 of 1,620 fonts, and the report still names a font that Excise can't clean.
- **`excise unredact` has fewer false alarms** (#1669). It no longer counts what programs write into files that nobody redacted: soft hyphens and joiners between letters, the file name and author of a placed picture, Acrobat's marks in an empty signature, the settings file that Distiller attaches, the settings and metadata of an XFA form, and a link described by its own address. Of 29 published documents, 13 still end with 3 and 27 did before 3.48.0. What is left is text that the page really doesn't show, such as the description of a picture.
- **TIFF pictures that store their bits in reverse order show the right shades** (#2964). Only black and white ones did, such as faxes. A BigTIFF file still doesn't open, but the message now says that this is why.
- **Selecting in a table without tags goes cell by cell** (#2927). A cell with several lines is highlighted whole before the next one, as copying pastes it. The highlight ran through each line of the row before.
- **Fee tables in federal regulations no longer take in text from the column beside them** when copied, and keep the letter that starts each entry, such as "(e)".
- **Signature blocks that stand side by side copy one after the other** (#2926), as at the end of EU acts and contracts. The names and titles of the two sides were mixed row by row.
- **A numbered paragraph with a wide space after its number copies whole** (#2797), as orders of the Federal Communications Commission and many contracts set them. Its first line was cut off.
- **The page program says when it can't draw text for want of a font** (#2940). The answer to `draw` names the fonts in `missing-fonts`, and standard error names each once. Before, Japanese text in a PDF without its font was blank on a system without fonts, and nothing said so.
- **Blend modes on a page set up for print colors (CMYK) draw on empty paper** (#2935). Text, gray and RGB colors with a blend mode such as Screen or Overlay vanished there, or changed color, because Excise mixed them with white. The page now starts empty, as the PDF standard says and as other readers do.
- **Patterns and gradients painted through a stencil picture are sharp and have the right strength** (#2934). A small stencil drawn large was blurred, opacity counted twice, a blend mode was ignored, and on a CMYK page a repeating pattern ignored the stencil altogether.

## [3.48.0] - 2026-12-31

There are no versions 3.40.0 to 3.47.0. What was planned for them is in this version. 3.37.0 and 3.39.0 were not published on their own, so this version brings their changes as well: read the two sections below, first the one on redaction in 3.37.0.

### Added

- **Scripts in dynamic XFA forms run in JavaScript too, not only in FormCalc** (#2754, #2878). When the form opens and when you fill a field, they work out totals, check answers, show or hide fields, and lock or require them. What a script wants to tell you is shown as a notice, and one Undo takes back your answer with everything the scripts changed.
  - Scripts reach nothing outside the form: no files, no network, no submitting, no printing. Preferences turns them off, together with FormCalc.
  - They run beside the window, so a slow form doesn't hold it up. After a second a Stop button appears, and all scripts of one entry together get five seconds. Your entry is kept either way, and Excise says when the form's results may be out of date. Saving and printing wait for them.
  - Loops and functions run, and so do the functions a form keeps for all its scripts. A loop that comes back to exactly the state it was in before would never end, so it is stopped at once. Other scripts are stopped after too many rounds, too much memory or too much time. Excise undoes what the script changed and says which of these it was, and for a loop on which line.
  - Text patterns (regular expressions) run, for checks such as a postal code or an email address. Excise has its own matcher, so a pattern that would take almost forever is stopped like any other script.
  - Scripts that check each letter as you type run when you finish the entry. When the form lets only digits through, for example, the other characters are taken out then, and a notice says so.
  - Dates work, for checks such as "not after today". They read this computer's clock and time zone and nothing else.
  - Not every script runs yet. Buttons don't work, and scripts can't add rows. Excise names a script that did not run after an entry.
- **Signed .p7m files open.** They are common in Italy: a signature wrapped around a document, usually a PDF. Excise shows the PDF, and says who signed it and whether it has changed, as for a signed PDF.
  - It reads binary and base64 files, several signers, and signed files inside each other. Signatures in the PDF itself are listed too.
  - The .p7m file is never changed. Save makes a PDF without the signature around it, and says so.
  - When something else than a PDF is inside, such as an invoice in XML, Excise says what it is and offers to save it. An encrypted message is explained; Excise can't open it.
- **Comments and form data go in and out as FDF and XFDF files**, which Acrobat uses to exchange them without the PDF. File > Export has Comments and Form Data, and File > Import Comments or Form Data adds what such a file holds to the open PDF, as one undo step. Excise lists what it could not use, such as fields the PDF doesn't have. Opening such a file opens its PDF first: the one it names, if that is in the same folder, or one you choose. Scripts and web addresses in these files are never used.
- **Open DjVu files** (#2766). Scanned books and papers in `.djvu` and `.djv` files open like a PDF, with their bookmarks, links and page labels. Search, copying and redaction use the text behind the scan, where the file has it, in any script. The DjVu file is never written to: File > Save as PDF asks for a new file. Black and white pages keep every pixel. Insert Pages and Combine Files into PDF take DjVu files too. The decoder is our own, written from the published format description.
- **XPS and OXPS documents open like PDFs** (#2543), from File > Open, a drop on the window or the command line, and Insert Pages and Combine Files take them too. Windows writes these files when it prints to a file. Text can be searched and copied, and links and bookmarks work. The original is never changed, and Save as PDF writes a new file.
  - Pictures in the JPEG XR format aren't shown yet; the page says so in their place.
  - Digital signatures in an XPS document aren't shown or checked.
- **Excise for Android comes with each release** (#2826), as an app file to download and install on phones and tablets with Android 12 or later. It reads, searches, copies, fills in forms, signs with a picture of your signature, shares and prints. It cannot go online at all, because it does not ask Android for the network. The assistant, page tools, redaction and certificates are not in it.
- **A PDF that another app shares can be sent to Excise on Android.** Before, only apps that offer to open a PDF could.
- **Help > About on Android lists the libraries that the Android app is made with,** with their licenses. It showed the desktop's list. The app also has an icon in Android's own shape.
- **On a phone, a document opens with its first lines in view.** They were under the bar at the top until a tap hid it. An error about a file that could not be read also goes when another document opens.
- **Tables without tags paste as tables** (#2621). Copying reads them from the lines drawn around or between their cells, also when there are lines only above and below, as in Federal Register rules, or only dots, as in the tax tables of the US Code. Headings over several columns keep their width, wrapped cells become one line of text, and the dots between columns are left out. Text-only tables, EU correlation tables and the penalty tables of federal regulations used to paste as loose lines, sometimes column after column. What isn't clearly a table still pastes as text.
- **Excise uses the larger screen of an Android tablet** (#2879). Pages, bookmarks and search stay beside the page while you read, and the edge between them can be dragged. Two pages can be shown side by side. With a keyboard, the shortcuts of the desktop app work, such as Ctrl+F and Ctrl+S; with a mouse, a right click opens the menu for the selected text. Attaching either one no longer interrupts reading.

### Changed

- **Long forms are read faster** (#2889). The whole form was read again for every page whose text or fields were needed. It is now read once, and again only after a change. In a test form of 300 pages with 6,000 fields, finding the fields of all pages took 0.2 seconds instead of 2, and reading the text 0.7 instead of 2.4.
- **`excise unredact` ends with code 3 only for text that a redaction left behind** (#1704). Ordinary metadata, such as a title, an author or a link's address, is still listed, but it no longer sets the code. Other text that the page doesn't show still does, such as the description of a picture, so many files that nobody redacted still end with 3. A script that relied on 3 for a name in the metadata should read the list, or name the words with `--dictionary`: one that fits a redaction mark and stands in the metadata still gives 3. The JSON output is unchanged, and a searchable scan still ends with 3.
- **Redaction, form fields, crop, shapes, lines, notes and text boxes work in the scrolling view** (#2873). Picking one of these tools switched to single page, which drew the page again. It now stays in the view you chose and works on the page you press. Text boxes, revealed hidden text and the black boxes of an applied redaction show there too.
- **Pages stay sharp above 250 % zoom in the scrolling view,** up to 500 %.
- **Single page and continuous are now one page view** (#2873), which only lays the pages out differently. Single page still keeps the page you leave on screen until the next one is drawn.
- **The setting for how many pages to keep ready in single page is gone** from the Performance settings, because that view no longer has its own store of pages. A value stored by an earlier version is ignored.
- **For programs that use the viewer control:** `SinglePageCacheCapacity` and `SinglePageCacheByteBudget` are removed from `PdfViewerControl`, as are the `SinglePage` members of `PdfViewerRenderDiagnostics` and `CacheTrimResult`, and the `excise.viewer.single_page` measurements.

### Removed

- **The app no longer contains the code that runs scripted speed measurements** (#2877). Setting `EXCISE_PERF_SCENARIO` or `EXCISE_VISUAL_TRACE_OUT` has no effect on it any more; `docs/AUTOMATION_API.md` says how to build an app for measuring.

### Fixed

- **Redaction writes a removed word as one gap,** however the page drew the word. By default nothing else on the page moves. With Maximum, `--fixed-marker`, `--quantize-gap` or `--close-width`, wide spaces inside the removed text now close with it. `docs/REDACTION_BASELINE.md` lists what the layout of a redacted page can still tell.
- **Redaction removes text that a damaged command shows** (#2943). Some damaged files show text with a command whose spacing values are missing or are not numbers. Excise found a word there, left it in the file and said so. It now removes the word and keeps the text beside it. If such a command ever can't be taken apart, all of its text goes.
- **A no-break space no longer turns into a euro sign** (#2891) in text that Excise writes: comments, bookmarks, document titles, form fields, attachment names, and what redaction leaves of them.
- **`PdfDocumentBuilder` in `Excise.Core` writes every part of a document where it belongs** (#2945).
  - Long labels of checkboxes and of rows in a fillable table wrap; they ran off the page. Table rows and answers taller than a page continue on the next one; the rest of the text was lost below the page. The label of a form field stays on the page of its box.
  - The numbers of a long list no longer touch the text, a tab no longer joins two words, and an automatic field name no longer collides with one of yours.
  - A fillable table uses the default font for its row labels, so they can hold any script the font has, and passes PDF/UA with cells left empty or without a tooltip.
  - A tagged PDF/A file says that it is PDF/UA too. PDF/A-1b files with an author, subject or keywords conform. Content added after a first save is in the structure of the next one.
- **A first letter that a PDF draws on its own is copied with its word** (#2928). In a tagged table turned on its side, "Expand" was pasted as "xpand", with the E on a line below the table. Rows of unreadable signs that stand for dots between the cells are left out too.
- **Scrolling right after a document opens stays where you scrolled** (#2937). The page jumped back to its top.
- **Text in Symbol and in unknown fonts shows on systems without a matching font** (#2829). On some Linux systems it was blank.
- **The page no longer moves by a pixel when the status bar shows a change** (#2831, #2832), as it did with some system fonts.
- **A word that a PDF draws in separate parts is read as one word** in Find, copied text and everything else that reads a page.
- **Paging through a document no longer adds the drawing instructions of every page to memory** (#2919). The scrolling view kept them until the document closed, up to 8 MB a page in one contract. Single page also keeps the finished pictures of four pages at most, and stops drawing a page you have already turned past.
- **Deleting a page from some damaged tagged PDFs no longer hangs when the file is saved** (#2881). A part of the document structure that names itself as its own child made the save go round forever.
- **Opening a long PDF no longer freezes the window while Excise looks for attached files** (#2886). It looked at every page first: about 3 seconds in a test file with 5,000 pages and 50,000 links.
- **Ctrl+Enter stores what you typed in a form field with several lines.** It added a line instead.
- **A word in capitals that a table cell breaks over two lines pastes whole:** "CONTROL ACT", not "CON-TROL ACT".
- **Colored patterns keep their colors in Type 3 text,** and hidden content left open in a pattern or in such a glyph no longer hides the rest of the page.
- **See-through groups on CMYK pages stay inside their clip.** They were cut to a box around it, or not cut at all when the group declared CMYK colors, and painted over what lies next to it.
- **Text that relies on a font chosen earlier is drawn in that font** (#2813). In a see-through group it was missing or in another font; in a repeating pattern or a soft mask it could take a later font. A form field without a font of its own took the last font of the page, and now takes Helvetica.
- **Going to a far page no longer shows a white page** in a document whose pages differ in size, such as one with a few landscape pages. The page box, bookmarks, search results and the scroll bar could all stop at the white part of another page in continuous view. This was already so in 3.36.0.
- **A form answer keeps its non-breaking spaces.** They were stored as a euro sign.
- **A filled shape no longer shows through its own see-through outline** (#2867). The inner half of the outline had a different color from the outer half; it now has one color, as the PDF standard asks.
- **Bold text made by outlining the letters no longer shows light lines inside them.** Many programs make bold this way. The outline followed a slightly different letter shape than the fill. Text that is only outlined also follows the exact shape now.
- **Annotations in a layer that is turned off are no longer shown or printed** (#2865), as other text and graphics in that layer already were not. Redaction already treated them as hidden.
- **Very thin lines stay faint on pages that mix colors in CMYK**, as they are on other pages. They were drawn at full strength, so small views of such a page filled up with lines.
- **The outline of a filled shape gets the right color on pages that mix colors in CMYK** (#2867). A see-through or blended outline was mixed in RGB when the shape was drawn with one fill-and-stroke command, so it came out darker or lighter than the same outline drawn alone.
- **Gradients draw when the file keeps their settings as separate objects.** A gradient whose end points were stored that way was left out, and one whose limits or colors were could come out wrong. A gradient mesh used as a fill also stays inside its own limits now.
- **The background color of a gradient fill is painted.**
- **Answers of some filled forms are drawn, and printed.** Where a file has no drawing of a filled text field and keeps the answer apart from the place where it shows, as for a field that shows in several places, the page stayed empty there. The check mark of such a box was missing too. Font, color and alignment that the file sets for the whole field, or the alignment it sets for the whole form, are followed as well.
- **A shape or text filled with a gradient fades where the file says so.** Excise ignored a soft mask on it and painted the gradient at full strength.
- **Comments that the file has no picture for look the way other PDF readers show them** (#2876), and the same on the page, in print and after importing them from an FDF or XFDF file.
  - Typed text shows all its lines and wraps in its box. It showed one line, and nothing where the file gives no font.
  - Lines show their arrowheads and other endings. Dashed borders are dashed, and a border of width 0 is not drawn.
  - A see-through highlight leaves the text dark, and marks on text that runs upwards or upside down follow the text.
  - An imported note keeps its color.
- **Settings survive an interrupted save** (#2894). A settings file that was cut off or damaged was silently replaced by the defaults at the next change, redaction settings included. Settings are now written to a new file that then takes the place of the old one, and a damaged file is kept beside it as `window.json.damaged`. When the file can't be read for the moment, it is left as it is.
- **A document on an unplugged drive keeps its page and zoom** (#2902). Excise looked for each of the last 50 documents whenever it read a setting, and forgot those it did not find. A network folder that did not answer could also hold up the window.
- **A failed export no longer damages the file it was to replace** (#2903). Saving an attachment, the content of a signed file, form data, comments or a page as a picture wrote straight over a file with that name, so a full disk left a cut-off file.
- **The window stays usable while a protected, unprotected, unrestricted or flattened copy is written** (#2895), and the status bar says that it is being written. Changes made meanwhile do not reach the copy.
- **A page made to unpack to gigabytes is refused early** (#2908). A test file of 16 MB took 30 seconds and 7.7 GB of memory to draw, and now takes less than 2 seconds and 1.4 GB.
- **JPEG pictures with stray bytes between their parts work everywhere** (#2906). Pages drew them, but dynamic XFA forms left them out, and hidden camera data in them could not be removed.
- **The Mac, Windows and Linux offer Excise for DjVu, XPS, FDF and XFDF files** (#2923, #2931), so a double-click can open them. Excise does not take over as the default for them.
- **Switching between one and two pages side by side keeps the page you are on** (#2936), also when the window or tablet becomes too narrow for two pages.
- **Text in newer right-to-left scripts, such as Adlam, is treated as right to left everywhere.** Copying, reading order and typed comments each had their own list of these letters, and some lists left those scripts out. (#2914)
- **Text in some embedded fonts is no longer drawn too large and overlapping.** Some fonts measure their letters on a finer grid than usual, and Excise ignored that. (#2717)

## [3.39.0] - 2026-12-31

There is no 3.38.0. What was planned for it is in this version.

### Added

- **An assistant, as an experimental feature.** View > Sidebar Panes > Assistant answers questions about the open document and summarizes it. Claude answers with your own API key from Anthropic, or a model server such as Ollama, LM Studio or llama.cpp does, also on your own computer. It is new, and has not yet been tested with a real answer from Claude or a local model.
  - **It is off until you set it up** under Assistant in Preferences, and it is the first and only part of Excise that uses the network. While it is off, Excise never goes online. Once it is on, it goes online only when you ask something or check the connection.
  - **Before the first question it shows where the text goes and what is kept there, and asks.** The text of the whole document is sent, hidden text included. It asks every time while text is marked for redaction, because that text is still in the document.
  - The default model is Claude Sonnet 5.6. Anthropic keeps nothing by default with it, except that flagged content can be kept for up to 2 years. Other models can differ, and the notice says how.
  - The API key is kept in the system's password store. The conversation is not saved.

### Changed

- **Large parts of the code are simpler inside**: the main window, the page viewer, font choice and picture drawing, copying, and redaction of form fields. This is not meant to change how Excise works.

### Fixed

- **A table without tags copies with the columns it has on the page** (#2776). Since 3.36.0, indented and right-aligned cells got columns of their own, away from their headings, and tables of contents and the labels of charts became tables. Where the columns aren't clear, the rows are copied as lines of text.
- **Paragraphs of tagged PDFs copy whole where their lines end early** (#2862), as in leaflets and fact sheets. The tags also keep two paragraphs apart when the first one ends at the end of a full line. Addresses and other lines that are meant to stand alone stay lines.
- **A word keeps its own hyphen when a line ends there** (#2790): "context-specific", "case-by-case", "EU-wide". The spelling elsewhere in the copied pages decides first. Search and redaction find the word either way, as before.
- **A footnote with several paragraphs no longer splits the sentence that goes on after it.**
- **Reading a page's text is about as fast as before 3.30.0 again.** In 3.37.0 it took about 13% more work, mostly to put signs that are drawn late back on their line (#2802). The text and the letter positions are the same as in 3.37.0.
- **The question before an email link opens names everyone the email goes to.** With several Cc or Bcc fields it showed only the last one, although the mail program got them all. A plus sign in an address is shown as a plus sign, and a line break in one can no longer add a line to the question. Every address is checked for look-alike letters, not only the first.
- **Email links with several addresses open.** `mailto:a@example.com,b@example.com` was blocked as unsafe.
- **The Invoice Data window closes with its document** (#2762). It stayed open, with the old file's data, after the document was closed, replaced or no longer the shown tab. Looking for an invoice no longer holds up the window when a file opens.
- **Text in some reused page parts is redacted.** Some PDFs draw part of a page as a separate object that can be used more than once. In 3.37.0, 3.36.0 and probably older versions, Excise could show and read the text of such a part in the wrong place. A mark over it then left the text in the file without a warning, and a redaction by search left it with a warning. Few files are written this way. If you redacted one, search the redacted copy for the word in another PDF reader, or redact the original again.
- **One mark over straight and sideways text is redacted** (#2863). With the fixed-size marker or the rounded gap, the redaction could stop with an error and write nothing, or the marker could cover the start of the text after it. The default width was not affected.
- **The question about unsaved changes names typed text after a save that failed.** It left that text out, or said only "changes". The text itself was kept, and still counted as unsaved.
- **Changing the tool while selecting text no longer makes the new tool's first drag select text too.**

## [3.37.0] - 2026-12-31

**This release fixes redactions that left text in the file.** If you redacted PDFs with an earlier version, the first list says which files to check. Search the redacted copy for the word in another PDF reader, or redact the original again.

### Fixed: redaction

- **A double-clicked word is redacted whole.** In 3.36.0 only, the box could cover part of the word on pages with tight lines, and the other letters stayed in the file without a warning. A selection dragged over two lines could miss text too. Words marked by search were not affected.
- **Text under a hand-marked area is also removed from the attachments you keep.** In 3.33.0 to 3.36.0 it stayed there when one Apply had both search matches and hand-marked areas and "Keep attachments" was ticked, which it is not by default. The report said the text was removed.
- **Hebrew and Arabic phrases no longer stay in part** (#2611). In 3.34.0 to 3.36.0 many Hebrew and some Arabic phrases stayed in part, mostly with a warning. In all earlier versions some Arabic phrases that run over a line break stayed, most of them without a warning.
- **Removing a hidden layer also removes its labels and names from the document's list of layers** (#2747). In all earlier versions some of them stayed, without a warning.
- **The check for hidden text finds text under a slightly see-through black box.** In 3.30.0 to 3.36.0 it missed that text, which can still be copied from the file.

### Added

- **A small XFA JavaScript library, on its own** (#2754). `Excise.XfaJavaScript` runs the simple scripts XFA forms use: `var`, `if`, `switch`, `try`, expressions, host calls, and the string, array and number methods that need no function. Loops, functions, patterns and dates are refused and named before anything runs. A script that stops part-way says so. Time, memory and nesting are limited. Nothing else in Excise uses it yet, and forms still do not run JavaScript. The results are checked against Node.

### Fixed

- **Words no longer come out as single letters in the wrong order when copying** (#2860). In 3.36.0, tight lines in two sizes were read as one, as in scans, fact sheets and pages with notes. A subscript as in H₂O still stays on its line.
- **Copying a tagged PDF with deeply nested lists works again** (#2861). An EU report copied nothing. When a page's structure can't be read, its lines are copied as they stand.
- **Copied lists have no false bullets.** In 3.36.0, the second line of a tagged list item could get a bullet, and so could an item with a number or dash of its own.
- **The redaction report names what was cut out of the attachments you keep** (#2758). It could say "term not found" for one that was cleaned.
- **`excise unredact` raises fewer false alarms** (#1669). Text in a black frame and the ruled line under a signature are no longer reported. The invisible text of a searchable scan is listed apart, with the new class `ScanText`, unless a black box lies over it. The printed report is shorter for files with thousands of drawn shapes. The exit codes stay the same.
- **`excise unredact --mode residue` finds the gap of a removed word more reliably** (#2753). It reads every page, not only the first, and uses the size the letters are drawn at, which most files keep elsewhere than Excise looked. A wide space counts when nothing in the layout explains it, also without a box. The others keep the status `no-box`, and the printed report counts them by reason.
- **`excise unredact --mode residue` follows `--tolerance`, and counts every word that fits** (#1726), also when `--max-candidates` cuts the list. The tolerance had no effect, and the bits came out too low for long word lists.
- **Text drawn in pieces no longer comes out with its words torn apart** (#2802). Since 3.32.0, a note or a check mark drawn apart from its line could swap letters with it, so "particular" read as "par" and "ticular". Check marks and bullets now read on the line they stand on.
- **Thai and Arabic accents stay with their letter** (#2803). Since 3.34.0, one drawn where two letters meet moved to the next letter in the page's text.
- **A word space made only of letter spacing is read** ("PARTS SOLUTION").
- **Letters of a Type 3 font whose box is empty or one unit high have boxes of a plausible height** (#2804). They were either many lines high or almost flat.
- **Fields without an appearance draw their text over their background** (#2801). A list box or text field with a background color looked empty. The options of a list box have the color the form asks for.
- **Page labels in letters go from Z to AA, BB, CC** as the PDF standard says, not AA, AB, AC. A damaged start number no longer makes labels of millions of letters.
- **`excise-pages` answers `unsupported` to any `turn` it does not know** (#2805), and never cuts a page label in the middle of a character.
- **A broken object in an object stream no longer stops links and saving** (#2746). It reads as missing, and saving says so.
- **Combined files keep how each attached file belongs to the document** (#2755), and a new file claims PDF/A or an invoice only when it still is one (#2756).
- **Editing a PDF/A file keeps it valid** (#2757). Text boxes, typed text, marks, Bates numbers and redaction boxes use a font that is stored in the file and an output intent. Where that cannot be done, the file no longer says it is PDF/A.
- **Hidden Content names pages with text in patterns and masks** (#2740), and no longer those with drawn letters only.
- **Tools > Invoice Data reads amounts, dates and bank accounts as values** (#2762), so 1469.13 in the data matches 1.469,13 on the page. It finds the invoice by its content and also reads XRechnung.

### Known faults

- **Tables without tags can be copied with extra empty columns or with values under the wrong header, and tables of contents or chart labels can be copied as tables** (#2776). Tables in tagged PDFs are not affected.

## [3.36.0] - 2026-12-26

### Added

- **Copying has its own test suite**, beside rendering, with unit, corpus and oracle runs.
- **The Android file picker is tested without a device** (#2820). A file with no local path is copied in, Save As is the only save that writes a copy back, and a folder picker is refused. A real phone or tablet check stays on the hand-check list.

### Changed

- **The covering boxes of a redaction are drawn by their own type** (#2824). Search, match and rewrite still share one page-line model, so a match is the same letter run that is removed.
- **Unsaved-work recovery owns its state** (#2814). Print and signatures already did. A document session is still the window's view-model; Android's several open documents stay on the single-view session.
- **Annotation appearance baking lives in its own type** (#2823). Authoring still writes every kind onto the same annotation list, flags and dictionaries. Signature appearances already live on their own baker. PDF/A edits still go through `PdfAEdit`.
- **Drawing no longer steps a second text machine when the walker laid the string out** (#2813). Text-clip modes that need glyph outlines stay with the renderer.
- **PDF numbers in print sheets, pictures, drawn output and signature boxes go through the shared formatter** (#2817).
- **Rendering and Avalonia keep their Core friend grants** (#2815). The walker and hidden-text walk still need those internals.
- **Every skip names a reason** (#2825). A missing corpus still skips, so a green run that skipped the corpus is not a full pass.
- **The redaction-runner helper sits above the tests** so the oracle scan does not treat it as the last test.

### Fixed

- **Copied text keeps a subscript on its line** (#2774).
- **RTF cells merged across columns stay merged in Pages** (#2775).
- **A tagged list copies even when its bullets are drawn as shapes** (#2773).
- **An untagged table copies as a table when selection already reads it as one** (#2776).
- **Clauses copied on their own stay separate paragraphs** (#2777). The original agreement fixture is not in this tree.
- **Splitting refuses to replace files already in the folder unless asked** (#2617).
- **Formulas in XFA forms can label the form's data** (#2633). The US urgent care insurance application stopped with "Cannot assign to 'typeName'".
- **Find and redaction keep combining marks with the letter they stand on** (#2803, #2611). A mark of no width no longer splits a Hebrew or Arabic line, or leaves a wrapped Arabic phrase in the file.
- **Redaction clears a CFF font that draws through subroutines** (#2167). A glyph that only the redacted text used is deleted, and a subroutine only that glyph called is emptied. A subroutine another glyph still calls stays.
- **`excise unredact --json` names the tool, the file and the options** (#1704). The report sits under `report`, `class` is a word, and a failed run writes JSON too. `--images` is the name for looking at pictures under a mark; `--include-deferred` still works.

## [3.34.0] - 2026-12-26

### Fixed

- **A removed hidden layer does not leave its name in the file** (#2747). The name goes even when the page's properties or a nested layer list still pointed at the layer.
- **Find and redaction read a Hebrew or Arabic line by where its letters stand** (#2803, #2611). A line drawn in several pieces, or with a word drawn after the rest of the line, is found and removed. Lines that also have Latin letters are unchanged.
- **`excise unredact --mode residue` sets apart a wide gap that has no covering box** (#2753). The gap is still measured. A boxed redaction is still listed as a width leak.
- **`excise unredact --json` writes each finding's class as a word** (#1704), and the report no longer puts issue numbers in what it prints.

### Changed

- **The redaction baseline says a removed layer's name is removed with the layer** (#1689).

## [3.33.0] - 2026-12-26

### Fixed

- **Visible text is not reported as cut off when a font's letter box is too tall** (#2739). The hidden-content scan uses a point near the baseline, so a page label that is on the page stays off the list. Text that really is cut off is still found.
- **An object stuck on after the end of a PDF is ignored** (#2745), as MuPDF, Poppler, PDFium and Ghostscript do. Excise says so. A file whose last update lost its table is still rebuilt.
- **A PDF whose object groups claim to sit inside each other can be saved** (#2746). The unreadable object is treated as missing, the other links still work, and the save names what it left out.
- **Combine keeps files attached to the documents** (#2755). Extract, Split and Insert leave those files out and say so.
- **Extracted, split and combined files drop claims they no longer meet** (#2756). An invoice without its XML loses that mark. PDF/A level A without tags becomes level B. Combining with a file that is not PDF/A drops the PDF/A mark.
- **A text box, note, highlight or redaction box on a PDF/A file keeps the claim when it can** (#2757). The text box embeds a font when one is installed. Without an output intent the added colour is gray, and a highlight gets a colour space for the page. If the edit still cannot keep PDF/A, the claim is dropped.
- **The redaction report still says a kept attachment had the term removed** (#2758), after the safety check looks at the cleaned file.

### Added

- **The hidden-content scan says when a page draws text it does not check** (#2740): a tiling pattern, a soft mask or a Type 3 font.
- **Tools > Invoice Data** shows a Factur-X or ZUGFeRD invoice from its XML, and where the page differs (#2762). The notice names what was compared. It does not say the invoice is genuine or valid.
- **Help says when Excise writes the opened file and when it makes a new one** (#2617).

## [3.32.0] - 2026-12-26

### Fixed

- **A list box with no appearance shows its options** (#2801). The chosen rows are highlighted, starting at the first visible option.
- **Formula signs drawn after the letters are read in place** (#2802). On a line, a later + or = is read where it stands, and a Symbol font's private-use signs read as + and =.
- **Letter boxes in some Type 3 fonts are the height of the letters** (#2804). A font matrix of `[1 0 0 1 0 0]` no longer makes each box about 240 points tall.

### Added

- **`excise-pages` gives page labels and can turn a page** (#2805). `open` lists the file's labels and says that turning is available. `draw`, `words` and `links` take a `turn` of 90, 180 or 270 degrees.

## [3.31.0] - 2026-12-26

### Changed

- **Pages are drawn from the one content-stream walk** (#2813). A stream that never clips is walked too, and text position and spacing come from the walker. The renderer still draws, including text-clip modes that need glyph outlines.
- **The content-stream walker is split by operator family and state** (#2818). Tokenizing, graphics state, glyphs, paths, colour, nested frames and parsing each have their own file. There is still one walk and one state machine.

## [3.30.0] - 2026-12-25

### Added

- **On Linux, selected text goes to the PRIMARY selection** (#2391). A middle-click in another app pastes it, as in Evince and Okular. Copy still waits for Copy.
- **Move stamps, text boxes, lines, arrows and shapes after placing them** (#2752). With no tool in use, click one to select it and drag it. One Undo puts it back. A locked one stays, and Excise says so.
- **Cut, copy and paste notes, stamps, signature pictures and shapes** (#2643), on the same page, another page or in another file. A copied stamp, signature or shape can also be pasted into other apps as a picture. Certificate signatures cannot be copied.
- **Lock a document when you sign it** (#2663). Sign with Certificate has a "Lock the document after signing" box, off by default, for the last person to sign. After that nobody can sign, fill in or change the signed copy without breaking the signature. Excise warns when other signature boxes are still empty.
- **A PDF opens with the owner's password too** (#2779), in the app and on the command line. It lifts the file's restrictions, and saving keeps both passwords. The one exception is an old kind of AES-256 file (Acrobat 9): a saved copy opens with the owner's password only.
- **`excise-pages`, a small program without a window that draws PDF pages for other programs** (#2778, #2783). It gets a file through a pipe and answers with pages as pixels, the text with positions, the links and the outline. It is made for Rackmac, and comes as a package of its own for macOS, Windows and Linux. To read PDFs you don't need it.
- **For programs built on Excise's engine:** drawing at any scale and exactly the pixels wanted (`RenderOptions.Scale` and `PixelRect`, #2780); a link's box for each line, its address whatever the scheme, and how far down the page a link or bookmark leads (#2781); and a position for every character of a page's text, as the file holds it or as the page shows it (`PdfPage.GetTextWithPositions`, #2782). The app still opens only web and mail links.

### Changed

- **The published libraries ship at the same version as the app** (#2816). `Excise.Core`, `Excise.Rendering` and `Excise.Avalonia` no longer stay at 3.1.0 while the app is 3.29.0.
- **Older contracts from Acrobat Sign no longer get a warning only because Acrobat Sign's certificate has expired since.** Its own date for the seal counts if the certificate was valid then and the issuer's list of cancelled certificates in the seal is from the same days. The details say whose date it is. This holds only for recognised DocuSign and Acrobat Sign seals. A person's own date is still not enough.

### Fixed

- **An email link no longer hands extra parameters to the mail program** (#2684). Only `to`, `cc`, `bcc`, `subject` and `body` are kept. The confirmation lists who the email goes to, with copies, on their own lines.
- **XFA form images that are not PNG, BMP, GIF or TIFF are refused** (#2711), so a hostile form cannot reach SkiaSharp's other decoders.
- **Hidden-text detection follows form XObjects, clipping and transparency groups** (#2819). Reveal hidden text, `excise audit`, unredact and redaction matching used a walk of the page's own operators, so covered text drawn in a form, under a clip, or in a transparency group could be missed. They now use the same content walk as Hidden Content review.
- **No thin strip of the page is missing after scrolling** (#2751). At many zoom levels a line up to a pixel high could be left out where two parts of a page met, sometimes through a line of text. Every part is now drawn at the exact size it has on the screen.
- **Printing on a Mac puts a page of the paper's own size in the middle of the sheet** (#2374). With "Shrink oversized", which is the default, and "Fit to page", a Letter page on Letter paper came out a quarter of an inch too far left and a third too low, so a printer could cut its edges.
- **Correction for 3.27.0:** a PDF saved from the macOS print sheet cannot be searched, because macOS turns its letters into shapes. File > Print to PDF keeps visible text searchable.
- **Adding page numbers, typing on a page or flattening form fields no longer garbles the text already there** (#2800). In PDFs that keep the page's list of fonts as a separate object, Excise replaced the list, so the page lost its own fonts.
- **A copied paragraph arrives as one paragraph.** It no longer keeps a break at the end of every line where a wider line, a list or short lines stand close to it (#2771), and it stays whole over the end of a column or page (#2772). A copy over several pages has each header and footer once, where it first stands, instead of on every page, so the stamp of a court filing is still there (#2795); page numbers alone are left out. It puts footnotes after the paragraph they interrupt. Addresses, signature blocks, headings and lists of file names (#2798) keep their lines, and clauses such as (A) or 2.1 start a paragraph (#2786). A copy from one page keeps its header and footer at the start and end, but no longer puts them inside a paragraph that runs from one column to the next (#2791).
- **Copied words keep the right hyphens.** A word that a PDF breaks with a soft hyphen, as the EU's Official Journal does, arrives in one piece (#2788). "non-exclusive" and "twenty-four" keep their hyphen when it stands at the end of a line, unless the page writes or breaks its words another way (#2790).
- **Bills, court papers and orders copy as whole paragraphs.** The numbers printed beside each line are left out (#2793), a numbered paragraph whose first line is set in stays whole (#2797), and a bold heading that fills its line is no longer joined with the text below it (#2799).
- **Contracts pasted into LibreOffice keep their clause numbers** (#2787). Every clause was numbered 1.
- **Copying laws keeps the text in order.** Pages of the EU's Official Journal copy one column after the other, with each number in front of its paragraph (#2784). In the US Code, the end of a heading in small capitals is no longer missing at the foot of a column (#2785), and columns where every clause is set in no longer mix (#2789). In public laws, a note in the margin comes before or after the paragraph beside it and not inside a sentence (#2794). Clause letters such as a) also stay in front of their text in more contracts.
- **A page with a very large JPEG 2000 scan opens with far less memory.** One of 12608 by 16806 dots took 3.4 GB to draw even as a thumbnail, and now takes about 100 MB.
- **Text in some generated PDFs no longer reads as card suits.** "Contents" copied as "C♦♥te♥ts", so Find and redaction missed it.
- **No more spaces inside words, or words run together, in PDFs that scale their text.** "requirements" could copy as "requirem ents", and "about your bill" as "aboutyourbill".
- **A damaged or hostile page that saves its graphics state millions of times is refused** instead of using up the memory.
- **The licence list names four more libraries that are part of Skia:** Wuffs, Vulkan Memory Allocator, D3D12 Memory Allocator and SPIRV-Cross. Microsoft's own list of notices leaves them out.
- **Selecting across a table takes the whole table.** A drag from above a table to below it could take only the first column (#2750), and a drag over a few cells or rows also took cells of other rows (#2770). Excise now reads tables row by row where their cells hold figures or a few words. Rows of a table without tags also keep their line ends when copied.
- **Redaction finds more of the redacted text in the attachments you keep.** Names that an XML, HTML or JSON file writes with codes, such as `&amp;` for "&", are cut out (#2763). So are amounts, dates and account numbers that the file writes another way: 529,87 as 529.87, 05.03.2018 as 20180305 (#2764). When Excise is not sure that an attachment is clean, the report says why, and its title is no longer "Success". Attachments are still removed unless you choose to keep them.
- **The NuGet packages carry their licence texts** (#2541). `Excise.Core` and `Excise.Rendering` now include the licences of the third-party code, data and fonts inside them, in `licenses/`, and all packages include Excise's own.
- **Entries in XFA forms no longer freeze the window for as long** (#2629). After each entry Excise read the form's whole template three times, and read and embedded the system font again for characters the standard fonts lack. It now does both once. Fonts of earlier entries also no longer pile up in memory and in the recovery file while a form is filled in.
- **Labels an XFA form turns on their side are drawn that way** (#2676). On IRS Form 941-V the word "Form" now runs up beside the large "941-V" instead of lying over the line below it.
- **An XFA field that keeps a date as a number shows a date when it refuses an entry** (#2674). Field 8 of Canada's IMM 5650 now asks for something like 2026-12-31, not 1234,5.
- **Formulas in XFA forms that set a text color run** (#2633). On Ontario's standard lease they stopped with an error.
- **Formulas in XFA forms can use the number of pages** (#2633). India's LLP Form 1 and MGT-14 keep it in a hidden field, and the formula stopped with an error.
- **A drop-down in a form shows its whole value** (#2736), on the desktop and the phone. In a field as low as most forms have, the value was cut off or missing while the field had the focus, and always where the PDF holds no picture of the field.
- **Zooming while filling in a form leaves you in the field** (#2734). On Android the keyboard closed and the field had to be tapped again. The text typed so far, the cursor and the selection now stay, on the desktop too, and also when the field scrolls out of view.

## [3.29.0] - 2026-12-25

### Added

- **Tools > Certificates** makes a certificate to sign with. It is saved in a file with a password, and on macOS and Windows it is also added to the keychain or your Windows account. The same window copies a certificate's fingerprint, saves it without its private key to share, and says when it is about to expire. **Sign with Certificate** has a **New Certificate** button too.
- **Trust a person or an issuer** after comparing the fingerprint of their certificate: from a signature's details, or from a certificate file in Tools > Certificates. Trust in a person covers that one certificate, and trust in an issuer, such as your firm's, covers every certificate it issued.
- **Files sealed by DocuSign or Acrobat Sign say so.** These services put their own certificate on a finished document. The notice now says "Sealed by DocuSign" instead of "Signed by DocuSign, Inc.", and that the seal does not show who signed. Acrobat Sign's seals are now recognised, with Adobe's root certificate, which Excise uses for nothing else.
- **Timestamps and saved answers about cancelled certificates inside a signed file are read.** A trusted timestamp keeps a signature good after its certificate has expired. If the file holds the issuer's word that it cancelled the certificate, the notice says so. Nothing is looked up online.

### Changed

- **Copied lists and tables arrive as lists and tables** (#2621) in Word, Pages and other apps that keep formatting. Numbers count on from the copied number, and clause numbers a list would write differently, such as (a) or 1), stay as typed. A table arrives as one, with its merged cells, where the PDF's own tags mark it, as in most PDFs saved from Word; other tables arrive as text.
- **Copied plain text has one line for each paragraph** (#2621) where the page's lines clearly wrapped, and tabs between the cells of a tagged table. Preferences > Text Selection > Whitespace has a choice that keeps every line as on the page.
- **Evidence added after the last signature no longer counts as a change.** Some signing services add timestamps and saved answers to a file after it is signed, and the notice then said that something had been added.
- **Redacted, cleaned and flattened copies no longer keep certificate signatures that cannot match them.** Other readers reported such a copy as changed after signing, and it kept the signer's name and certificates. The copy now has neither the signature nor what its box showed, and Excise says so. The original keeps its signatures.

### Fixed

- **Closing a file while its page thumbnails load no longer leaves work stuck** (#2749). Each picture still waiting held a thread until Excise was quit, and after enough of them pages drew more slowly.
- **Unsaved work can be recovered when a backup or copying tool rounded the file's date** (#2748). Excise said the original file had changed, and refused.
- **A copied paragraph no longer breaks before "v." or an initial** at the start of a line (Smith v. Jones, J. Smith) (#2621).
- **The signature notice says when a certificate has expired** (#2701), instead of saying that this computer does not recognise its issuer. If both are true, it says both.
- **A signature too damaged to read is reported** (#2702). The notice said that nobody had signed the file.
- **The signature notice says when a change was not allowed** (#2714). If the person who certified the file ruled out changes, or allowed only filling in and signing, and something else was added, the notice says so.

## [3.28.0] - 2026-12-25

### Added

- **Review Hidden Content** (#2687, #2697), in Tools > Audit, lists in the sidebar what the whole document holds and does not show: covered, cut-off, invisible and background-colored text, hidden and print-only form fields and annotations, layers that are not shown, content outside the visible page, attachments, scripts and document details. Choose a line to go to its place. Hidden text can be marked for redaction from the list. Text inside pictures is not checked.
- **Save Cleaned Copy** (#2688), in the same list, writes a new file without the kinds of hidden content you tick, checks it again and says what is still there. The open document does not change.

### Fixed

- **Saving a damaged PDF loses less** (#2726). Some objects Excise could not read, attachments among them, are now read and kept. If a file still holds objects that cannot be read, Save and Save As ask before leaving them out, and Reduce File Size says so.
- **A line end inside a text value is read as the PDF standard says** (#2727), so such values no longer gain an extra character.
- **A clear message when a damaged file claims more pages than it has** (#2728), instead of an error that said nothing about the file.

## [3.27.0] - 2026-12-25

### Added

- **File > Print to PDF** (#2374) saves a new PDF that holds only what would be on paper, drawn and written by Excise. Visible text can be searched. Covered and invisible text, bookmarks, links, attachments, scripts and areas marked for redaction are not in it. A password-protected document gives a password-protected copy.
- **A preview before printing on Windows and Linux** (#2374). Windows shows its current print dialog, with a preview of each sheet. On Linux, Excise shows the sheets with a choice of paper and scaling, and then the desktop's own print dialog opens. Where the system has no such dialog, printing works as before; on Linux the preview is there too.

### Changed

- **Printing on macOS and Linux uses Excise's own drawing of the pages** (#2374, #2715), as on Windows, so the paper matches the screen. Until now the print system drew the document itself. Text and lines stay sharp, and visible text in a PDF saved from the macOS print sheet can be searched. Covered, invisible and off-page text, the covered part of a picture, and layers that do not print are left out. The status bar counts the pages while they are prepared.
- **Layers print by their own print setting** (#2685), also on Windows. A layer can be set to show on screen and not print, or the other way round.
- **Show in folder asks the file manager directly** (#2716) instead of starting a program. On Linux it now selects the file, where it used to open only the folder.
- **On Linux the page keeps its size and place** (#2374). Excise lays each page out for the paper you choose, so Shrink Oversized works there too.

### Fixed

- **Apply Redactions no longer makes visible content disappear** when it removes a hidden layer that another layer's visibility rule depends on (#2737). The hidden layer's content still goes, and the layer that stays for the rule loses its name.
- **The page no longer turns blank** in continuous view when you mark the first area for redaction outside redaction mode (#2738).
- **Copying pages no longer writes protected attachments that cannot be opened** (#2742). Extracting, splitting, combining or inserting pages asks for the password when an attachment on them needs it, and says so when it is missing. Such a PDF can still be printed without the password.

## [3.26.0] - 2026-12-25

### Added

- **Unsaved work comes back after a crash** (#2664). Excise keeps your unsaved changes on this computer while you work, text still being typed and areas marked for redaction included. If it stops unexpectedly, the start screen offers them the next time it opens. For a document with a password they are encrypted. They go as soon as you save or close the document, and after 14 days if you do not recover them. You can turn this off in Preferences.
- **Dynamic XFA forms react as you fill them** (#2690). When you fill a field, Excise runs that field's own FormCalc scripts for changing, clicking, leaving and checking it: ticking Yes can clear No, and an answer can show or hide a section. One Undo takes back your answer and everything the scripts changed. A script that fails is undone and your answer is kept. JavaScript and scripts on buttons still never run.

### Changed

- **Form fields filled in between two certificate signatures are named, not treated as suspicious** (#2719). If the first signer allowed filling in, the notice stays green: "Bo Chen filled in 2 fields before signing, as allowed." If the first signature does not say, the notice is neutral and says so. An answer that was already there and was changed still gets a yellow notice, and so does a field the first signer locked.
- **Marks that some signing software leaves in a file no longer cause a warning** (#2718), such as a new date in the document's properties or a read-only mark on the box just signed.

### Fixed

- **A form says when a formula fails after you fill a field** (#2689). Before, only a formula that failed as the form opened was reported, so a total could be blank or out of date without a word.
- **Hidden layers stay hidden when pages are copied** (#2720). Extracting, splitting, combining or inserting pages made layers visible that the original file had switched off. The new file now keeps those settings.
- **Saving keeps numbers exactly as they were** (#2721). A number read from the file was rounded to six decimals when it was saved, which changed very small ones.
- **Links between inserted pages still work.** When you insert several pages together, a link from one to another keeps its destination, and a font they share is copied once.
- **A reference to an object the file does not have stays empty after a save.** Before, it could end up pointing at something the save had added.
- **Saved files list the right generation number for each object.** Before, strict PDF readers could fail to find some objects.
- **Text and fonts compressed in one unusual way are now read.**
- **Encrypted PDFs that treat text, pages and attachments differently open correctly** (#2742). Titles, comments, pages or attachments came out garbled, and saving kept the damage. When only the attachments are protected, Excise asks for the password; without it the PDF opens for reading and can't be saved, so that the attachments aren't lost.

### Security

- **Bookmarks that point at each other no longer freeze Excise on opening** (#2741).
- **A small PDF can no longer use up the computer's memory with many compressed parts** (#2743). The content of one page, and the decoded parts kept for a document, have a total limit.
- **A page with a very long color formula no longer draws for minutes** (#2744).

## [3.25.0] - 2026-12-24

### Added

- **An open sticky note can be resized and moved** (#1647). Drag the corner at its bottom right to resize it; the size is saved in the PDF and can be undone. Drag the strip along its top to move the open note anywhere in the window, over the sidebar too, without moving the note on the page or changing the file. A note its author locked keeps its size.

### Changed

- **Undo goes back past a save** (#2617). After saving you can still take back earlier edits, past up to the last five saves. The document then counts as changed, and the next Save writes it without them. Redactions you applied cannot be undone, and saving still clears Redo.
- **Enter saves a copy** when the first Save asks whether to replace the file you opened (#2617), as it already did when closing. Replacing the original takes a click.
- **Apache PDFBox is credited** for the part of the JBIG2 decoder that follows its code, with its licence.
- **RC4, needed for old password-protected PDFs, now comes from BouncyCastle** instead of our own code.
- **A shorter View menu.** Zoom, Full Screen, Dark Pages and Sidebar stay at the top level. The rest is one level down, in Page Layout, Rotate View, Navigation, Sidebar Panes, Toolbars, and Annotations and Form Fields. Every command and keyboard shortcut is still there.
- **Lines are easier to draw.** Draw a line or an arrow by dragging, or by clicking its two ends. While you draw a polyline or a polygon, a line under the toolbar says how to finish: double-click or press Enter. Clicking the last point again works too, and a polygon also closes when you click its first corner.

### Removed

- **Excise no longer runs `mutool`** (#2686). If MuPDF's `mutool` was installed, the `excise` command line tool ran it on your PDF for a second opinion. Nothing Excise ships does that now; only its tests do.
  - `excise redact` does not compare its reading of the text with another program any more, and no longer warns when there is none. It can only remove text it can read, so open an important file in another PDF reader and search it for what you removed.
  - The options `--strict` and `--allow-low-confidence` of `excise redact`, and `--no-corroboration` of `excise unredact`, are gone. A script that still passes one stops with an error.
  - `excise unredact --mode residue` marks its candidates as an uncorroborated width estimate. With `mutool` installed it now lists more gaps, including ordinary wide spaces that are not redactions; without `mutool` the list is the same as before. In its JSON output, `metricSource` says `PositionTolerance` where it said `MutoolPositionTolerance`.

### Fixed

- **Copying a bulleted list beside another column** (#2675). A short list beside a column of text, or beside another list, now copies on its own and in order. Before, each line was mixed with the line beside it.
- **Find says when there is no text to search** (#2376). Searching a scan said "No matches", as if the word was not there. Now the find bar says that the document has no text to search, or how many of its pages have none.
- **Plans and other pages that show one photo in several places draw as fast as in 3.23** again.
- **Applying redactions in a long document is faster** (#2670). The checks and their warnings are the same.
- **Attachments you save are marked as downloaded** on macOS and Windows (#2683), so the system can warn you before a program that came inside a PDF runs.
- **Printing leaves out what does not appear on paper** (#2685). The copy sent to the print system no longer holds scripts, link targets, attachments, document details, bookmarks, or fields and comments that do not print. Fields meant only for paper still print. Layers that do not print, and covered text, are still in that copy.
- **More fax pages open correctly.** Fax pictures of the older Group 3 kind that pad their rows, or whose rows are blank and at least 1792 dots wide, could come out garbled or cut short.
- **Some tightly packed JBIG2 pictures are whole again.** Since 3.24.0, a picture whose encoder had left off the last bytes it could do without was drawn wrong.
- **A damaged TIFF gets the usual message** in three more cases, instead of an unexpected error.
- **A note that another program saved without a window size opens at the normal size** (#1647). Before, it opened about as small as its icon.
- **Turning a drawing tool off keeps what you drew.** An unfinished polyline or polygon used to disappear when you turned the tool off, picked another tool, turned the page or saved. Now it is finished and kept.
- **Check, Cross, Dot and Today's Date stop when you pick another tool.** They went on placing marks on every click until you pressed Esc. The Stamp button now shows while they are on.
- **No more gray and colored boxes over annotations.** They appeared while a drawing or editing tool was on, and stayed when annotations were hidden. A hidden annotation also no longer shows its text, its lock or its menu when you point at it.
- **A plain click no longer selects the nearest letter.** With Highlight on, a click on an empty part of the page used to mark a letter somewhere else.
- **A file changed between two certificate signatures no longer gets a green notice** (#2712). When somebody added to a signed file and a second person then signed it, the notice said only that both had signed. It is yellow now and says that the first person signed an earlier version. This includes form answers filled in between the signatures. When the second signer put a new signature box on the page, Excise asks you to check that it hides nothing.
- **A certificate that was not issued for signing documents, such as a website's, no longer confirms a signer** (#2713). The notice is yellow and says why.
- **Page pictures of encrypted PDFs are no longer kept on disk** (#2709). Excise keeps small pictures of the pages so the sidebar opens quickly, and did so for password-protected files too. For other files, the pictures of earlier versions are deleted when the file is opened, saved or replaced by a redacted copy. The pictures kept by earlier versions of Excise are deleted once.
- **The question before a link opens names the site** (#2710). It says so when the name has letters from another alphabet, which can look like another site's name, and when the part before an @ is not the site. Pointing at such a link shows the site too.
- **Printing on Linux and showing a file in its folder start only installed programs** (#2708). Before, a program with the same name in the folder Excise was started from could run instead.
- **A picture that a PDF labels as JPEG is drawn only if it is one** (#2711). A picture in another format under that label is reported and not drawn.

## [3.24.2] - 2026-12-24

### Fixed

- **Saving no longer damages some black-and-white scans** (#2691). In scans whose pages share one JBIG2 symbol table, as many scanners write them, a saved file lost that table. Its pages then came out blank or with parts missing, in every PDF reader and without a warning. The same happened when such pages were put into another PDF. Other pictures are not affected. **If you edited and saved a scan with an earlier version, open the saved file and look at every page.** A damaged file cannot be repaired, so keep the original scan and make the changes again from it.

## [3.24.1] - 2026-12-24

### Fixed

- **Redaction with closed or rounded gaps.** With one of these spacing settings and several marks on one line, some marked text could stay in the file. All of it is removed now, and the report warns if any marked letter is left. If you redacted a file with these settings in an earlier version, check it.
- **Black boxes, typed text, Bates numbers and watermarks land where they belong** on pages whose own content leaves a scale or a flip switched on, such as PDFs printed from Chrome.
- **Save Flattened Copy shows a form the way you saw it.** Long answers are made smaller instead of cut off, a field shown in several places is drawn in each, and right-aligned and centred answers stay so. Hidden fields are not drawn and passwords appear as asterisks. If you flattened a form with hidden fields or passwords in an earlier version, check the copy.
- **Changes made while Apply Redactions is running are kept.** The redacted copy is still written, your document stays open with your changes and marks, and a message says the copy does not have them.
- **A certificate signature covers what you see.** If the document was edited while you were signing, or another program changed the file since you opened it, Excise says so and does not sign.
- **A signed copy cannot replace the original on macOS** when the two names differ only in capital letters.
- **An undo or redo that fails says so**, and stays available to try again.
- **Forms with XFA data:** saving now lists the answers whose XFA copy could not be updated, as the notice on the form says.
- The redaction report describes the gaps the way your spacing setting left them, and a form field that could not be added gives a message.

## [3.24.0] - 2026-12-23

### Added

- **Choose which matches of a search to redact** (#2568). Search for a name and press Mark All for Redaction in the results, also in the Redaction menu. Excise lists every match with its page and the words around it: the arrow keys move from one to the next and the page follows, and Space unticks one to leave. Below the list are the things to check yourself, such as pages with pictures, whose text is not searched. Mark puts dashed boxes on the pages and one entry in Pending Redactions, "Smith (13)", to remove whole or one at a time. Right-click a single result to mark only that one. Nothing is removed until you apply.
- **Redact a searched name by name, with a report of what happened** (#2569). Apply Redactions removes the matches you marked and leaves the ones you did not, together with any areas you drew, in one new file. The report says for each name how many matches were removed, how many you left and on which pages, and any it could not remove. It also says when pages have pictures, whose text was not searched, and when text you added on a page still holds the name.
- **Move around the window with the keyboard** (#2465). F6 goes to the next area (toolbar, sidebar, page, search results, find bar) and Shift+F6 to the one before. The toolbar is one Tab stop instead of about 14: Tab goes past it and the left and right arrows move along it. Closing the find bar puts the focus back on the page.
- **A user guide** (#2467). Help > Excise Help (F1) opens it in a window of its own, sorted by task: read, find, fill in a form, sign, comment, organize pages, redact, protect, print. It has a search, shows the shortcuts of your computer, and is part of the app, so it works without the internet. Before, Help opened a file for programmers, or a web page.
- **Copy a page as an image** (#2327). Edit > Copy Page as Image puts a picture of the page on the clipboard, to paste into a letter or a slide. Edit > Copy Area as Image does the same for the part you drag over. Both are in the page's right-click menu. The picture has no text behind it, areas marked for redaction are black in it, and it is turned the way you see the page.
- **Turn the view without changing the document** (#2324). View > Rotate View (Not Saved) turns every page a quarter left or right, for reading a sideways scan (Ctrl+Shift+L and Ctrl+Shift+R, ⇧⌘L and ⇧⌘R). There is nothing to save, and the next document opens upright. While you mark redactions, design a form, type on the page or place a signature, the page is shown the way it is saved. The commands that do change the document are now called Rotate Page.
- **Add a certificate signature to a signed file** (#2592, #2560). Sign with Certificate used to refuse a file that somebody had already signed. Now it adds yours to the end of the file and leaves the rest as it was, so the earlier signatures stay valid. When an earlier signer locked the file, or allowed no new signatures, Excise says who did before it asks for your certificate.
- **Fill in a signed form** (#2593). When answers are the only thing you changed in a signed form, Save adds them to the end of the file, so the signatures stay valid and there is no warning. Sign with Certificate adds unsaved answers together with your signature. A field that a signer locked keeps its answer, and Excise says who locked it. Other changes still break the signatures; the warning now names them.
- **Choose where a certificate signature goes and how it looks** (#2557). Sign with Certificate opens a window with a preview: your name and the date, those beside your signature picture, or nothing on the page. Then click where it goes, drag it or resize it. Reason and location are optional and start empty; before, every signature said "Approved in excise". Names in any alphabet are drawn properly, and the signature is upright on a turned page. The signed copy opens when it is saved, and the file you signed is never overwritten. With unsaved changes, Excise offers to save them first.
- **Sign with a certificate installed on your computer** (#2559, #2591). Sign with Certificate lists the certificates in the Windows certificate store or the macOS keychain, with who issued them and when they expire, so you no longer need a certificate file. The key stays where it is and is never copied, so certificates that an office installs without letting you export them work too. Certificates that cannot sign are left out, and Excise says why. Choose File is still there, and the one you used last is selected.
- **A notice when a file is signed with a certificate** (#2558). It says who signed, whether the file has changed or been added to since, and whether your computer recognises who issued the certificate. The check runs in the background after the first page appears, also on large files, and never uses the network. Details opens the new Certificate Signatures window: each signature with its result, date and reason, Go to Signature, and Open Signed Version, which shows the file as it was when that person signed. Tools > Verify Digital Signatures is now Check Certificate Signatures and opens the same window.
- **Place your signature with a click** (#2586, #2587). Annotate > Place My Signature, also in the page's right-click menu and the annotation toolbar. The first time, draw it, type your name in a handwriting font, or import a picture, whose white paper is removed. After that it goes straight to the page: the signature follows the pointer, a click puts it down, and it can be dragged, resized by a corner and undone. Place My Initials does the same for initials; Signatures... lists the saved ones to place, rename, delete, add to or mark as the usual one. Right-click a placed signature and choose Move or Resize to change it later. A click on a form's empty signature box offers your signature or a certificate. Signatures are saved in your user account, in a folder other accounts cannot open, and are never sent anywhere. They are pictures, not certificate signatures.
- **Check marks and today's date** (#2588), for forms that are only a picture or a plain page. Annotate > Stamp, also on the annotation toolbar, has Check, Cross, Dot and Today's Date. Each click on the page places one, until Escape; drag a corner to change the size, and the next ones keep it while Excise is open. The date is written the way your computer writes short dates.
- **Open in New Tab** (#2457). File > Open in New Tab (Ctrl+T, ⌘T) opens a document as a tab of the current window, whatever Preferences says. Before, a window with one document had no button or menu item for that.
- **Your own bookmarks** (#2379). View > Bookmark This Page (Ctrl+D, ⌘D) marks the current page, and again removes the mark. Bookmarks appear in a sidebar pane of their own once there is one: click to go there (Go Back returns), F2 or a double click to name it, Delete to remove it. Excise keeps them on your computer for each file and never writes them into the PDF, so a signed or read-only document can be bookmarked. They follow their pages when pages are moved or removed, and a saved copy takes them along. The document's own table of contents is still the Outline pane, which has a new icon because the bookmark one now means this.
- **Full screen** (#2316). View > Full Screen (F11, ⌃⌘F on macOS) shows only the page. The left and right arrows turn pages there too, and Esc leaves. Zoom and page layout stay as they were, so Fit Page fits the whole screen. Closing Excise in full screen no longer saves the screen's size as the window's.
- **Dark pages** (#2316). View > Dark Pages shows pages as light text on dark, for reading at night, in either theme. Photos keep their own colours (#2615); scans, and pictures on white paper such as logos and signatures, turn dark with the page. Only the screen changes: printing, exports and the file keep the document's colours, and Redaction Mode shows the page as it will be saved. Excise remembers the choice.
- **Insert a blank page** (#2375). Document > Insert Blank Page > Before This Page or After This Page, also in the thumbnails' right-click menu, adds an empty page the size of the page beside it. It is one undo step.
- **Move Pages To** (#2597). In the Document menu and the thumbnails' right-click menu: type a page number to move the selected pages, or the current page, before or after it, or choose the start or the end. It is one undo step.
- **A message with Undo after moving or adding pages** (#2598), such as "Page 3 moved after page 7" or "4 pages added at the end". It goes away by itself, or as soon as you change something else.
- **Open the file you just made** (#2603). The message after Extract Pages, Combine Files, and saving a protected, unprotected or unrestricted copy has an Open button.
- **Crop pages** (#2375). Document > Crop Pages, then drag a box around the part to keep: the rest of the page dims while you drag. A short dialog asks whether to crop this page, the selected pages or every page. Cropping sets the page's CropBox (ISO 32000-2 §14.11.2), so it hides the margins and does not remove them; the dialog says so and points to Redact. It is one undo step.
- **Make a PDF from images** (#2375). Document > Combine Files into PDF and Insert Pages take JPEG, PNG, TIFF, BMP, GIF and WebP pictures as well as PDFs, one page for each picture or TIFF page. A picture that states its resolution keeps its real size. A JPEG is stored as it is, without a second loss of quality, but its camera data, including any GPS position, is left out.
- **Open pictures and TIFF scans** (#2380). JPEG, PNG, TIFF, BMP, GIF and WebP files open like a PDF, from File > Open, a drop on the window or the command line; a TIFF fax or scan shows every page. The picture is never written to: File > Save as PDF asks for a new file. Fax pages keep their Group 4 compression, so a scan does not grow when it becomes a PDF.
- **Drop files between the thumbnails** (#2462). Dragging PDFs or pictures over the thumbnail strip shows a line where they will go, and dropping them inserts their pages there, as one undo step. Dropping them elsewhere still opens them, except one picture dropped on a page, which asks.
- **Drop a picture on a page** (#2462). A menu asks what to do with it: Add Picture Here, Place as Signature, Add as Watermark, or Open as New Document, which is what a drop did before. A picture you add can be moved and resized before you press Enter. A watermark goes on top of the pages or behind them.
- **Drag selected text to another app** (#2462) that accepts dropped text. It is a copy, so the PDF keeps its words, and a document that does not allow copying does not allow this either.
- **Copied text keeps its formatting** (#2621): bold, italic, fonts, sizes, and web and mail links, with the lines of a paragraph joined where they clearly wrapped. Apps that take only plain text get the same text as before.
- **Drag pages out of the thumbnails** (#2462). Dragging a page, or several selected ones, out of the strip carries them as a PDF: drop it on a folder, in another app, or between the thumbnails of another Excise window. The document keeps its pages. Dragging one of several selected thumbnails inside the strip now moves them all together, as one undo step.
- **A Comments pane** (#2372). View > Comments, or the speech-bubble button above the sidebar, lists the document's notes, highlights, shapes and other comments with their author, date, page and text, and replies under the comment they answer. Choosing one goes to it and marks it on the page. The list can be filtered by any word, author, type or page (`page 3`), sorted by page or newest first, and copied as text for an e-mail. Below the list you can reply to the chosen comment or set its status (Accepted, Rejected, Cancelled, Completed); both are saved the way ISO 32000-2 §12.5.6 describes, so other readers show them, and each is one undo step. The button appears only when a document has comments.
- **Copy History is back, as a sidebar pane** (#2540). View > Copy History, off by default, lists the last 20 texts you copied from the open document, newest first, with their page and time. Copy Again puts one back on the clipboard and Clear empties the list. The list is kept in memory only: it is never saved to disk, and it is cleared when the document closes. Once opened, the pane also has a button above the sidebar.
- **Your name on comments** (#2509). Preferences has "Author name for comments". It is empty by default, and then no author is written; Excise never fills it in from the computer's user name.
- **Forms add up and format their numbers, dates and phone numbers** (#2369). Filling a field now updates the form's totals at once (sum, product, average, smallest, largest), shows amounts, percentages, dates, times, ZIP codes, phone and Social Security numbers in the form's format, and refuses a value outside the range the form allows. Undo and Redo carry the totals along, and the saved page shows the formatted text. `excise fill-form` does the same. Excise reads Acrobat's standard form functions and works them out itself; no JavaScript runs. A form that uses any other script opens with a banner naming the totals that won't update by themselves. Totals written in Acrobat's simplified field notation (`Subtotal * 0.08 - Discount`) are calculated too (#2538).
- **A start screen with your recent files** (#2547). With no document open, the window offers Open File and your last six files, each with its folder. It shows names only and reads none of the files.
- **Reduce motion** (#2546). Tool strips, toolbars, the find bar, banners and the start screen now fade in over 0.15 seconds. Preferences > Reduce motion turns every fade off.
- **Translucent sidebar** (#2545), a preference that is off by default, on macOS and Windows 11. The desktop shows softly through the sidebar; the rest of the window stays solid.

### Changed

- **Save Flattened Copy fixes signatures in place too** (#2589). File > Save Flattened Form Copy is now Save Flattened Copy, offered when the document has form fields or a placed signature. In the copy they are part of the page and can no longer be picked up and moved; other stamps and comments stay as they are. Your document stays open, unchanged, and a message offers to open the copy. Before, the copy replaced it in the window. The copy can still be edited, so this is not a protection. To sign it with a certificate as well, open the copy and do that last.
- **Sign Document is now Sign with Certificate** (#2587), so it is not mistaken for placing a picture of a signature.
- **Save writes to the file you opened** (#2599). It used to go to Save As every time, to protect the original. Now the first Save of a document asks whether to replace the original or save a copy, and later saves do not ask until you open it again. Redactions still go to a new file, and a picture opened as a PDF is never written over. The button reads Save instead of Save a Copy, Save Filled Copy or Save Annotated Copy.
- **One question when you close an edited file** (#2614), or quit or open another file, or sign it with a certificate: Replace Original, Save a Copy, Don't Save or Cancel. Excise used to ask whether to save and then, right after, whether to replace the original. Pressing Enter saves a copy, so the original is only replaced when you choose that.
- **Save asks when marked areas are not redacted yet** (#2617). A file you made with Save As used to be saved with the marked text still in it, and a warning came afterwards. Now Save, Save As and closing ask first: Apply Redactions, Save Anyway or Cancel. Closing after Save Anyway no longer stops because of the marks.
- **Areas marked for redaction still count after a save** (#2617). If you marked areas, saved the file and then chose Apply Redactions, the marked text stayed in the new file. If you printed instead, it was on the printout. Now the text is removed in both cases. If you redacted a file this way in an earlier version, check it.
- **New files never replace the document you have open** (#2617). Extract Pages, Combine Files, protecting, removing a password or restrictions, and Apply Redactions ask for another name if you pick the open document's own. Combine Files also refuses the names of the files being combined.
- **One kind of tab on macOS** (#2457). Excise no longer uses the system's window tabs as well as its own, and so no longer follows "Prefer tabs when opening documents" in System Settings; Preferences > Open documents in decides. Window > Show Previous/Next Window Tab are gone, and Move Tab to New Window and Merge All Windows now act on Excise's tabs, as on Windows and Linux.
- **The toolbar is the title bar on macOS** (#2544). The document's name sits in the toolbar beside the window buttons, so the page gets the row the title bar used. Drag the window by the name or any empty part of the toolbar; a double click there zooms it.
- **Pages have a soft shadow** (#2548), in both page views.
- **Banners pop over the page and no longer push it down.** The form, XFA, attachments and repair banners cover the top of the page until closed. Their icons are coloured again (green, yellow or red), the text lines up with the icon, and long messages have room between lines. The redaction warning in Preferences is the same kind of banner.
- **Excise uses Avalonia's own Fluent 2 theme** (#2392) in place of the FluentAvalonia library, so two fewer libraries ship with the app. Buttons, menus, lists and dialogs look much as before; ordinary buttons are now the theme's own, side-pane text is one size, and Keyboard Shortcuts opens in a normal dialog window.
- **A cleaner toolbar with clearer icons** (#2535). Buttons have no box around them until you point at one or turn it on. Highlight, Annotate and Freehand no longer share a pencil, Undo and Rotate no longer look alike, Redact is a line of text with a word blacked out, and Type is now Add Text. A small arrow marks the buttons that open more controls. The icons are drawn the same on every computer; most come from Microsoft's Fluent System Icons (MIT, see `LICENSES.md`).
- **Neutral grey window colours** (#2535) replace the beige in the light theme and the brown tint in the dark one.
- **Document Security uses plain words** (#2461, #2490). The encryption algorithm list is gone: a protected copy is always AES-256, as it was by default. `excise encrypt --algorithm aes128` still writes AES-128 for very old readers. Messages say "password to open" instead of "user password".
- **Replies no longer draw their own icon on the page** (#2372). A reply to a comment is shown with the comment in the Comments pane, as ISO 32000-2 Table 172 asks; before, each reply drew a second note icon on top of the first.
- **Deleting a comment deletes its replies** (#2372), and Undo brings them all back.
- **Commands that cannot run are disabled and say why, instead of opening a message box** (#2459). The strip under the toolbar, the Redaction menu, the sidebar and the status bar now all offer the same Apply Redactions, which applies every marked area and is disabled until one is marked; the strip's old Apply Redaction button did nothing after an ordinary drag, because drawing an area already marks it. Pointing at a disabled command shows the reason, for example "There are no form fields to flatten." A shortcut for a command that cannot run, such as Ctrl+P with nothing open, does nothing.
- **Search options are in a menu, not a second row of checkboxes** (#2460). Options at the end of the search box holds all seven, with the same defaults; its label says how many you changed. Word forms and Regex are now Also match word forms and Regular expression, and the options that do not apply to a regular expression are disabled while it is on.
- **New files ask about areas still marked for redaction** (#2561, #2565, #2566). Extract Pages, Split, protected, unprotected and unrestricted copies, Save Flattened Form Copy and image exports used to write the text under a mark into the new file. They now ask first: Redact in the New File, Keep Marked Content or Cancel. The open document is not changed. Combine Files says how many areas are still marked, and pages with marks cannot be dragged out of the window; they can still be moved within it.
- **Dragging thumbnails shows where the pages will go** (#2596). A line marks the gap, holding the pointer near the top or bottom edge scrolls the strip, and Esc cancels. A page dropped on the upper half of another goes before it, on the lower half after it. A click that slips a little is still a click and no longer moves the page.

### Fixed

- **Text selected across pages can be copied** (#2618). Copy did nothing unless Select Text Mode was on.
- **Copying from one column leaves out the column beside it** (#2619) on more pages, such as those with narrow gaps between columns or a header across them.
- **Copying keeps the hyphen of a compound word at the end of a line** (#2620): "attorney-client" no longer becomes "attorneyclient".
- **Scanned pages and cut-out pictures stay clear when zoomed out** (#2594). Letters broke up, thin lines disappeared and logos had jagged edges in files that store them behind a mask.
- **Some filled XFA forms no longer open empty** (#1824). When an answer held a bare "&", none of the answers were shown.
- **A slow regular-expression search stops** and says the pattern took too long, instead of hanging the search.
- **Filling in forms: typing and moving around** (#2634, #2635, #2637, #2639). Tab from the last field of a page goes to the next page that has one, and Shift+Tab back; it used to end up in the toolbar. After an entry that lays a dynamic XFA form out again, the field you are in stays on screen. Arrow keys in a field no longer turn the page. A drop-down whose form allows other answers takes typing.
- **Numbers and dates in XFA forms** (#2622, #2636, #2638). You can type them the way the form shows them, such as 1,234.50, 1 234,50 or 31/12/2026, and Excise stores what you meant. Something that can be read two ways is refused with an example instead of being stored as another number. Forms that mix two XFA template versions are read in full.
- **A form that can't be completed in Excise says so** (#2640). When an XFA form adds sections with JavaScript as it opens, which Excise doesn't run, or keeps nearly all of its fields locked, the notice says that and points to Adobe Acrobat Reader; it used to say "You can fill its fields here".
- **More XFA fields keep what you type** (#2631): rich-text fields saved without the usual XHTML namespace, and fields bound to a numbered row that does not exist yet.
- **Plainer messages in XFA forms** (#2641). A refused value names the field by its caption, and tooltips say why a field is locked in ordinary words. The log keeps the details.
- **Damaged files no longer hang Excise, crash it or use up its memory** (#2646 to #2653). A damaged file can state sizes and links that are far too large or that never end. Excise now stops at limits well above real documents, and reports a redaction it cannot finish safely instead of saving it.
- **The temporary file of a save is private** (#2654). While Excise saves over a document on macOS or Linux, the file it writes next to it can be read only by you.
- **Redaction reaches more places in the file** (#2655, #2657, #2658, #2659, #2660, #2662). Attached files listed more than once, details stored with single pages and pictures, form lists with several choices, formatted text in forms and comments, more kinds of accessibility text, and attachments you keep are now cleaned or reported. A redacted copy also gets a file ID of its own.
- **Redaction says more about what it did not check** (#2656, #2661). The report names the pages that still use a picture or form you redacted elsewhere, and lists bookmarks, comments and layer names that an area cannot be compared with. When a marked area was not redacted, the window after Apply Redactions starts with that and is no longer titled "Success".
- **XFA forms look much closer to Adobe's** (#2623, #2624, #2625, #2626, #2627, #2628, #2642). Columns and tables go where the form puts them, first words, bullets and tabbed text are no longer cut off, and text uses the fonts the form carries, so labels no longer run into the boxes below them.
- **Headings and labels in XFA forms are no longer cut off** (#2668), as on IRS Form 941. Text that a form sets narrower than usual is drawn that way, and a label in a font the form doesn't carry is narrowed a little when it would not fit its box.
- **Typing in a large XFA form no longer pauses for seconds after each entry** (#2629), and long forms with a picture on every page open much faster (#2630). When a form still takes too long, the notice says so instead of saying that Excise can't display this kind of form.
- **Radio button choices with accented letters** (#2632), such as "employés", are read as text and can be chosen in XFA and ordinary forms.
- **Hindi words in LibreOffice and Typst files are found, copied and redacted whole** (#2607). These files give the word's real spelling as `/ActualText` beside glyphs that spell it differently, and Excise read only the glyphs. Search, copy and redaction now use both.
- **Hebrew and Arabic phrases are found and redacted in files that draw no spaces** (#2607), such as those LaTeX makes. A single word was found, but a term of two or more words, such as a full name, gave no match. The space after a comma or semicolon is no longer lost in these files, and commas and full stops are read where they stand on the page in LibreOffice and Typst files, not at the end or the start of the line.
- **Hebrew and Arabic phrases that run over to the next line are removed** (#2608). Only a next line that starts at the left was recognised, so such a phrase stayed in the file, with a warning.
- **Short Hebrew and Arabic words are taken from the right place** (#2609). In files made by Typst, a word such as לא or لا could stay while letters of another word went, sometimes without a warning.
- **Lines with a glyph the font lacks read in the right order** (#2608) in Hebrew and Arabic files made by XeLaTeX.
- **Find highlights the right words** (#2612) when a phrase runs over to the next line, on both lines, and when it is in Hebrew or Arabic. Before, the highlight lay over the words before the phrase, or only over the gap between its words.
- **Find no longer misses Hebrew and Arabic phrases that run over to the next line** (#2613) in files that draw parts of a line out of order, such as those LibreOffice, Typst and XeLaTeX make.
- **Arabic words with a joined lam-alef (لا) are removed** (#2607) in files that draw the line from left to right, as LibreOffice and Typst do. Excise found such a word but could not take it out, and warned that it was still there.
- **A damaged file no longer keeps a redacted word without a warning** (#2572, #2573, #2574, #2575). Excise reads past more kinds of damage and removes what it finds there. What it cannot remove, or cannot read, is named in the redaction report, and the result is not called clean.
- **Redaction clears more fonts of the characters it removed** (#2167). An embedded font can still hold the shapes of letters that only the redacted text used. Excise now also clears fonts with a `/CIDToGIDMap` stream, Type3 fonts, and TrueType fonts with `meta`, `STAT` or bitmap tables, which it used to leave alone and report. CFF fonts with subroutines are still reported.
- **Redacting a page with thousands of wide gaps between words is about three times faster** (#2576), with the same matches and the same report.
- **Redaction removes the metadata inside JPEG and JPEG 2000 pictures** (#1689, #2610): camera data, the place a photo was taken, captions and comments. The picture itself is not changed. Before, only the metadata of the document was removed. A picture whose data is damaged is reported.
- **A comparison with published attacks on redaction** (#1689), in `docs/REDACTION_BASELINE.md`: what Excise does, does not do and cannot do about each, with a measurement of what the gap left by a removed word gives away.
- **Enter in the search box goes to the next match** (#2600), and Shift+Enter to the previous one. Enter used to search again and return to the first match.
- **Highlight uses text you already selected** (#2601), and so do Underline, Strikethrough and Squiggly. Choosing one used to only turn the tool on, and the text had to be selected again. With nothing selected the tool still turns on.
- **Adding a row to an XFA form shows the new row** (#2553). The page scrolls to it, where before the row could be added out of view, and the Form rows panel no longer covers it: the panel folds up when the window has no room for both. Clicking a row's name in the Form rows panel goes to that row.
- **A page's thumbnail is no longer drawn twice** (#2552) after going to a page further down the document.
- **Tooltips no longer stay on screen** (#2555). One hides when you press a key or switch windows, and after ten seconds.
- **On a Mac in full screen, the system title bar no longer covers the toolbar** (#2554). The toolbar moves down while the menu bar is showing, and stays put while the pointer is on it.
- **Checking a signature no longer uses the network** (#2556). When a signing certificate's issuer was missing, the system could fetch it from an address written in the PDF. Such a signature is now reported as not trusted.
- **Signatures inside a group of form fields are checked** (#2590). They were left out of the signature list.
- **Cancelling a quit part-way keeps every document's edits marked unsaved.** With several edited documents open, Don't Save on one and then Cancel on the next left the first one's edits uncounted, and the next quit closed it without asking.
- **Cancelling the Open window no longer loses track of unsaved edits** (#2551). After Discard and then Cancel, Excise treated the edits as saved and closed without asking.
- **A redaction mark takes its words from the open document** (#2562), not from the file on disk, so it sees form answers and other edits not yet saved.
- **Typed text that is not yet saved is included in new files** (#2565, #2566), such as extracted pages, protected copies and image exports. Printing includes text you are still typing (#2561).
- **Damaged JPEG images can no longer hold Excise up** (#2579, #2582). An image with more than 100 scans is refused and reported, a long decode stops when the page or document is closed, and the memory estimate for progressive images counts what the decoder really uses.
- **No more wrong pictures from two rare kinds of JPEG** (#2580). Progressive JPEGs with restart markers, and unusual chroma subsampling, decoded to a garbled picture for some colour spaces. They are now drawn correctly, and Reduce File Size can shrink them. It leaves any damaged JPEG as it is.
- **Very bright or dark spots in damaged JPEGs no longer flip** (#2585). A sample past white could come out black in CMYK, Separation, DeviceN and Indexed images.
- **Incomplete progressive JPEGs show the part they have** (#2581) in CMYK, Separation and DeviceN images, instead of nothing.
- **Signing a field that locks other fields** (#2616). Some forms have a signature field that locks answers once it is signed. Excise left that lock out of the signature, and Adobe Acrobat then called the signature invalid. Excise now writes it, as the PDF standard asks, and makes the locked fields read-only, so other programs do not offer to change them. Point at a locked field to see who signed.
- **Good elliptic-curve signatures made in Acrobat are no longer called broken** (#2644). When Excise cannot check a signature, it now says that, and says the file changed only when it did.
- **Split Document asks before replacing files** (#2617) that already have the names it uses in the chosen folder.
- **Exporting all pages as images no longer replaces files without asking** (#2602). The images are named after the document, `report_page001.png`, and Excise asks before replacing any already in the folder. It now says how many pages were exported, or what went wrong.
- **Thin rules and borders no longer fade when a page is drawn small** (#2595). Underlines, table rules, checkboxes and frames thinner than a pixel stay visible, as in other readers.
- **Tiny damaged images no longer cost seconds or a gigabyte** (#2577, #2578). A JBIG2 region stops where its data ends, and a huge JPEG 2000 image with almost no data is refused before memory is reserved.
- **Redaction reaches text it missed in damaged or merged files.** A redacted word could stay in a form field that the document's form list does not name, which merging or extracting pages leaves behind; in the choices or button caption of a field that no page shows; in a bookmark or structure element that only a damaged link reaches; in the preview copy macOS Preview stores with an annotation; in hidden document metadata that a damaged file files under the wrong name; and in an object whose number the file's own table gets wrong. All were saved without a warning. Found by fuzzing (#2120).
- **Damaged files no longer crash or hang Excise in the ways fuzzing found** (#2117, #2118, #2119, #2297). A pattern, soft mask or object stream that contains itself ended the program. Damaged JBIG2 and JPEG 2000 images, fonts, character maps and sampled functions could decode without end or ask for gigabytes of memory. One bad number, colour profile or form packet could cost the page or stop a redaction.
- **Older encrypted files that declare a key longer than 128 bits open** (#2119), instead of failing with an internal error.
- **Redaction cleans Type 1C embedded fonts** (#2167). When a redacted word used a letter nothing else on the pages draws, the letter's shape and name stayed in a Type 1C font such as the IRS W-9's, and the report said so. They are now deleted from the font. Fonts with shared outline fragments (subroutines) are still left whole and reported.
- **Redaction no longer copies text when two parts of a page draw each other** (#2272). Forms that draw each other in a loop were copied up to 16 times and the originals stayed in the file with the text. The loop now ends where PDF readers end it, and the originals are removed.
- **Shrunken pictures are sharper** (#2529). A picture drawn smaller than its own size was resampled twice, which softened its edges and could shift it by half a pixel. It is now shrunk once, to the exact pixels it covers.
- **CMYK overprint stays inside its clip** (#2273). Overprinted or blended CMYK colour could paint outside the area a page limits it to.
- **Form boxes follow a zoom at once** in continuous view (#2309). They stayed at the old zoom for a moment.
- **Embedded fonts with damaged hint data are used on macOS** (#1937), instead of a substitute font with different letter shapes.
- **Answers in an XFA form stay with their question** (#2030). When several questions of a form share a name, as four yes/no choices on page 3 of an HSBC form do, answering the third alone saved the answer under the first, and answering the first then replaced it.
- **Every radio button in a form can be clicked** (#2030). A group had one drop-down, over its first button, and the others did nothing. Each button now takes the mouse, Tab and Space where the page draws it, and screen readers hear its label.
- **Save no longer rewrites an original that has no changes** (#2030). It replaced the file, and took off its signature or certification, when a form had refused the only value typed. Excise now says there are no changes to save.
- **Pages at the end of a document no longer show white** when it opens after one with shorter pages. The scroll bar ended too early, and the page number shown was an earlier page's. This was not limited to forms.
- **XFA forms show their logos and TIFF pictures** (#1824). Pictures saved by Adobe's form designer were left out because of a zero in their header. List arrows are no longer drawn twice, and fields without comments lose their green tint.
- **Select All with the cursor in a field selects that field's text** (#2030), not the page's.
- **Outline titles no longer end in `[U+0000]`** (#1824), as those of XFA forms did.
- **Packages bundle .NET 10.0.16**, Microsoft's December 2026 security release, instead of 10.0.15. None of its fixes is known to be reachable from a PDF.
- **Inserting pages from a password-protected PDF asks for its password** (#2462), as Combine Files does. It failed with an error before.
- **Fields a form hides no longer show a box** (#2539). A form can keep helper values in hidden fields; Excise put an input box over the page for each. The fields still take part in the form's totals.
- **Group 3 fax images draw when their data starts with an end-of-line code** (#2380), as most Group 3 data does, and when each row starts on a byte (`/EncodedByteAlign`), as ISO 32000-2 §7.4.6 describes. The one-dimensional decoder stopped at the first and shifted the rows of the second.
- **Redacting a formatted form value removes the stored one too** (#2369). A form can show `(202) 555-0143` and store `2025550143`. Redacting the text on the page left the stored number in the file, and the report did not say so; it is now removed and reported.
- **Redacting an XFA value as the form stores it no longer reads as clean while the page still shows it** (#2277). An XFA form can store `4321.5` and show `$4,321.50`. Redacting `4321.5` removed the stored value and reported a clean result with the amount still on the page. The report now names the field and page, so you can redact the text as shown. The hash of the form data that Excise keeps in a laid-out copy is also removed, by area redaction too, because a guess at a removed value could be checked against it.
- **Text still being typed in a form field is saved, and counted before closing** (#2284). Closing, quitting or saving while the caret was in a field left that text out: the question before quitting counted one edit too few, closing with only that edit asked nothing and lost it, and Save from the menu wrote the file without it.
- **Screen readers hear the whole page when part of it has replacement text** (#2468). One tagged span with `/ActualText` (ISO 32000-2 §14.9.4), such as a repaired ligature or a word hyphenated over two lines, made the page's text read as that span alone. Each replacement now stands where its own glyphs are, and every other line is read. Replacement text for something drawn without text is still read on its own.

## [3.23.1] - 2026-12-22

### Fixed

- **Every package carries the licence notices of everything in it** (#2536). A `licenses` folder now ships in the macOS app, the Windows installer and zip, and the Linux packages. It holds the licence and notice texts for each library at the version shipped, and for the code inside Skia, HarfBuzz, Avalonia and the .NET runtime. Until now no package had those inner notices, and the macOS app and the Windows installer had none as files.
- **Help > About lists everything Excise ships, with the real license texts** (#2536). It now covers the .NET runtime, the command-line tool's library, and the fonts and tables copied into Excise. Many packages showed a standard license with a guessed copyright line; each now shows the text from its own source.
- **A filled form shows each value once** (#2537). Reopening a filled form drew every field's text twice, slightly offset: once by the page and once by the box over it. The page now draws it, in the form's own font, alignment and digit cells, and is drawn again after each edit; the box draws the text only while you type in it, or where the page draws none.
- **Right-click menus open again** (#2445). The menus on the page, thumbnails, document tabs and other sidebar lists had no size in the packaged app, so on macOS nothing appeared and on Linux an empty box did.

## [3.23.0] - 2026-12-21

### Added

- **Lock and unlock annotations** (#2508). Hovering an annotation shows a small lock on its corner: open when it is unlocked, closed when its author locked it. Click the lock, or choose Lock Annotation or Unlock Annotation from its right-click menu, to switch. A locked annotation (ISO 32000-2 §12.5.3 Locked and LockedContents) cannot be moved, edited or deleted until it is unlocked. Locking and unlocking are each one undo step and are saved with the file.
- **Document Properties** (#2498). File > Document Properties… shows the title, author, subject and keywords, which can be edited, and the creating application, PDF producer, created and modified dates, PDF version, page count, page size (named when it is Letter, Legal or A3 to A5), file size, security and restrictions. An edit is one undo step and is written by the next save. When the file has an XMP metadata packet, its title, creator, description, keywords and modify date are updated to match (#2501), so readers that prefer XMP show the new values; a file without one gets none.
- **Combine Documents shows the files before saving** (#2489). After the files are picked, a list shows them in the order they will be combined, with Move Up and Move Down (Alt+Up, Alt+Down), Remove, Add Files, and a button that adds the open document. Combine needs two files.
- **Insert Pages can bring in some pages** (#2488). The Insert Pages dialog asks which pages of the source to insert, all of them or a list such as `1-3, 7` (inserted in the order typed), as well as where they go.
- **Recent documents in the macOS Dock menu** (#2476). Right-clicking Excise in the Dock lists the recent documents, as Preview does; choosing one opens it the way a Finder open does.
- **Zoom presets in the toolbar** (#2322). The zoom percentage is now a menu: Fit Width, Fit Page, Actual Size, and 50% to 400%.
- **A page box you can type in, with page labels** (#2315). The status bar shows the current page in a box with the page count. Type a page number or a page label, such as `iv` in a book's front matter, and press Enter; Escape puts the current page back. Documents with page labels (ISO 32000-2 §12.4.2) show the label and the position, for example `iv (4 of 220)`. View > Go to Page (Ctrl+G; Cmd+Option+G on macOS, where Cmd+G is Find Next) puts the caret in the box.
- **Go Back and Go Forward** (#2314). After following a link, an outline entry or a typed page, View > Go Back (Alt+Left; Cmd+[ on macOS) returns to the page you left, and Go Forward (Alt+Right; Cmd+]) undoes it. Paging and scrolling are not recorded. The history is cleared when the document or its page count changes.
- **An Attachments button in the toolbar, and File > Export** (#2321). A paperclip button beside Outline and Thumbnails shows or hides the Attachments pane. Export Current Page as Image (Ctrl+E) and Export All Pages as Images moved from the Document menu to File > Export.
- **Two-page view** (#2313). View > Two Pages shows pages side by side, 1|2, 3|4, in the continuous view, and turns continuous scrolling on if it was off. View > Show Cover Page Alone puts page 1 by itself on the right, as a book's cover, so the spreads pair 2|3, 4|5. Fit Width and Fit Page fit both pages. Both choices are remembered. Editing tools still switch to the single-page view.
- **Space and Shift+Space page down and up** (#2326), like PgDn and PgUp and as in every other reader. Space still types into a focused text box or form field.
- **Help > Keyboard Shortcuts lists the reading keys** (#2319): page box, Go Back and Go Forward, Space, zoom presets and dragging to select text.
- **Screen readers reach links and comments, and read the page line by line** (#2406, #2407). Each link on the page is a link to the screen reader, named from its `/Contents`, its tagged `/Link` text or the text under it, with its target as help text; activating it follows it exactly as a click does, through the same confirmation for external links. Each comment with text is read as "Comment by author: text", and follows Show Comments. The page text, which was one block, is one item per line in reading order. In a tagged PDF the heading, list and table elements stand where their lines were and hold them, with heading levels and "row 2 of 5" positions. Selected text is announced through a polite live region. Avalonia has no text pattern, so caret and word-by-word reading inside a line are still not available.
- **Coverage-guided fuzzing of the parser, xref and object streams, content streams and text extraction** (#2115, #2116, #2117, #2121, #2122). `Excise.Fuzz` runs `Excise.Core` under libFuzzer through SharpFuzz on macOS. `scripts/fuzz.sh` builds it, seeds and minimises a corpus from `test-pdfs/`, fuzzes one target for a set time, and replays or minimises a finding. Each target has its own time and memory limits. A hang or an exhausted memory cap is saved as a finding, not a failed run. Nothing runs it automatically. See `Excise.Fuzz/README.md`.

### Changed

- **The bundled Inter font is gone** (#2520). Excise never drew its interface in Inter (the platform's own UI font was already in use), so nothing looks different; the macOS app is 1.9 MB smaller.
- **Pages with large spot-colour photos redraw about three times faster** (#2517). A band of the page now converts only the part of a Separation, DeviceN or Indexed JPEG that the band shows, as other images already did; on the IRS 1040 instructions the cover photo is a 17-megapixel Separation JPEG that bleeds past the page, and redrawing the top of page 1 after a jump back to it takes 68% less work. One-channel JPEGs drawn at full size are decoded by the native decoder, about four times faster with identical bytes. Pixels are unchanged.
- **Page turns about 17 ms faster on macOS** (#2526). Avalonia held every finished frame until the screen's next refresh before showing it; Excise now has each window's Metal layer show a page turn as soon as it is drawn. Page turns measured 59–65 ms before and 41–47 ms after (Preview 37–40 ms), including after a resize and in full screen. Scrolling, pinching and dragging stay synced to the screen, so they use no extra CPU. Preferences > Faster page turns (on by default) turns it off.
- **Faster page turns** (#2517). While the next page is pre-rendered, Excise now also assembles it into its finished picture, so a turn only swaps it in instead of building it first (about 4 ms at 1x, more on a Retina screen). It keeps one extra page in memory, about 11 MB at fit-width on a Retina screen, replaced when you move elsewhere and dropped when memory runs low. On macOS, for 3 s after a key, scroll or page change the viewer also keeps Avalonia's frame clock running, so the next turn does not wait for it to restart (5–7 ms measured on macOS in #2069); it stops on its own when you stop.
- **Annotations follow more of ISO 32000-2 §12.5** (#2503, #2504, #2508). Highlights are saved with an appearance stream, as PDF 2.0 requires, so every reader draws them the same rounded, multiplied yellow. A text box's font (`/Helv` in its `/DA`) is registered in the form's default resources, so a reader that rebuilds the box after an edit can find it. An annotation its author locked cannot be deleted (a notice says why), and a read-only one shows no hover text and no right-click menu.
- **macOS menus: Paste, the standard Window items, and Hide Others ⌥⌘H** (#2514). Edit > Paste (Ctrl+V, ⌘V) pastes into the focused text box or form field and is disabled otherwise, on every platform. The macOS Window menu has Minimize (⌘M), Zoom and Bring All to Front. Hide Others in the application menu is ⌥⌘H, not the ⌥⌘Q that Avalonia gives it.
- **The macOS menu bar is generated from the one menu definition** (#2473). The in-window menu in `MainWindow.axaml` is the only place a menu item is declared; on macOS `MacNativeMenuBuilder` mirrors it live (title, command, enabled and checked state, tooltip) and takes each key equivalent from the command registry. What macOS names or places differently (Open Recent after Open, Edit > Find, no Quit, Settings or About in the menu bar, the Window menu's tab items) is marked on the XAML item with `MacMenu`. File > Sign Document, which was missing from the macOS menu, is now there.
- **Menus and keys follow each platform** (#2456, #2458, #2454). The menu bar reads File, Edit, View, Annotate, Document, Redaction, Tools, Window, Help on every platform; View used to come after Tools. Edit says Copy and Select All. The zoom keys on Windows and Linux are Acrobat Reader's and SumatraPDF's: Ctrl+0 Fit Page, Ctrl+1 Actual Size, Ctrl+2 Fit Width (they were Actual Size, Fit Width, Fit Page). On macOS ⌘9 is Fit Page, as in Preview, ⌘0 stays Actual Size and ⌘1 Fit Width. Ctrl+E (⌘E) is now Use Selection for Find, which searches for the selected text; on macOS it sits with Find, Find Next and Find Previous in Edit > Find. Export Current Page no longer has a key. File > Exit is Quit on Linux, and Ctrl+Q quits on Windows and Linux. F1 opens the documentation; Help > Keyboard Shortcuts moved to Ctrl+/ (⌘/; Ctrl+? also works). Enable Redaction Mode is now Redaction Mode, and it, Select Text Mode, Typewriter Mode and Form Authoring Mode are check items, and the Annotate tools a radio group, so screen readers hear whether each is on.
- **Redaction matching choices are in the Apply Redactions dialog, not Settings** (#2464). Applying the marked areas now first shows a short dialog with Whole words only, Hyphens match spaces, Match without spaces, Ignore accents, Also match word forms and Keep attachments in the redacted copy, then the save picker. Each choice starts where you last left it, with the same defaults as before; values saved in Settings carry over. Preferences keeps the output profile, covering box width, link and metadata policies, and Reset to Defaults there no longer changes the matching choices. Every Settings "Details" text is now at most two sentences.
- **One sidebar, and only the panes a document can fill** (#2452). The window had three panes at once (Outline, Thumbnails, and Attachments on the right), all on even with no document. Now one sidebar on the left shows Thumbnails, Outline or Attachments, switched with the buttons at its top or View > Thumbnails, Outline and Attachments; Outline and Attachments are offered only when the document has an outline or attachments. A document whose /PageMode asks for its outline or attachments opens on that pane. One toolbar button shows or hides the sidebar, it is hidden with no document open, and the right side holds only search results and pending redactions. The sidebar's state is remembered between sessions.
- **Sidebar and tool buttons show what is on screen** (#2452). Long outline entries end in "…" with the full title in a tooltip; with no document open the Sidebar button no longer looks switched on; Select shows as the active tool whenever no other tool is, since a press on text then selects it.
- **Clipboard History is gone** (#2452, #2469). The pane listed copied and redacted text; the redaction verification report already says what was removed. Excise no longer keeps any record of what you copy: copied text goes only to the system clipboard.
- **One name for each thing** (#2463). Outline (not bookmarks), Thumbnails (not Page Previews), Select Text Mode, Strikethrough, Polyline, Redaction Mode (menu and status bar), Apply Redaction, and the search options Hyphens match spaces and Match without spaces. Splitting a document at its outline takes `outline` as well as `bookmarks`.
- **`Excise.Ocr` is now `Excise.Redaction`** (#2414). Since #2413 the project holds no OCR, only the redact-a-file workflow (`TermRedactionRunner`), the mutool confidence check and the image-text note. The project, assembly, namespace and test project are renamed; behaviour is unchanged.
- **Document restrictions no longer get in the way** (#2409). Print, Copy, Export, comments, form filling and page changes now work by default on a document whose author restricted them, and a document that allows only low-quality printing prints at full quality. The status bar says what is not being enforced, for example "Not enforced: printing, copying", with every restriction in its tooltip; there is no dialog or toast. Preferences > General > Enforce document restrictions (off by default) restores the old behaviour, and Document > Enforce Document Restrictions, which replaces Ignore Document Restrictions, turns it on or off for the session without asking. Saving still keeps the file's own restrictions and encryption, and a document that needs a password to open still asks for it. The CLI is unchanged and still needs `--ignore-permissions`.
- **Simpler menus and optional toolbars** (#2410). The Annotate menu lists the common tools first; stamps are under Stamp (Approved, Draft, Confidential, Final, and More Stamps for the other standard ones), and Squiggly, Polygon and PolyLine under More Tools. Every PDF annotation type and standard stamp is still there. The floating annotation palette is gone: View > Toolbars turns on an Annotation toolbar and a new Forms toolbar (Form Authoring, Auto-detect Fields), which leave the main toolbar. The audit tools (Reveal Hidden Text, Reveal Hidden Annotations, Show Extended Layer Content) are under Tools > Audit. Print moved to the File menu, there is one Clipboard History item, the typewriter colours live only in the Type tool's strip, and the toolbar's Fit button is gone (the zoom menu has Fit Width and Fit Page). The macOS menu bar matches.
- **Page commands act on the selected pages, or the current page** (#2411). Document > Extract, Move Earlier, Move Later, Rotate and Remove each work on the thumbnails you selected (Ctrl-click or Cmd-click to add one, Shift-click for a run), or on the current page when none are selected, and the menu says which ("Remove Page 3", "Remove 4 Pages"). Rotating several pages is one undo step. Insert Pages… asks where the pages go: before or after the current page, or at the end; it replaces Add Pages and the two Insert Before/After commands. The buttons under the thumbnails are gone; right-click a thumbnail for the page commands, press Delete to remove the selection, Escape to clear it.
- **Text boxes and notes are typed on the page** (#2455). Dragging a text box puts a caret in it, in the size the saved text box uses; click away or press Escape to finish, and a box left empty is discarded. Add Note and the note tool open an empty card on the page (no "Review note" placeholder) beside the selected text or near the top of the page; a note closed empty is not added. Neither asks for its text in a dialog any more. What is still being typed is kept by Save, Save As and closing. The note card now sits at its true size at every zoom, and in the continuous view. Saved text boxes and notes are standard FreeText and Text annotations.
- **A finished note shows as a small note icon** (#2455). Click the icon to read or edit the note in its card, or drag it to move the note and its card together. The icon keeps its size on the page and stays upright on rotated pages (§12.5.6.4). Before, a note stayed on the page as a large card over the text. Preferences has a new **Open notes on hover** setting, off by default, that opens a note's card while the pointer rests on its icon.
- **Text boxes grow to fit what you type** (#2455). Text that needs more lines than the dragged box held used to be cut off, or drawn outside the box; the box now grows downward from where it was dragged, both while typing and when saved.
- **Notes follow the PDF spec more closely** (#2502, #2505, #2507, #2508). New notes are saved with their icon appearance, so every reader draws the same icon. On screen, notes and any annotation marked NoZoom or NoRotate keep their size when you zoom and stay upright on rotated pages; print and export are unchanged. A note another program saved with its window open now shows that window with its text. A note its author locked cannot be moved, one whose text is locked opens read-only, and a read-only note ignores clicks.
- **Annotate menu tools show a checkmark while on** (#2455), and choosing one again turns it off, as the toolbar buttons do. With text selected, Annotate > Sticky Note and the toolbar's Note add the note beside the selection, as Add Note does. A new note's card near the window edge opens fully in view.
- **One performance choice** (#2412). Preferences > Performance offers Resource use: Lean, Balanced (the default, unchanged) or Responsive, each with a sentence about what you will notice. The cache, thumbnail, trim and thread controls and the live memory readout are gone; values tuned in them move to the nearest choice. Tests and benchmarks can still set exact values in the settings file with the preset name `Manual`.

- **Opening a document no longer indexes it for search** (Fixes #2311). Every open extracted the text of every page for the search index 750 ms later, whether or not anyone searched. The index now starts building when the search bar opens, so it fills while you type, and a search that runs first indexes the pages it reads; each page is extracted once. After an edit or save, a document that was searched is re-indexed at once as before. Headless GUI, Linux, first 8 s after open: IRS 1040 instructions (126 pages) 6.4 to 7.1 s CPU down to 2.1 to 2.6 s, retained heap 47 to 22 MB; a 455-page book 6.5 to 7.1 s down to 2.3 to 2.7 s CPU, 41 to 17 MB. Searches on the built index take the same time (IRS "and" 104 to 102 ms). Search on the index now also finds comment and form-value text (`/Contents`, `/V`), which live search found and the index missed, so results no longer depend on whether the index had finished.
- **JPEG 2000 images decode in process with one codec, CoreJ2K; OpenJPEG is gone** (Fixes #2360, #2287; Refs #2366). JPX images used the external `opj_decompress` when it was on `PATH` and fell back to CSJ2K 3.0.0 otherwise, so the installed app (launched without Homebrew's `PATH`) drew different, often broken pictures: CSJ2K corrupted multi-tile images and refused some Altona tiles. Every JPX image and JPX soft mask now decodes through CoreJ2K 2.4.2, CSJ2K's maintained successor (BSD-3-Clause with the same JJ2000 notice, #1914), in process, with resolution reduction for large images, cancellation and the #2104 ceiling. On the 21 JPX streams of the corpus its samples match OpenJPEG's within 2 levels. On 55 pages with JPX images (pdf.js, Ghent, veraPDF, Altona, USGS, State Department forms, PDFium) pages differ from MuPDF exactly as much as they did with OpenJPEG; without OpenJPEG they had been 55% worse. A JPX soft mask now gets the same size guard and resolution reduction as a JPX image. CoreJ2K writes no byte-order mark to stdout, so the CLI's stray BOM (#2084) and the test-host workaround for it (#1701) are gone.
- **Dragging over text selects it with no tool active** (#2320). As in Preview and the other readers, a left drag that starts on text now selects it, the cursor shows an I-beam over text, and Copy (Ctrl+C, Edit menu) works on the selection without first turning on Select Text Mode. A drag that starts anywhere else still pans the page.
- **The reference renderers and extractors are no longer part of the shipped libraries** (#2367). The wrappers around mutool, Ghostscript, pdftocairo, PDFium, PDFBox, qpdf, pdftotext and veraPDF that tests and `tools/` compare excise against moved from `Excise.Rendering/Differential` to `Excise.ReferenceTools`, a development-only project that the app, CLI and OCR projects do not reference. What the shipped app runs itself, the optional `mutool` text check behind the redaction confidence report and `unredact`'s width corroboration, is in `Excise.Rendering/Verification`. mutool stays an optional, out-of-process runtime dependency; behaviour is unchanged.
- **Redaction allocates less on form pages** (Refs #2075). Finding which letters a text operator drew rebuilt the whole page's text and its letter index once per operator; it is now built once per page. On the 6-page DS-11 form a redaction allocates 15% less (2.20 to 1.88 GB). Output is unchanged: 193 reference redactions (federal forms, the adversarial carrier fixtures, synthetic fixtures; default, fixed-marker and maximum) save byte-identical files and identical reports before and after.
- **Function-based shadings (type 1) cost about the same at any zoom** (Refs #2358). The shading function was evaluated once per device pixel, so its cost grew with zoom. It is now sampled on a grid over the shading's domain, at least one sample per device pixel and at most 256 per axis as in MuPDF, and drawn with bilinear filtering. The viewer keeps the grid between renders. On the Altona Technical 2 page 1, the three type 1 shadings took 29 ms per render at 150 dpi and 115 ms at 300 dpi; a viewer re-render now takes 0.4 ms and 1.3 ms. A first render is about a fifth cheaper (30 to 24 ms at 150 dpi, 119 to 92 ms at 300 dpi): sampled and exponential functions are read once per grid instead of once per sample, and the ICC colour cache is read without a lock. Pixels are unchanged. The result is closer to mutool on pdf.js `function_based_shading.pdf`, and the dotted seam where Altona's shadings meet is now a faint line.

### Fixed

- **Redacting text inside a pattern, soft mask or Type 3 glyph no longer reports a false warning.** The term was removed from the saved file, but the report said a content stream still held it, because the check ran before those streams were rewritten.
- **A font with no /Widths is spaced by its face, not its /MissingWidth** (#2417). Text in a font with no `/Widths` and a descriptor `/MissingWidth` was found, and for a standard-14 font drawn, with every glyph that width apart. `/MissingWidth` is for codes a `/Widths` array leaves out; mutool, pdftotext and Ghostscript space such text by the face's own widths, and so does excise now.
- **A text field whose value is a name draws nothing** (#2425). A form text field with no appearance and a `/V` that is a name, not text, showed the name; mutool, pdftocairo and Ghostscript show nothing.
- **Clipping text that shows only spaces clips everything away** (#2427). A text object in a clip render mode (Tr 4-7) that shows only blank glyphs left the page unclipped; ISO 32000-2 §9.3.6 clips to the empty outlines, as mutool, pdftocairo and Ghostscript do. A text object that shows nothing still leaves the clip alone.
- **The viewer's kept image levels have a byte budget** (#2422). Shrunk image levels kept for drawing are counted against 256 MiB across open documents; past it, the levels of the image drawn least recently are dropped and built again when it is next drawn.
- **Text in a Type 3 font with no /Widths is found where it is drawn** (#2434). Text extraction and redaction placed each glyph 600 units apart, while the page draws it at its glyph procedure's own width (as Ghostscript does). Both now use the procedure's width.
- **VoiceOver can point at links, comments and lines of text on the page** (#2477). Each one reported the whole viewer as its frame, so VoiceOver drew its cursor around the window and could not find the item under the pointer. They now report where they are on screen, and follow scrolling and zoom. A contents-page link that covers only its page number is named for its entry ("What's New, page 6"), not just "6". A heading, list or table reports where its lines are; text read from a tagged page's replacement text reports the page.
- **Page thumbnails read as their page** (#2478). A screen reader heard every thumbnail as "Go To Page"; it now hears "Page 2", with "current page" and "selected" when they apply. Thumbnails no longer show the Go To Page tooltip.
- **A PDF opened from Explorer or Files while excise is running comes to the front** (#2401). The launch that hands the file to the running excise now passes on its right to take the foreground: on Windows through `AllowSetForegroundWindow`, as Office and Chrome do; on Linux (X11 and XWayland) by forwarding its startup-notification ID, which the running excise sets as the window's `_NET_STARTUP_ID` so GNOME raises it instead of showing "excise is ready". A file loaded into an empty window now also activates it. Not yet checked on a real Windows or GNOME desktop.
- **Windows display scaling** (#2402). A dialog that opens on a monitor whose scaling differs from the main window's keeps the size it asked for (Avalonia #17834), and Restore after Maximize puts the window back to its normal size when it would stay maximized-size, as reported at 175 % (Avalonia #21544). Both only act when the problem shows. Not yet checked on a real Windows machine.
- **Reopening a document at a saved page and zoom no longer shows a white page** (#2393). The restore sets the zoom and then the page in one turn. The scroll to the page ran against the extent of the previous zoom, clamped to its end, and left the page list showing a collapsed extent with nothing drawn until the next scroll or zoom; the zoom's own reading anchor could also land afterwards and move the reader. A navigation now waits for the layout pass after a zoom or rebuild, and only then, and replaces a pending zoom anchor. (The first version of this fix compared the extent with the page sizes, which never match exactly in a document of mixed page sizes, so it delayed every page turn by a frame; Altona p50 time to first change went from 54 to 67 ms, #2416.)
- **Go Back and Go Forward survive moving a page** (#2388). Moving a page (or undoing a move) reloaded the document and cleared the history; each entry now follows its page to its new place. Other page edits still clear it. Each tab already kept its own history.
- **A click on blank page area clears the text selection** (#2387). With no tool active, a selection made by dragging over text stayed highlighted, and copyable, after clicking elsewhere on the page.
- **Scrolling to the end of a continuous document shows the last page as current** (#2331). When the last page is shorter than the window it can never reach the top, so the page box stayed on the page before it.
- **Avalonia 12.2.2; the viewer draws pages again after the upgrade** (Fixes #2346). On 12.2 the viewer, which is hidden until a document loads, could be arranged while hidden and then shown with its measure already invalid. Avalonia kept the hidden arrange as valid, so the viewer stayed 0 by 0 and no page was drawn. The viewer now invalidates its arrange when it becomes visible. `Avalonia.Controls.DataGrid` stays at 12.1.2, its latest release.
- **Flate images inflate about a third faster on Apple silicon** (Refs #2345). The zlib-ng that .NET links into excise is built for macOS arm64 without its NEON kernels (Linux arm64, Linux x64 and Windows x64 have their SIMD ones), and inflate was over half the CPU on image-heavy pages. On macOS arm64 Flate streams now inflate through the system zlib (`/usr/lib/libz.1.dylib`); compression stays on .NET's zlib-ng, so saved files are byte-identical. NativeAOT CLI, median of 7: Altona p1 at 72 dpi 180 to 137 ms CPU, p5 at 144 dpi 343 to 263 ms, the 126 MB technical page at 72 dpi 1394 to 1128 ms; pages are byte-identical. On 50,245 Flate streams from the test corpus the two inflaters return the same bytes and fail on the same streams.
- **Image decoding no longer fans out over every core** (Refs #2312). Each image decode split its rows across all cores, inside each of the viewer's up to six concurrent band renders. Decodes now share a budget of two workers per process, and a decode runs on its own thread when others are running. Single-page renders take the same time and 5 to 16% less CPU (Altona technical page at 300 dpi: 3.6 s to 3.0 s CPU); pages are byte-identical.
- **JPEGs in an ICC, calibrated or Lab colour space convert in place** (Refs #2310). Since 3.22 such an image was copied out of its decoded bitmap into a second full-size one to be colour-converted. It is now converted where it was decoded, with the same arithmetic, so pages are byte-identical. Floor plans p1 at 150 dpi: 0.38 s to 0.33 s CPU; the freeculture cover 0.12 s to 0.09 s.
- **Separation and DeviceN JPEGs drawn small decode at a reduced size again** (Refs #2307). Since 3.22 such an image was decoded at full size on every render and every zoom step. One drawn smaller than its pixel size is now decoded at 1/2, 1/4 or 1/8 (natively for a one-component JPEG), and its tints are averaged before the tint transform. IRS 1040 instructions p1: 0.12 s to 0.04 s CPU at 36 dpi (3.21: 0.05 s), 0.22 s to 0.14 s at 144 dpi, 18 MB less peak memory. The page matches MuPDF, Poppler, Ghostscript and PDFium more closely at 144 dpi.
- **Large CMYK and ICC images drawn small cost a third of the CPU they did in 3.22** (Refs #2306). A reduced 8-bit CMYK, ICCBased, CalRGB or Lab image now averages its samples over each device pixel and converts the average once, as MuPDF does, instead of converting every source pixel. Altona test pages: p5 at 144 dpi 1.27 s to 0.39 s CPU (3.21: 0.34 s), the technical page at 72 dpi 2.78 s to 1.71 s. Pixels change by about one level where colours mix; agreement with MuPDF improves and with Poppler, Ghostscript and PDFium stays within 0.3 of a level per page.
- **Pages with large CMYK images render faster after a zoom** (Refs #2306). Since 3.22 an image drawn smaller than its pixel size is averaged over every source pixel it covers, and each of those pixels was converted to RGB separately. They now share the colour cache that full-size CMYK images already use. Output is byte-identical; on the Altona test pages one render takes 0.2 to 0.7 s less CPU. Most of the 3.22 slowdown on such pages remains (#2306), as does a separate one on Separation JPEGs (#2307).
- **A memory-pressure trim during scrolling no longer leaves the page that just scrolled in unfinished** (#2304). When the OS reported critical memory pressure while a newly scrolled-in row was still rendering, the trim dropped the rest of that page's tiles, and the page kept its old image until the next scroll or zoom. A critical trim now keeps the tiles of a page that is still being drawn; everything else is released as before, and the trim still starts no render.
- **A content change in continuous view no longer renders the visible band twice** (#2305). After an edit, an annotation toggle or another RenderVersion bump, a band render still running from before the change ended the new render's claim on the same tiles when it finished. The next pass then rendered the band again, and render-ahead could start while the new render was still running.
- **Scrolling fast through heavy pages no longer leaves part of a page blank in continuous view** (#2301). A band render that queued while the reader scrolled past it gave up its tiles but went on counting them as in progress, so coming back to that page never drew them until a zoom or resize.
- **Text in a form XObject is measured in the font the form selects** (#2292). A form that selects its font through its own graphics state (`/GS1 gs` with `/Font` in the form's `/ExtGState`) had that name looked up in the page's resources instead. When the page had an entry of the same name, extraction, Find and redaction measured the form's text in the page's font, so the glyph boxes redaction removes on were in the wrong place: on the fixture, a 30 pt Courier run was measured 43 pt wide instead of 144. The page always drew it correctly. A form's own graphics states now come first, as its fonts and images already did; mutool and pdftotext agree on the fixture.
- **Form check boxes look like the form's own check boxes** (#2286). The app drew its own control over each box, which on small boxes showed a stray curved line, and a green fill with no check mark when checked. The page now draws the box and its check mark from the form itself, and is redrawn when a box changes.
- **The page shows the text redaction finds, in four malformed or unusual cases** (#2290, #2291, #2294; Refs #2125). The renderer kept its own reading of some text operators, and it differed from the one redaction and text extraction use. A text operator preceded by a stray string, such as `(Junk) (Hello) Tj`, drew "Junk" while Find and redaction saw "Hello". A `"` operator with only its string drew nothing. Text positioned after `ET` without a new `BT` was drawn off the page. Text rise (`Ts`) under a scaled text matrix raised the text by a fraction of the distance it should. Each is now drawn where mutool and pdftocairo draw it and where redaction locates it. Well-formed pages without text rise are unchanged.
- **Three crashes on damaged or hostile PDFs, found by fuzzing**:
  - (#2296) An encrypted stream whose AES data is not a whole number of 16-byte blocks is read up to its last whole block.
  - (#2298) An `/Encrypt` dictionary with no `/P`, or with a non-numeric `/V`, `/R`, `/Length` or `/P`, is refused as a damaged file.
  - (#2299) A font whose `/Widths` holds a non-number for a character now gives that character the font's `/MissingWidth`. A width given as an object reference is now read too.

  Each of these used to stop the open, or the page's text extraction, with an internal error.
- **An embedded CMap that expands to more than about a million codes is refused** (#2300). Such a CMap could take 30 s of text extraction on a 38 KB file. The font is treated as having an unreadable CMap, as for any other damaged CMap. No real CMap comes near the limit: the largest built-in one expands to about 29,000 codes.
- **A form's "check only one" boxes stay one choice** (#2285). Some forms bind several check boxes to one value in their XFA data, such as the seven tax-classification boxes on the IRS W-9. Checking a second box left the first one checked, so the saved file showed two boxes in most PDF viewers and one in Acrobat. Checking a box now unchecks the others bound to the same value, and Undo puts them back.
- **Single-page view no longer errors when you click right after filling a field** (#2289). A change to the page's content, such as an XFA form fill, released the page image while it was still on screen, and a click before the page was redrawn threw an error. The old image now stays on screen until the redrawn page replaces it, and is released then.

### Removed

- **OCR and tesseract** (#2413). excise no longer uses tesseract, as a command or through the libtesseract binding (`Excise.Ocr.Native` is gone), so nothing asks for a separate install on macOS or Windows. Removed with it: Tools > Make Searchable, Tools > Reveal Rasterized Hidden Text, `excise ocr`, `excise make-searchable`, `excise redact --ocr-image-text` and `--flatten-ocr`, `excise audit --deep`, `excise unredact --ocr`, the scripting `FlattenOcrRedactCommand`, and the `.deb`'s tesseract recommendation. A removed flag is refused, not ignored. Text painted into an image is now never searched, and every report says so: `excise redact` adds an `IMAGE TEXT NOT CHECKED` note, `excise audit` prints that text inside images was not checked (`not_checked` in `--json`), and every `unredact` report lists the OCR channel as not checked. The redaction confidence check uses mutool only; without it the run says it was not independently verified, and `--strict` refuses. Redact a scanned or pictured area by drawing a box over it.
- **`contextAdjustedBits` in `excise unredact --json` residue findings** (#2415). It came from the OCR context prior removed in #2413 and has equalled `residualEntropyBits` since. The unused `ObstructionStripper` and the context prior are gone from the code.

## [3.22.0] - 2026-12-19

### Added

- **A dynamic XFA form excise saved can be filled again** (#2031). Reopening it, in the app or with `excise fill-form`, rebuilds the form and its fields from the saved data, so a form filled and saved once can be changed and saved again, as many times as needed. When nothing changed since excise saved it, the pages are kept as they are. When another application changed a field's value but not the form data, that value is written into the form data and reported; one the field does not take (a read-only field) is reported and the data's value is shown. When the form data itself changed (Acrobat saved the form), the data wins and the pages and fields are laid out again from it. A copy whose pages were added or removed since, or that an earlier excise laid out, stays read-only, and its field tooltips say why. JavaScript still never runs.

- **Repeating sections, multi-select lists and null values in dynamic XFA forms** (#2032). `excise fill-form --add-instance <SOM>` adds a row to a repeating section after its last one, and `--remove-instance <SOM>[n]` removes the named row, never past the section's maximum or below its minimum; a section with no rows yet is named the same way. The new rows are laid out, filled and saved like the others, and pdf.js lays out the same rows from the saved data. A section whose `occur` gives `min` but no `max` now repeats at most `min` times, the XFA specification's default (p357), where excise allowed any number. A multi-select list writes one data value per selection (p198). A value marked null (`xsi:nil`) shows empty, and clearing a field writes the null form the form's data description asks for (an empty element, `xsi:nil="true"`, or no element; p151). A form with an XML signature, or a section that is read-only, is refused as a fill is. In the app, a **Form rows** panel over the page lists each repeating section of a dynamic XFA form the app can fill, with its rows: **Add row** adds one after the last, and a row's **Remove** removes it and its values, each followed by one layout. A button is disabled at the section's maximum or minimum, and for a section excise cannot change (nameless, bound globally or by reference, read-only, or in a form with an XML signature), with the reason in its tooltip. Undo and Redo put the form data back exactly, so undoing a removal returns the row with its values in its place. The changes go through the same engine calls as `--add-instance` and `--remove-instance`.

- **Document → Remove Restrictions…, permission check boxes, and a lock in the status bar** (#2086). Remove Restrictions saves a copy that allows printing, copying and editing. It asks for no password, lists what will no longer apply, and asks to confirm. The copy has no password and no encryption, so anyone with the file can open it, even when the open document needed a password. The command is enabled only when the open document restricts something. The Security dialog has a check box for each permission, started at what the document allows. Apply writes the document's own `/P` unchanged until a box is changed, then `-4` with the unchecked bits cleared. On a document that opens without a password, the dialog no longer accepts a blank Current password for Remove Protection. It hides that field, and its button is Remove Restrictions… instead (#1548). When the open document restricts anything, the status bar shows a Restricted lock whose tooltip lists each restriction. qpdf checks that each copy is unencrypted and valid.
- **Find and text redaction can match word forms** (#2067). A new option, off by default, makes a one-word term also match its other English forms, as whole words in any case: "goose" finds and removes "geese", "Geese" and "GOOSE"; "burn" finds "burnt", "burns" and "burning"; "went" finds "go" and "gone". Irregular forms come from a table written for excise (no third-party word list); regular forms (-s, -es, -ed, -ing, -er, -est) come from suffix rules, which can over-match ("numb" also matches "number", "man" the surname "Manning", "best" the surname "Wells" through "well"). The term itself still matches as before, so turning it on only ever matches more, and with it off Find and redaction are unchanged. Search has **Word forms**; text redaction has Preferences ▸ Redaction ▸ Also match word forms and `excise redact --match-word-forms`. It applies to page text and to metadata, bookmarks, form fields, annotations and link targets alike, and the redaction report says when it was on. It does not apply to Regex, to a term with a space or punctuation in it, or to `--flatten-ocr`, which rejects it. Forms follow the existing word-break rules: one glued to its neighbour by a kerned word gap is still found, and one split across a line by a hyphen is reported, not removed, as the term itself is. A two-letter term ("go", "be") is under the carrier scrub floor, so its forms are removed from the page and each carrier is reported rather than scrubbed. Case sensitive applies to the term only; forms match in any case. English only.
- **`excise fill-form` fills dynamic XFA forms** (#2029). The form is laid out, each value is written into its datasets node (created if the data has none, along the field's normal or `dataRef` binding), FormCalc calculations run again, and the pages are laid out again in place: each page dictionary is kept, and its content, resources and generated fields are replaced. A field is named by its AcroForm name or by a SOM path (`xfa.form.…`, `$form.…`). A choice takes its save value or display text, a check box its on value or Off. A date bound to a picture such as `date{MM/DD/YYYY}` takes that form or `YYYY-MM-DD`, and `num{99}` and `text{999}` pictures are applied. Other bind pictures (locale clauses, `num.integer{}`, currency, quoted literals) stay read-only (#2019). A field the form makes read-only, protected, computed with no override, a button, signature, barcode or image is refused with its reason. So is a form with an XML signature, a form excise saved before (#2031), and a fill that would change the page count while the file carries user annotations; a refusal changes nothing. The form packet is reset and `/Perms` DocMDP and UR3 are stripped, and both are reported on stderr. JavaScript never runs. On IMM 5257e and the Ohio expense report, every filled value shows in its box in pdf.js's XFA rendering of the saved file, and IMM stays AES-128 with its empty user password. Changing a value leaves no copy of the old one, clearing leaves nothing, and a redaction after a fill removes the value from every carrier: the inflating byte scanner, qpdf and mutool check each. The app fills them too (#2030, below).
- **The app fills dynamic XFA forms** (#2030). On a form laid out when it opened, each field the form lets a user fill is an input in both views, built like any form field: text boxes, lists and radio groups and check boxes. A value is committed when the focus leaves the field, or on Enter in a one-line field, and then goes through the same write-back as `fill-form`: the data is written, FormCalc runs again and the pages are drawn again. Tab order is top to bottom, then left to right, and the focus stays where Tab put it while the page is rebuilt. A list shows its value by its display text (IMM's country list stores Albania as 081). A field the form makes read-only is shown disabled, and its tooltip says why. The form's required-field, number and format tests (`nullTest`, the value's datatype, `formatTest`) are shown in the tooltip and as a warning after a value that fails them; they never refuse a value or block a save, and script tests never run. Undo and redo work across fills. The banner now says the form can be filled and that JavaScript totals, checks and barcodes do not update. After a save the open document is the saved copy, and a form excise saved cannot be filled again yet (#2031); the banner says so. Checked on IMM 5257e and the Ohio expense report: qpdf `--check` passes on the saved file, mutool reads the filled values, and excise reads them back on reopen.

- **View ▸ Show Extended Layer Content, always on in Redaction Mode** (#2088). Some files contain a form that leaves a layer (optional content) open, or closes one it did not open. MuPDF and Ghostscript then show text that excise's view hides. The default view still follows ISO 32000-2 §14.6, as Poppler and PDFium do. The new menu item also shows what any of these viewers shows; text hidden in every reading stays hidden. Redaction Mode, and any pending redaction mark, always show the extended view, whatever the menu item says, so a reviewer marking redactions sees text a recipient's viewer may show. Search and redaction already treated that text as visible (#1894). In the extended view, a form drawn inside a hidden layer is read rather than skipped.

### Changed

- **The status bar says where redactions and edits are** (#1989). A redaction indicator reads "N areas marked for redaction, not yet removed" (a dashed box, with an Apply Redactions button) while areas are only marked, and "Redacted copy: <file>; original <file> not changed" (a solid box) once the copy is written, or "Redacted copy saved over the original" when it was. An edits indicator reads "N unsaved changes", or "Saved copy: <file>; original <file> not changed" after a Save As. Both are announced to screen readers when they change and no longer give way to a hovered link or an operation message. The mode word names the tool as the toolbar does: Redact Mode, Type Mode, Note Mode, Form Mode. The status line no longer calls a file "Redacted version" because its name contains `_REDACTED`.
- **The toolbar is grouped, and the active tool is shown and announced** (#1988). Document actions (Open, Save, Print, Flatten Form) come first, then a Tools group (Select Text, Type, Highlight, Note, Redact) in which the active tool is filled, outlined, keeps its label and is announced as selected, then forms and rotation; Find, Undo, Redo and Zoom sit at the right. The Type style and Redact's Apply moved into a strip under the toolbar that appears only while that tool is active. The Note button now arms the click-to-place note tool instead of adding a note at a fixed spot. New Undo and Redo buttons name the operation in their tooltip. When the window is too narrow for every command, the ones that no longer fit move, lowest priority first, into a More menu that exists only then; the toolbar still never scrolls or wraps.

- **Single-page view holds at most 160 MiB of page bitmaps per window** (#1614). Its cache was bounded only by a page count of 6. Its bitmaps follow device pixels, so on a Retina display six pages took 316 MiB at 200% zoom and 1.2 GiB at 400%. The count still applies. A byte budget now applies as well, `PdfViewerControl.SinglePageCacheByteBudget` (reported in `GetRenderDiagnostics()`), and whichever limit is reached first evicts. At 100% nothing changes: the Fast preset's 12 pages fit. At 200% the page and both neighbours are kept (158 MiB). At 400% only the page on screen is kept, so turning a page there renders it fresh. Render-ahead renders a neighbour only when it fits without evicting the page on screen.
- **PDF 2.0 conformance is a table derived from the spec, and its status is observed by running excise** (#1709). `test-pdfs/manifests/pdf20-conformance.tsv` has one row for each Arlington object key (3,973) and each Annex A operator (73), each counted once, plus the 30 ISO tables neither covers. Each row cites its ISO table and clause. Status comes only from machine output: the Arlington key recorder, and the operator parse and mutool/pdftocairo render tests, which `scripts/build-pdf20-conformance.py` runs. A row without evidence reads `unknown`. On `f04d6f9f`: 135 keys exposed by excise's parser in real documents, 70 operators recognised, 52 rendering as the reference renderers do, nothing observed for writing. A render test that only checks the output is unchanged credits nothing, because it also passes when excise ignores the operator. The table replaces `pdf20-renderer-requirements.json`, which marked 91 of its 95 rows `COVERED` by hand, along with its evidence map, its audit and curate scripts and `Pdf20RendererRequirementMatrixTests`. `scripts/run-pdf20-renderer-conformance.sh` now checks only the image/filter fixture coverage. See `docs/CONFORMANCE.md` §1a.
- **The PDF 2.0 table records opt-outs and partial operator support** (#1709). `test-pdfs/manifests/pdf20-scope.tsv` lists each opt-out with its reason and issue (today the #1741 FDF and linearization-hint tables), and the table keeps those rows marked `out` instead of dropping them. Operators whose operand or resource the spec enumerates get one row per value: `Tr` 0–7, `J`/`j` 0–2, `cs`/`CS` per colour space family, `scn`/`SCN` per pattern kind, `sh` per shading type, `Do` image/form, `Tf` per font type. Each value is checked by a new synthetic suite, `OperatorVariantConformanceTests`, against mutool and pdftocairo. Every case carries a control that an excise ignoring the variant would draw, and a case that cannot fail stops the build. An operator now matches the reference only if all its in-scope variants do. 50 of 57 variants match; `cs`, `CS` and `Tf` are `partial`.
- **The app's view-models hold no Avalonia types, and the main window's code-behind keeps only view work** (#2150). View-models reach the UI thread through `IUiThread`, open their dialogs through `IDialogPresenter` instead of constructing windows, and hold the type-over colour, the redaction rectangle and the XFA notice severity as plain values that the view converts. The main window's shortcut dispatch, restoring and saving of window preferences, the redaction auto-apply, internal-link and form-field-type handling, and the text-selection bookkeeping moved into the view-model; tab-switch key matching and the cache-trim policy moved to services. Nothing a user sees changes.
- **A producer-sampled real-world rendering corpus** (#2198). 222 public GovDocs1 and SafeDocs PDFs (1,212 pages, about 48 producer families) are fetched by `scripts/download-producer-sample.sh` and covered by rendering contracts. The first scan flagged 72 pages, which led to #2239–#2242; see `docs/corpus-reports/real-world-corpus-2026-12-17.md`.
- `scripts/check-extraction-parity.sh` works in a git worktree and no longer overwrites the main checkout's report (#2221). Three missing corpus passwords are recorded (#2211).
- **Restore fails on a high or critical NuGet advisory, publish included** (#2111). NuGet's audit covers every package, transitive ones too. A high (NU1903) or critical (NU1904) advisory now fails `dotnet publish`, which used to report it only as a warning. When the advisory data cannot be fetched (offline), restore now warns (NU1900) instead of failing every build.
- **Banned APIs fail the build in the shipping projects** (#2106). `BannedSymbols.txt` lists APIs a PDF tool must not call: `System.Random`, `BinaryFormatter`, SHA-1, DES, TripleDES, RC2, the shared temp directory (`Path.GetTempPath`, `Path.GetTempFileName`), shell execute, and process arguments passed as one string. MD5 and RC4 are allowed because the PDF standard security handler requires them. One call was a real leak: a scripted multi-term redaction wrote its partially redacted intermediate copies to the shared system temp directory. It now writes them to excise's private per-user temp directory. Opening a link or the bundled README keeps shell execute, with the reason stated in the code.
- **A release package cannot bundle a .NET runtime older than the pinned patch** (#2103). Each packaging job in `release.yml` runs `scripts/check-bundled-runtime.py`. It fails when the runtime pack the build restored (`runtimepack.Microsoft.NETCore.App.Runtime.<rid>` in the build's deps.json) is older than the `RuntimeFrameworkVersion` pin in `Directory.Build.props`, 10.0.15 today. A Native AOT package carries no deps.json of its own, so `build-macos-app.sh` keeps the build's copy in `artifacts/macos-build/`.

### Fixed

- **Undo and Redo of a form fill show in the field on the page** (#2278). After Undo the field's value was put back, but the box on the page kept the undone text; the next edit then added to that text, and the wrong value reached the next save. The box now shows the value Undo or Redo put back, in both views; text typed but not yet committed is still kept when the page's inputs are rebuilt.
- **A dynamic XFA form shows each value once** (#2280). The page draws a field's value in the form's own format and alignment, and the field's input drew it again, so values read twice ("$0.00   $0.00", "7   7"). The input now shows its text only while you edit the field, on a white box that hides the page's copy.
- **Tab in a form moves to the next field, not to another page** (#2280). In the continuous view each page numbered its fields' tab order from the start, so Tab from a field on page 2 could go to a field on page 1, and the view jumped there; what you typed next went into that field. Tab now runs through each page's fields in order and then on to the next page.
- **Text typed into a form field is visible in Dark appearance** (#2274). The on-page inputs took the app theme's text box style: while typing, the box was dark grey with white text, and after leaving the field the text was drawn light on the white page, so it could not be seen. A choice field's selected value had the same fault, and the sticky-note and typewriter editors showed a dark box over the page while editing. Inputs now draw the field's own text colour (its `/DA` colour, black by default) on a white box while typing and on the page otherwise, in Light and Dark alike; the sticky note and typewriter text keep their own colours.
- **An XFA field's input is the box the form draws** (#2275). In a dynamic XFA form the app fills (#2030), each input covered the whole field, caption included: on the Ohio expense report a row's input spanned the label and the whole row, and on IMM 5257e it covered the caption above each box. The input is now the field's drawn widget box, in both views; saved files are unchanged. A click in the box focuses the input, as on an AcroForm field; Ohio's "Registered voters" and similar rows take input since their bind pictures are supported (#2019).
- **Damaged files open their newest revision** (#2265). A file whose last incremental update lost its tail (truncated, or its `startxref` overwritten) opened the previous revision without a word, dropping what the update added: on the damaged-recovery bench a CropBox and four annotations. The parser now rebuilds the cross-reference table by scanning the file when objects follow the last `startxref`, including objects inside object streams, as MuPDF does. Each repair is recorded in `PdfDocument.LoadWarnings`. On the bench (seed 7) the truncated files draw 92% of the clean files' ink, up from 75% (MuPDF 90%).
- **A repaired file says so, in the viewer and in the redaction report** (#2276). When the parser had to repair a file to open it, the viewer shows a banner, Document was repaired to open, with what was repaired. The redaction report of Apply All and `excise redact` adds a `SOURCE REPAIRED ON OPEN` note per repair: only what the repair recovered was redacted. Printing with pending redactions shows its redaction-check warning for it. The note does not change the exit code. `--flatten-ocr` carries no note: its output is an image of what excise read.
- **PDF/A validator now reports three ISO 19005-1 violations it missed** (#2264): data after the last `%%EOF`, a linearized file whose first-page trailer `/ID` differs from the last trailer's (§6.1.3), and an ICC v4 `/DestOutputProfile` (§6.2.2). The A-OutputIntent rule's text now says it checks presence only; it does not detect device colour used without an OutputIntent (§6.2.3.3).
- **Dynamic XFA forms show and store values through their picture clauses** (#2033, #2019). A field's `format` picture now sets the text drawn on the page, and a `bind` picture is applied when the data is read and when a value is filled, as XFA 3.3 specifies. One engine covers date, time, number and text pictures, `|` alternatives, `null{}` and `zero{}` clauses, and the predefined clauses (`num.currency{}`, `date.short{}` and the like) from the form's own locale set over an en_US default; the computer's locale is never used. Without a format picture a date shows in the locale's medium form. On the Ohio expense report the 29 computed totals show `$0.00` instead of `0.00000000`, a filled telephone number shows `(614) 555-1234`, and 26 fields that were read-only because of their bind picture (`num.integer{}`, currency, quoted literals) can now be filled; on IMM 5257e a postal code shows `12345-6789`. The data packet holds the bind picture's form (`12,345`), the field value the plain form (`12345`). In the app, a field's input shows the same formatted text as the page, and the stored value while it is being edited. A value the picture would round, or cannot hold, is refused with the reason. A picture that uses something the engine does not apply (an exponent, week numbers, a locale the form does not define) leaves the stored value shown as it is, and a field whose bind picture does so stays read-only. pdf.js applies no pictures, so it shows these values unformatted. A term redaction of a formatted value removes it in every stored form.
- **Dynamic XFA forms bind data as the XFA specification orders it** (#2035). A field with `match="global"` took the first same-named data value anywhere in the data, so a value in its own section could lose to an earlier one elsewhere, and a fill wrote that other value. It now binds its own section's value first and falls back to a shared global value only when there is none (XFA 3.3 p176, p246), as pdf.js does. `bindItems` now supplies the on and off values of check boxes and radio buttons, not only the items of lists (p212), and an `items` element's `ref` adds every child of the data node it names (p760). Selecting a radio button by its own SOM path writes the selection through its group instead of creating a data node that would split the group.
- **Filling a static XFA form writes the data in the field's bind picture form** (#2019). A date set as `2026-10-20` in a field bound through `date{MM/DD/YYYY}` is stored in the form data as `10/20/2026`, and `12345` through `num.integer{}` as `12,345`, as XFA 3.3 specifies for saved data; a value already typed in that form is kept as typed. A value the picture cannot hold, or a picture excise cannot apply, is stored as typed and noted, and still reads back as the same value. The field value is unchanged.
- **FormCalc `Format()` and `Parse()` follow the XFA specification** (#2033). They now use the same picture engine as fields, with the form's own locales. `Format` takes an ISO date such as `"20020901"` or `"2002-09-01"` (it used to take a day number) and returns an empty string when it cannot format. `Parse` returns `2002-09-01` for a date, `14:30:00` for a time and a number for a number picture (it used to return a day count, or the input with every non-digit dropped), and an empty string when the text does not match. A picture without braces, such as `"MMM D, YYYY"`, is read as the kind of picture its symbols allow. A long picture still stops at the script's time limit.

- **A plain Save or Save As with areas marked for redaction no longer forgets the marks** (#1989). The file is written with the marks unapplied, as before, but they now stay pending and counted: the title keeps its edited mark, closing asks first, and a warning says the areas were not removed.
- **A failed save keeps the edits and says what to do** (#1989). It said "Failed to save document" with the raw error in a toast. The status bar now says, for example, "Could not save out.pdf: you do not have permission to write there. Edits are kept; choose Save As to pick another place.", with Details and Save As beside it. Typewriter text was drawn into the page before the write; when the write then failed, the next save drew it a second time. It is now kept in the page, still unsaved, and written once.
- **A failed Apply Redactions says the marks are kept and nothing was written** (#1989), and the success dialog says the original was replaced when the redacted copy was saved over it, instead of always saying it was preserved.

- **A non-embedded Times or Courier font is drawn in Apple's classic "Times" or "Courier" first, where installed.** The renderer asked for "Times New Roman" and "Courier New"; Poppler on macOS draws the classic faces, so excise now matches it more closely (median differing pixels on substituted-font pages against pdftocairo 0.0049 to 0.0016, against mutool 0.0117 to 0.0098; no page changed verdict). Windows and Linux keep the old families.
- **In single-page view, View ▸ Show Annotations, Show Comments, Show Form Fields and Links, Highlight Form Fields and Reveal Hidden Annotations redraw the page at once** (#2088). The page was redrawn from the cached image made with the old setting, so the change showed only after turning the page or zooming.
- **On Windows and Linux, menu items that need a document are disabled when none is open** (#2048). Save, Save As, Sign Document, Close Document, Find, Select Text Mode, Typewriter Mode, the page, rotate and export commands, Enable Redaction Mode, the zoom commands and Continuous Scroll were enabled with no document, and choosing them did nothing (Enable Redaction Mode turned the mode on). Each now takes the same document gate as the macOS menu; Copy Selected Text and Apply Redaction need a document and their mode. Combine Documents, Ignore Document Restrictions and the sidebar and overlay toggles stay available, as on macOS. Keyboard shortcuts are unchanged.
- **`--close-width` and `--fixed-marker` no longer move text off its margin, or leave a gap unreported, on tables of contents, dot leaders and form fields** (#1751). A table-of-contents entry whose neighbour is indented was read as right-aligned: its number moved right by the removed width, off the margin, with no note (`pdfjs/issue14847`: 59.1 pt). It now keeps its margin, and its short end is reported. The same applies to a justified paragraph's indented first line. A dot leader set one dot per operator, as on IRS forms, was cut in two: the dots before the cut moved and the rest stayed, so one leader space was wider by exactly the removed width, with no note (`irs-1040`: 41.5 pt against a 12 pt pitch). The leader now moves as one, and its end, short of the answer column, is reported. A term in a form field's value is removed from the field, but its gap stays where the field's appearance draws it. Width closing does not reach a field's appearance, and this used to come back with no note. A width-closing policy now reports it (`WIDTH NOT CLOSED ... form-field text`).
- **`--fixed-marker` (and the Maximum profile) on a quarter-turned line keeps room for its marker and lays it along the line** (#2062). On text turned by 90°, 180° or 270°, the marker was laid out in page space: two ems across the line, and the removed run's whole extent along it. The run was closed to nothing, so the box covered the kept text after the term and reached toward the neighbouring line. The marker now lies along the baseline from where the removed run began, two rendered ems long and one line across, and the run keeps exactly that room. On the issue's fixture, the marker changes from 48 × 140 pt over `Ref.` to 36 × 72 pt beside it (`[(Name: ) -2000 ( Ref.)] TJ`). The rendered page no longer depends on the removed width. Two markers on one such line, from one redaction or two, each stay in their own gap. QuantizeGap keeps its quantised room on such lines the same way.
- **Underlines, strike-throughs, boxes and highlights follow the text when redaction closes the width** (#1906). Under `--close-width` and `--fixed-marker`, a decoration of a word after the removed one stayed where the word had been, and one spanning the removed word and a neighbour kept its old length, so either stated the removed width. Each edge of such a decoration, drawn in the page or a Link, Highlight, Underline, StrikeOut, Squiggly or Square annotation, now moves with the text at that edge, so a decoration across the gap shrinks to what is left. One taller than the line or reaching past its text (a table border, a rule across the column) stays. A redaction's own marker is such a box, so a second redaction on the same line now moves the first marker with its re-anchored line. On `irs-pub509-2026`, redacting `IRS.gov`, mutool finds 27 underlines left longer than their text under `--close-width` (25 under `--fixed-marker`); now 1 under each.
- **`--fixed-marker` (and the Maximum profile) keeps a centred, right-aligned or justified line aligned** (#1904). The marker was drawn where the removed word began and the line kept its start, so the line's far edge moved by the removed width less the marker's: on `scotus-trump-v-us`, redacting `immunity` moved the right edge of 182 of the 182 justified or right-aligned lines it touched (191 `WIDTH NOT CLOSED` notes), and the marker is 2 em, so the shortfall gave the width. The line is now re-anchored as `--close-width` re-anchors it, and the marker moves with its run. Measured with mutool, marker included: 0 of 182 edges move, and no note is left. Two related misses under both policies are fixed. A justified line whose last word was removed was re-justified by the removed width only, so it ended one old word space short, and that space was set to justify the line with the word in it. The line now ends at its margin. A justified line between a centred heading and a paragraph's short last line was read as left-aligned and not re-justified. An area redaction's FixedMarker box is the area itself and does not move, and its line keeps its start, as before.

- **A self-referencing optional-content graph no longer crashes excise** (#2262). An OCMD whose `/VE` names itself (directly or through an array), a typeless `/OC` wrapper that points at itself, or two OCMDs that list each other made the visibility walk recurse until the stack overflowed, which .NET cannot catch: opening, extracting, redacting or rendering such a file killed the app or CLI. Both copies of the rule (extraction and the renderer) now track the objects on the current path and stop at a modest depth, and a cycle counts as visible, as an unresolvable reference does and as mutool draws it. The two copies also now agree where they differed: a `/Properties` entry that is a bare name is looked up by layer name in the renderer too (it was always visible there), and a reference that fails to resolve is treated as visible instead of throwing.
- **A redacted form field no longer keeps an appearance that still draws the word** (#2259). When a redaction cut a text field's value, the widget's appearance was kept if a separate check found it free of the term. That check had its own comparison: letters and digits upper-cased, with no accent fold and no full case fold. So redacting `resume` (accents ignored, the default) cut `/V (Résumé)` but kept the appearance drawing `Résumé`, and `strasse` did the same to `Straße`. The run reported a survivor and exited non-zero, but every viewer still showed the word. The check now uses the redaction's own rule (`TermMatch`: case sensitivity, accents, separators). It also still counts a copy with its punctuation and spacing removed. An appearance whose font has a `/ToUnicode` and shows a code outside ASCII is never judged free, because a folded term can match such a code there. A case-sensitive redaction now keeps a sibling widget that draws only another case of the term.
- **On a page that is itself a DeviceCMYK transparency group, CMYK paint no longer erases RGB paint under it** (#2250). Shadings, shading and tiling patterns, DeviceRGB and DeviceGray fills and text are painted in RGB and never reached the CMYK copy of the page that CMYK paint composites against. A child group folds that paint in before it composites (#1511, #2201), but the page never did. A `0 0 0 1 K` hairline drawn over a dark shading was composited over white and written back, so it showed as a light seam along every edge of the shaded shapes on pdf.js `bug1703683_page2_reduced`. That paint is now folded in over the area just before a CMYK fill, stroke, image or group reads it. On that page, pixels that differ from mutool by more than 40 levels fell from 820 to 82 at 72 dpi (pdftocairo: 100). Colour folded in this way goes through the approximate RGB-to-CMYK inverse, which is still open on #2193.
- **The macOS Window menu no longer offers Show or Hide Tab Bar** (#1649). The item was AppKit's own tab-bar toggle, but excise draws its own tab strip inside the window, so choosing it did nothing. Where a newly opened document goes is still the Open Documents preference.
- **A date field added to a PDF/A document is saved without JavaScript** (#1508). `AddDateField` wrote the AFDate format and keystroke actions even when the document it was added to was a reopened PDF/A file, so the saved file had `/JS` and failed veraPDF. For a document that targets PDF/A the field is now added without the actions: same name, value, tooltip and appearance, but the date is not auto-formatted. A non-PDF/A document still gets the actions. `excise add-field --type Date` is new and prints a note when it omits them. The GUI has no date-field command, so it has nothing to say yet.
- **Finding every match of a term on a long page no longer slows down with each hit** (#2087). With case-insensitive or accent-insensitive search, each next match was found by walking back over the page text from its start, so finding every hit cost the number of hits times the page length. This affected Find and redact-by-search. The next match now starts where the last one ended. The matches found are unchanged.
- **AES-256 documents without a trailer `/ID` open** (#2248). excise refused pdfium's `bug_644.pdf` with "/ID array missing or empty" before it built the decryption handler, though qpdf and mutool open it. Only R2-R4 mix `/ID` into key derivation; R5/R6 (§7.6.4.3.3, Algorithm 2.A) do not. The check now applies to R2-R4 only. Saving such a file re-encrypts it and writes a fresh `/ID`, as for any file without one.
- **Area redaction reports the images it cut and the images it removed whole** (#2142). An area over a DCT (JPEG) or JBIG2 image deletes the whole image, the part outside the area included, because excise cannot re-encode it with the area blacked out. The area report counted nothing, said nothing in its summary line, and the redacted-copy dialog listed nothing. The report now counts images edited in place (`ImageRegionsRedacted`) and images removed whole (`ImagesDroppedWhole`). The summary line says "N whole image(s) removed", and the redacted-copy dialog lists "image removed whole". What the redaction removes is unchanged.
- **Area redaction no longer warns about text in patterns, soft masks or Type3 glyphs far from the area** (#2065). excise cannot cut an area out of the text inside a tiling pattern, a soft-mask group or a Type3 glyph procedure, so an area redaction reports such text as not scrubbed. It reported every one on the page, wherever the area was. Now it reports those whose text may lie in the area, edges included. Where each can draw is bounded from the page: a soft mask by its group's `/BBox`, a pattern by everything painted while it is the colour, and a Type3 glyph procedure by every glyph shown in its font. A carrier with no bound is still reported for every area: one found inside another carrier, one used where excise does not walk, or one whose glyphs do not fit the bound. What the redaction removes is unchanged.
- **A gray or process-CMYK paint that overprints a spot colour keeps the spot** (#2271). With `/op` or `/OP` on, `.5 g`, or `0 0 0 .5 k` at `/OPM 0`, over a Separation or DeviceN spot sets C, M, Y and K and leaves the spot ink as it was (§8.6.7). A Separation or DeviceN that names only process colourants sets just those. On a page with no transparency group, excise recovered the backdrop's colourants from its RGB and could not tell a spot green from a process green, so it knocked the spot out. On Ghent GWG030 the failure X showed in tests a, b and h; mutool and Ghostscript `-dOverprint=/simulate` show none. A fill or stroke in a spot now records its process and spot shares for each pixel, and a later process-colour overprint over that pixel is recombined from them, within the paint's own clip. Over a process-CMYK backdrop, and inside transparency groups, nothing changes. Images, shadings and text do not take part.
- **An image in a process-colorant DeviceN or Separation space overprints inside a DeviceCMYK group** (#2226). With `/op true`, a `/DeviceN [/Black]` image changes only K and keeps the C, M and Y painted under it (§8.6.7, whatever `/OPM` says). excise painted it through its DeviceGray alternate and replaced every colorant, so on Altona's one-patch-per-page p9 a strip that mutool and Ghostscript draw brown came out grey. This now holds for such an image painted directly by a `/CS /DeviceCMYK` group on a page without a page group, and on a page that is itself a DeviceCMYK group outside knockout groups, where the image now replaces only the colorants it names in the retained CMYK backdrop (#2253). An isolated group invoked under a soft mask overprints too (#2255): the group renders into the same readable bitmap, which is then composited through the mask. A process-colorant image without overprint is still drawn through its alternate space.
- **JPEG 2000 images with an `/Indexed` colour space use the PDF's palette** (#2236). The JPEG 2000 decoder applied the file's own palette and excise drew that result as RGB, so the PDF lookup table and its ICC base never applied. On pdf.js issue12213 the black and blue logo came out light cyan; on Ghent GWG172 the hidden "X" showed. The decoder now reads the raw indices (§7.4.9: the image dictionary's colour space overrides the JPEG 2000 colour information), at full resolution so that indices are never averaged.
- **DeviceN and Separation images with three or four colorants go through their tint transform per sample** (#2231). Every 3- and 4-component image space was converted through a 17-node interpolation lattice, which suits smooth ICC transforms but not an arbitrary tint function. On pdf.js colorspace_sin, cos and atan, whose PostScript functions plot a curve, the curve came out smeared; an 8-period sine across one colorant came out flat grey. The lattice is now kept only when it reproduces the tint transform, checked at the centre of every cell. Otherwise the transform is evaluated per pixel, and the alternate space is converted as an image in that space would be. Smooth transforms render at the same speed as before. A 2000×2000 noise image through a non-smooth transform takes 1.7 s instead of 0.5 s, and its colours are now right.
- **A blend mode inside a non-isolated group drawn with a blend mode of its own sees the backdrop** (#2244, partly). Such a group was drawn as if isolated, so a Screen inside a Multiply group screened over nothing: a blue Screen over a yellow page multiplied to black where mutool and Ghostscript draw yellow. The group is now composited onto its backdrop and the backdrop taken out again (§11.4.4) before its own blend mode applies, with or without a soft mask and inside isolated groups. Knockout groups (`/K true`) are still drawn without knockout, as isolated groups.
- **Patterns inside forms, soft-mask groups and tiling cells are placed in the right space** (#2247). A pattern's `/Matrix` maps to the space of the content stream that uses it (§8.7.2): the form as painted, the soft mask's group as of its `gs`, the outer pattern's cell. excise always mapped it to page space, so under a scaling `cm` a shading drew its end colour across the whole form, and a soft mask built from a gradient drew fully on. On safedocs 0002177 this was the dark band across the banner. The soft mask's group also now gets the CTM in force at `gs`, which it was already drawn in.
- **Redaction removes the term from strings in page content that no operator draws** (#2256). In `(SECRET) 1 0 0 1 0 0 cm` the string is not an operand `cm` takes, so no viewer shows it and no text extraction finds it, but it was still in the saved file, and redaction reported success. The same was true of a string an operator cannot use (`(SECRET) w`), one nested in a `TJ` array or placed after it, the operands before a keyword that is not a PDF operator (inside `BX`…`EX` or not) or before a stray `EI`, operands before an inline image's `BI`, an inline image parameter the spec does not define, a string or a stray dictionary where `BDC`/`DP` take their operands, and operands at the end of a stream, in page content, form XObjects, patterns, Type 3 glyphs and appearance streams. These strings are now a carrier of their own, `--carrier-policy unexecuted-operands=…` (`RedactionCarriers.UnexecutedOperands`), with its own report row. Standard cuts the term out of each string; Maximum empties it. Each operand keeps its place, so nothing any reader draws moves. The audit counts such strings when the carrier is switched off or set to report only. The same carrier now also covers content-stream comments, names no operator takes (`/SECRET 1 0 0 1 0 0 cm`, and keys of such dictionaries), and a keyword that is no PDF operator (`BX (a) SECRET EX`), which were kept as well (#2257). A comment holding the term is dropped. So is such a keyword, with its own operands: masked, it could spell a real operator, and dropped alone it would pass its operands to the next one. So are a name where an operator takes a number (`/SECRET w`) and a token an array or dictionary drops (`<</K SECRET>>`). A name an operator uses as a resource, colour space or marked-content tag (`/F1 Tf`) is never renamed. Instead, after the scrub excise searches every content stream's bytes for the term, and if any remains (such a name, a number, a hex string whose letters are not hex digits) the row reports it rather than reporting the redaction clean.
- **excise reads, and redaction removes, text whose show operator has a stray operand after its string** (#2254). MuPDF draws `(Hello, world!) 5 Tj`, `(Hello, world!) /N Tj` and `[(Hello, world!)] (x) TJ`, using the last string (for `TJ`, the last array) and ignoring what follows it. Poppler and Ghostscript reject the operand type and draw nothing. excise read nothing either, so redaction reported `Redacted 0` and exited 0 while MuPDF still showed the term. The content-stream walk now takes MuPDF's reading for `Tj`, `TJ`, `'` and `"`, so extraction and search find this text and redaction cuts it. A `"` with fewer than three operands is now read with 0 for its missing spacing values. Its text is found, but it cannot be cut, so it is reported as still present (exit 3).
- **Redaction removes text whose show operator has a stray extra operand** (#2252). In `(stray) (Hello, world!) Tj` the operator's operand is the last string, and MuPDF, Poppler, Ghostscript and excise's own extraction all draw `Hello, world!`. Outside a text object, and for some forms inside one, the remover only handled operators with exactly the operands the spec defines, so this text was reported as still present (exit 3) and left in the file. `Tj`, `TJ`, `'` and `"` are now cut from the operand that is drawn. The stray operands are dropped from the rewritten operator, and later text keeps its place. A `"` whose spacing operands are not numbers is still left in place and reported as still present. A stray after the operand is #2254, below.
- **Redaction removes text shown with `'` and `"` outside a text object** (#2249). Such text stayed in the saved file and was reported as still present (exit 3). Each is now written as what §9.4.3 defines it to be, `T*` (after `"`'s `Tw` and `Tc`) followed by a `Tj`, and the marked glyphs are cut from that `Tj`. The line move, the spacing `"` sets and the position of all later text are unchanged. Inside a text object the same split replaces the rebuild these operators went through before, except under a width-closing profile (Maximum), which still rebuilds them.
- **Redaction removes text drawn outside a closed text object, keeps each page's shared content to itself, and counts only what it removed** (#2166). `excise redact` on pdfium's `hello_world_2_pages_split_streams.pdf` left 2 of 4 occurrences readable and printed "Redacted 4". A `BT` that opened before the previous one was closed made the remover skip the first text object entirely. Now a second `BT` ends the open object. A text show with no `BT`, or one after `ET`, is judged on its own and split in place. A `'` or `"` there is split too (#2249). When pages share a `/Contents` stream or array, a page that is edited now gets content of its own. A box redaction on page 1 used to remove the same text from page 2, and a term redaction on page 2 judged content page 1 had already rewritten. The count is taken from the first pass: an occurrence that a later pass found again was counted once per pass. The count no longer exceeds what the saved file lost.
- **Redaction checks no longer depend on where page text breaks words** (#2246). The redacted-copy check matched each term against joined page text. A survivor that page text reads as spaced letters (for example "S E C R E T", tracked with TJ kerning) therefore verified clean. The carrier audit had the same gap. An area mark's captured text can also read a tracked word as "K E S T R E L", and outlines, comments and other carriers were then scrubbed for that spelling and kept "KESTREL". These checks, and the scrub of an area's captured text, now also match the term's letters with every space, hyphen and dash left out of the term and the text, when that spelling stands as a whole run. A removed "Lee" therefore does not re-form from "single entry". Search, and redaction of a term the user typed, keep the user's separator rule.
- **Text in a CIDFontType0 whose program is an ordinary (non-CID-keyed) CFF follows the font's `/CIDToGIDMap`** (#2232). LibreOffice signature appearances embed such a font with a remapping stream; excise drew each CID as a glyph index and showed junk where mutool, Ghostscript and pdftocairo draw "Sune Vuorela" and the "Signed by" block. The map is now honoured whenever the CFF has no CID charset, for drawing and for text extraction alike, so the signature text also copies, searches and redacts (it extracted as `r‚flƒ`, now as pdftotext reads it). A CID-keyed CFF still selects glyphs through its own charset and ignores the map (#515). In the pdf.js and poppler corpora (862 pages, the first four of each file), only this page and the #2235 page changed pixels; across those corpora and the smoke corpus (775 files), only this file changed text. The same map now also applies to extraction from a CIDFontType2 whose program is an OpenType `/FontFile3`.
- **Text past the end of a short `/CIDToGIDMap` stream in a TrueType CID font is extracted** (#2251). With no `/ToUnicode`, excise drew such a CID as its own glyph, as mutool, poppler and Ghostscript do, but extraction dropped it, so search and redaction could not find text that was on the page. Extraction now reads the map with the renderer's rule.
- **CID fonts with an embedded, non-Identity `/Encoding` CMap map codes to CIDs as ISO 32000-2 §9.7.6.2–9.7.6.3 define** (#2181). This changes what excise extracts, draws and redacts for such fonts. Four rules were wrong. Character mappings were keyed by value alone, so a 1-byte code `<29>` took the CID of a 2-byte `<0029>` mapping; they are now keyed by code length. `beginnotdefchar` and `beginnotdefrange` were ignored; they now apply to unmapped codes, are inherited through `usecmap`, and also apply in the shipped Adobe CMaps (90ms-RKSJ-H maps `<00>`–`<1F>` to CID 231). A code with no mapping became the CID of its own value; it is now its notdef mapping, else CID 0. Codespaces were matched longest first; they are now matched shortest first, as §9.7.6.2 reads. That changes only malformed CMaps whose ranges overlap, such as `<00> <FF>` beside `<0000> <FFFF>`: excise now reads them as mutool does, where pdftotext and Ghostscript, like excise before, let the 2-byte range win. An invalid code whose first byte a range claims takes that range's length (§9.7.6.3). A first byte no range claims still consumes one byte, as in mutool, pdftotext and Ghostscript, though §9.7.6.3 (a) says the shortest code length. A secret spelled partly through a notdef mapping was read as the wrong letters, so RedactText found nothing and reported success; it is now found and removed. pdftotext and Ghostscript agree with the new reading of wrong-length and unmapped codes, and Ghostscript with notdef mappings. mutool still keys mappings by value and ignores notdef mappings. Extraction parity measured 310 pages of the smoke and sample corpora; all their Type0 fonts are Identity-H, so it did not exercise this change. `/Identity-H usecmap` now maps every 2-byte code to its own CID explicitly. A CMap with no codespace still decodes 2 bytes at a time, since the spec defines no default.
- **A CIDFontType2 font with an unreadable `/CIDToGIDMap`, or with `/ToUnicode /Identity-H`, is extracted and redacted through the glyphs the renderer draws** (#2261). With a `/CIDToGIDMap` stream that cannot be decoded, the renderer draws identity CID = GID, but extraction discarded the font program's whole Unicode map and read garbage. A search for the text then found nothing, and the redaction reported nothing to remove. Extraction now reads such a map as identity, as the renderer draws it. With `/ToUnicode /Identity-H` and an identity `/Encoding`, excise's renderer draws each CID through the program's Unicode cmap, while the spec and mutool draw GID = CID. The font-glyph scrub (#1920) blanked only GID = CID, so the redacted letters' glyphs stayed in the saved font. It now blanks both, and refuses and reports a program it cannot read or one that has a symbol cmap.
- **The renderer reads a Type0 font's `/Encoding` the way extraction and redaction do** (#2260). The walker and the renderer each resolved `/Encoding` themselves. For a stream that declares no codespace or mapping, extraction read 2-byte codes as their own CIDs, while the renderer kept the empty CMap, which since #2181 maps every code to CID 0, and drew `.notdef`. A stream the parser cannot read but whose codespace is uniformly 1-byte (#659) also decoded 1 byte at a time in extraction only. Both now go through one resolver. Under that 1-byte fallback the font also keeps its `/W` CID widths. For such a broken `/Encoding`, mutool, pdftotext and Ghostscript draw and read nothing; excise still reads and draws the identity codes.
- **Redaction removes a redacted glyph's outline from an embedded Type 1 `/FontFile` program** (#2167, partly). Such a font was left whole and reported as a NOT SCRUBBED font carrier, so the saved file still held the outline of every removed letter. When none of the font's remaining text draws a removed glyph, its `/CharStrings` entry is now deleted from the eexec-encrypted program, together with its line in the program's built-in encoding, its name in the font's `/Differences` and its name in the descriptor's `/CharSet`. A subroutine that only removed glyphs call, whether it holds part of an outline or a set of hints, is emptied; subroutines 0-3, whose content the format fixes, stay. Everything else in the program is kept byte for byte, and binary, hex and PFB framing are kept. A program that holds mostly glyphs the page never draws is a full font, so the glyphs it still lists do not say what was drawn; it is left as it is. In the test corpora, redacting a word with a letter no other word uses edited the Type 1 program in 11 of the 28 documents with such a word and left the font untouched without a font report in 14 (a full font, or the letter was in another font). The PFB, damaged-length and empty-name cases are covered by synthetic programs only. Still reported as not scrubbed: a Type 1 font whose program is a `/FontFile3` (CFF) program, multiple master (MMType1) fonts, and a program the editor cannot read (one in the corpora, whose binary data was re-encoded as text). The renderer's eexec decryption moved into `Excise.Core` so the editor and the renderer share it.
- **Redaction deletes a redacted glyph from a CID-keyed CFF subset whose charset lists only the drawn glyphs** (#2167, partly). Such a font (a `/FontFile3 /CIDFontType0C` program) was reported as a NOT SCRUBBED font carrier: emptying the glyph's outline would have left its CID in the charset, naming the character. Now the glyph is deleted: its charstring, its charset entry and its FDSelect entry go, later glyph ids move down, and its bit is cleared in the descriptor's `/CIDSet`. The charset and FDSelect keep their formats, every kept glyph's charstring and Private DICT are copied byte for byte, and the program is read back by CID before it is used; a program that does not read back, has subroutines, is wrapped in OpenType, has a format 2 charset or has more than one font dictionary is still refused and reported. In the test corpora this cleared the limit in all 15 documents that reported it. In each, MuPDF and Poppler draw every page of the saved file pixel for pixel as they do with the font left whole.
- **A TrueType glyph whose data runs past the end of `glyf` is drawn** (#2235). The last glyph of a Calibri subset ended 2 bytes beyond the table, the macOS font backend rejected it, and the composite digit "8" built from it vanished. Like FreeType, the last glyph is now clamped to the table and any other glyph that crosses its end is empty. Verified on macOS; other backends were not compared before and after.
- **Strokes in a Pattern colour space paint the pattern** (#2229). `/Pattern CS /P SCN` was ignored, so the stroke kept its previous colour, usually black. Path strokes, fill-and-stroke and stroked text now paint the pattern through the stroke's outline, with its width, caps, joins and dashes. Tiling and shading patterns both work. Uncoloured patterns take their tint from the `SCN` operands, and the stroke alpha and soft mask apply. On poppler's stroke-alpha-pattern.pdf the stroke is now the gradient: 192 pixels differ from mutool, down from 18,047.
- **Patterns selected inside a form XObject are placed in the form's coordinates** (#2229). excise read every pattern in the page's coordinates, which shifted gradients and tiles inside forms that are drawn scaled. On pdf.js bug1019475_1 the header stripes drew in a gradient's start colour, nearly white. A pattern selected on the page keeps page coordinates inside a form, as mutool and Ghostscript draw it. Of 154 pages that use patterns or blend modes, 10 changed. The outlined headline text of pdf.js issue20513 and issue19360 now draws in its gradient, as in mutool and Ghostscript. On pdf.js bug1885505 the squiggly underline annotations now sit under their words instead of being offset; they draw darker than mutool's but match pdftocairo's.
- **A blend mode given as an array (`/BM [/SoftLight]`) is applied** (#2230). The renderer read only the single-name form and drew Normal. The content-stream reader took the first entry even when it did not recognise it. Both now use the first name they recognise, with Normal as the fallback (ISO 32000-2 §11.3.5). On pdf.js issue11279 the soft-light overlap matches Ghostscript and pdftocairo.
- **Redaction no longer misses text in content streams whose predictor `/Columns` is wider than the data** (#2186). A Flate content stream with `/Predictor 12 /Columns 100000` decoded to nothing in excise while MuPDF and poppler read its text. Redaction found 0 occurrences and exited 0 when neither mutool nor tesseract was installed, and the term stayed readable in the output. On a page that mixed such a stream with readable ones, the save also deleted that stream's unmarked text. A short last predictor row is now decoded over the bytes that are there, as MuPDF and poppler do. TIFF predictor 2 is now undone at 1, 2 and 4 bits per component; these depths used to pass through raw. Zero or negative `/Columns` and `/Colors` read as 1, as in MuPDF, instead of decoding to nothing. A `/BitsPerComponent` other than 1, 2, 4, 8 or 16 refuses the stream with a named reason: redaction stops and the stream is kept as it is.
- **Cross-reference sections numbered from 1 are renumbered from 0** (#2233). A section that starts at object 1 with the free-list head (offset 0, generation 65535) made object 1, often the page scan, read as free, so the page drew blank or partly blank. mutool, pdfium and pdf.js do the same.
- **Images with a soft mask under a mirrored placement are no longer drawn flipped** (#2245). A downscaled masked image lost the sign of a negative `d` or `a` in the placement matrix.
- **Extracted and copied text breaks words where MuPDF and poppler do** (#2242). The word-space bar was a fraction of the `Tf` operand, which is 1 under the common `1 Tf` + scaled-matrix idiom (PageMaker, InDesign, Acrobat OCR layers), so tracked and kerned letters split ("Fr om", "k u m u l a t i f"). It is now 0.15 of the glyph's rendered em, per pair of glyphs, which also separates pdfTeX words set with TJ kerning ("andDEXaredoing"). Character spacing (`Tc`) between 0.15 and 0.25 em still counts as tracking, so letter-spaced words read whole as before. Text set with a negative font size under a flipped matrix no longer reads as turned, and `ﬁ`-style ligatures are spelled out in page text and copies. On 521 pages of the producer-sampled corpus, agreement with MuPDF rose from 94.8% to 97.3% of words and with poppler from 93.3% to 95.3%; stray fragments fell from 14,932 to 5,673.
- **Scanned pages drawn smaller than their pixel size are averaged, not point-sampled** (#2228). Each output pixel now averages the image area it covers, so scanned text and thin lines stay solid at normal zoom. 1-bit stencil masks are averaged at decode too: a 9258×12259 scan page now peaks at 114 MB instead of 961 MB and renders in 1.0 s instead of 1.3 s. Images enlarged with `/Interpolate true` are smoothed (#2227); others stay nearest-neighbour. On 258 changed image pages, perceptual flags fell from 36 to 6, with none newly flagged.
- **CCITT scans with `/BlackIs1 true` are no longer drawn inverted** (#2240). The flag was applied twice, once by the CCITT decoder and again when choosing which stencil bits paint; which bits paint now follows only `/Decode` (§8.9.6.2). Pinned for all 18 combinations of `/BlackIs1` and `/Decode`.
- **DeviceN and Separation colours with a PostScript calculator (Type 4) tint transform no longer draw solid black** (#2239). The interpreter lacked `gt` and 21 other §7.10.5 operators; all are now supported, dividing by zero clips to the function's range, `round` rounds .5 up, `not`/`and`/`or`/`xor` tell booleans from integers, and inputs are clipped to `/Domain`.
- **Shadings and tint transforms whose function arrays are indirect objects no longer draw black** (#2238). Every value in a function dictionary is read through one resolving reader.
- **Non-embedded fonts excise does not recognise (Verdana, Tahoma, Garamond and others common in Office PDFs) are drawn in a substitute chosen from the font descriptor** (#2241): bold from the `,Bold` suffix, ForceBold, `/FontWeight` or `/StemV`; serif and fixed pitch from the flags; condensed from `/FontStretch`. Each substitute glyph is scaled to the PDF's width for it, as MuPDF and PDFium do, so wide faces no longer leave gaps inside words ("GAI N Report"). A font installed under the name the PDF gives is used when present. Text positions and extraction are unchanged.
- **A soft-masked non-isolated group no longer darkens a partly transparent backdrop** (#2243). Under a soft mask, a backdrop the group does not paint was counted twice. A half-transparent red bar came out at (255, 96, 96) where mutool and Ghostscript draw (255, 128, 128). This happened inside an isolated group and at page level, whose backdrop is transparent. The group now blends with its backdrop by the mask value at each pixel, as §11.4.4 requires, and the backdrop it leaves untouched stays exactly as it was. Of 469 transparency and soft-mask test pages, 8 changed. On pdf.js bug852992 the changed pixels are less than half as far from mutool as before. The other 7 moved by at most 8 levels, with no change in their average distance from mutool.
- **Non-isolated transparency groups composite onto their backdrop** (#2234), so a Multiply highlight darkens the text under it instead of covering it. One place decides isolation for page content and annotation appearances, with the spec default (`/I` absent = not isolated). A soft-masked group seeds its layer from the enclosing layer instead of copying the whole page. Knockout groups (#2244) are still open.
- **ICC colours follow the PDF's rendering intent, which defaults to relative colorimetric** (#2224). excise always converted through an ICC profile's perceptual tables. It now tracks the rendering intent from `ri`, ExtGState `/RI` and image `/Intent`, starting from the spec default, and reads the matching tables, with black-point compensation for relative colorimetric. It also reads lut8 tables and legacy 16-bit Lab. Ghent GWG132 now draws 56,169,52, against mutool's 57,170,53 and Ghostscript's 55,170,52; it was 60,178,76. Of 143 changed ICC and output-intent pages, the error against mutool fell on 78 and rose on none.
- **JPEG images in Separation and DeviceN colour spaces are drawn in their real colours** (#2223). They were drawn as if they were RGB; the samples now go through the colour space's tint transform, honouring `/Decode` and colour-key masks.
- **JPEGs past the decode ceiling draw reduced or as a placeholder, and a small progressive JPEG can no longer claim 800 MB** (#2225). Indexed, Separation and DeviceN JPEGs past the ceiling now decode at reduced scale. Progressive and arithmetic-coded ones that cannot be decoded within the budget draw a light-grey crossed placeholder, with a render note. Skia's reduced-scale decode used to run before any size check, so a 545-byte progressive JPEG declaring 16000×16000 pixels took 811 MB; it now takes 63 MB.

- **Highlights and other annotations are no longer drawn too faint** (#2218). excise multiplied an annotation's `/CA` opacity into an appearance stream that already carries its own, so an Acrobat highlight at 40% came out at 16%. When the file supplies the appearance, mutool, Ghostscript and pdftocairo all ignore `/CA` (ISO 32000-2 Table 166); excise now does the same and applies `/CA` only to appearances it draws itself. Multiply-blended highlights now blend with the page. Of 33 corpus files with translucent annotations, flagged pages fell from 20 to 1.
- **Small rotated images with soft masks keep their shape** (#2197). A soft mask under a quarter-turn was sized from the matrix's scale terms, which are zero there, so it shrank to one sample and the image drew unmasked: a "not compatible" symbol drew as a red blotch.
- **Very large JPEG scans draw instead of vanishing at high zoom** (#2187). A valid JPEG whose full decode would exceed the 512 MiB decode ceiling is now decoded at 1/2, 1/4 or 1/8 scale, whichever fits, and never larger than the draw needs. The ceiling itself is unchanged; progressive, non-interleaved and truncated JPEGs past it are still refused.
- **JPEGs drawn at less than half size are no longer black or a flat colour** (#2222). The JPEG library returns all-zero samples whenever it is asked to decode at reduced scale; excise now decodes at full scale and averages blocks as rows stream past.
- **`null`, `true` and `false` inside content-stream arrays are kept** (#2199). The shared content-stream parser dropped them, shifting every later element: an inline image's `/DP [null <<…>>]` handed its predictor to the wrong filter and drew noise, and a redaction rewrite would have written the shortened array back out.
- **A damaged page tree that points at the cross-reference stream no longer shows a blank page** (#2185). excise never takes a stream as a page-tree node; when the tree then yields no pages, it recovers the file's live `/Type /Page` objects by scanning, so the real page draws and its text can be searched and redacted. Such a document refuses page edits, and saving it is refused because the saved tree could not reach the recovered pages.
- **RGB and grey drawn into CMYK groups and pages get the right colour** (#2219, #2220). Folding RGB into CMYK used `k = 1 − max`, which did not invert the DeviceCMYK conversion; it now solves against that conversion, and exact greys become pure black ink as the spec says. ICC-based RGB or grey proofed into a CMYK output intent is drawn back through that intent's profile. GWG133 and the Ghent V50 ICC-CMS text now match mutool and Ghostscript; of 101 changed CMYK pages, flagged fell from 10 to 7 with none newly flagged.
- **Text in fonts the PDF does not embed is decoded through the font's real encoding, so it draws, copies, searches and redacts correctly** (#2210, #2212, #2213, #2214, #2215, #2216, #2178). A simple font maps each byte to a character through its `/Differences`, then its `/BaseEncoding`, then the font's own built-in encoding (ISO 32000-2 §9.6.5). excise guessed in four separate places (text extraction, character positions, the renderer's widths and its glyph choice), each with its own default. Now one step does it for all of them.
  - Helvetica, Times or Courier with no `/Encoding` read Adobe's StandardEncoding as the spec says, not Windows' WinAnsi. Curly quotes and ligatures now come out right, and on one real document a search, and therefore a redaction, for "profile" now finds the word it used to miss (#2213).
  - Symbol text draws and copies as Greek and math symbols instead of boxes and Latin letters (#2214). ZapfDingbats uses its own table; form checkboxes that copied as the digit "4" now copy as ✔, and 55 dingbats that were drawn one position off are now right (#2210).
  - Unused WinAnsi codes are bullets, as the spec says, instead of nothing (#2215). Embedded Type 1 fonts declared WinAnsi or MacRoman draw the glyph the PDF names (#2212). Character and word spacing now move glyphs in non-embedded TrueType standard faces (#2216). MacRoman code 0xCA, a space, is one space wide in Times, not two and a half (#2178).
  - Standard-font widths now come from Adobe's Core 14 AFM files by glyph name (same values as before at every code the old tables covered).
  - Across 4,918 corpus PDFs, 30 pages changed text and no page lost a word mutool extracts; 40 rendered pages changed, every one closer to mutool.
- **Gradients stop where the PDF says they stop** (#2209, #2217). Axial and radial shadings painted their end colours past the end points even when `/Extend` was off, its default. A gradient now paints only its own range plus each side `/Extend` turns on: pdf.js ShowText-ShadingPattern.pdf stops at x = 470 like mutool, a radial cone draws its full shape instead of only its end disk, and a shrinking sphere draws instead of vanishing. Of 808 corpus pages with shadings, 8 changed, all toward mutool and Ghostscript.

## [3.21.0] - 2026-12-17

### Changed

- **PDFs that name Helvetica, Times or Courier without embedding them no longer fall back to a generic sans on machines that lack those fonts** (#2191). excise now bundles the Liberation fonts (Sans, Serif, Mono, four styles each; SIL Open Font License 1.1, unmodified 2.1.5 release files), which share the standard fonts' advance widths. The system's Helvetica, Arial, Times, Courier or a metric-compatible clone (Nimbus, Tinos, Cousine and others) is still used first, so macOS and Windows draw these fonts as before; Liberation is used only where the system has none of them, as on a minimal Linux install. A font that can reach a character Liberation lacks (CJK, for example) keeps the system font. Symbol and ZapfDingbats have no permissively licensed equivalent and still use the system font. Adds about 4 MB to each package.

### Fixed

- **Bytes that name no character in Helvetica, Times or Courier text no longer draw boxes or push the rest of the line right** (#2208). In a standard font the PDF does not embed, a byte such as 0 that the encoding leaves empty was drawn as the system font's missing-glyph box and moved the next character 556 or 600 thousandths of the font size along. mutool and Ghostscript draw nothing and move it by the font's space width (278 in Helvetica, 250 in Times). excise now does the same, in rendering and in the character positions that selection, search and redaction use. pdfium bug_425244539.pdf's "hello" moves 92 pt left onto the reference position, and pdf.js issue18059.pdf's alphabet line is no longer spread out.
- **Chinese, Japanese and other text in fonts the PDF does not embed is drawn as the right characters** (#2207). A Type 0 font whose program is not in the file was drawn by looking up each character ID as a glyph number in the substitute font, where those numbers mean something else: Chinese and Japanese came out as stray Latin glyphs, Cyrillic as nothing, and a veraPDF "Hello World" as "Fcjjm U mpjb". When the font says which Unicode character each code is (its `/ToUnicode` map, or the registered Adobe character collection), excise now draws that character, in the system's Chinese, Japanese or Korean font where the collection needs one. A font that says nothing about its characters is drawn as before, since no reference renderer agrees on what it shows. Of 671 corpus pages that use substitute fonts, 8 changed; no page that matched the reference renderers stopped matching.
- **Math symbols and footnote marks in TeX papers are drawn, copied and found by search and redaction** (#2205). excise knew about 309 glyph names, a subset of the Adobe Glyph List. A symbol font that names a glyph outside that subset through `/Differences`, as TeX's CMSY does for `asteriskmath` (the `∗` author mark), `minus`, `lessequal` and others, decoded to nothing, so the renderer dropped the glyph and text extraction left a control character. excise now bundles Adobe's full glyph list (`glyphlist.txt`, BSD-3-Clause, unmodified; see `Excise.Core/Resources/AGL/LICENSE.md`) for names the curated table lacks; the two agree on every name they share. A second defect left those glyphs blank: pdfTeX writes `.notdef` last in a Type 1 program, and for a symbol subset excise could not tell how the font backend renumbers glyphs, so it chose wrong. On pdf.js issue12337.pdf all 16 footnote marks now match mutool.
- **Type 3 fonts with character or word spacing are laid out correctly** (#2206). `Tc` and `Tw` were multiplied by the font size, so at 10 pt a word spacing of 50 moved the next word 500 units, often off the page. pdf.js Type3WordSpacing.pdf now matches mutool line for line.
- **A character the font gives no width no longer shifts the rest of the line in selection and redaction boxes** (#2184). For a font with `/Widths`, a code outside its range takes the descriptor's `/MissingWidth`, which defaults to 0 (ISO 32000-2 §9.2.4). The text walker used it only when it was above 0 and otherwise used standard metrics or 600, so an undefined space in a Type 3 font put every later letter 6 pt to the right of where mutool and the renderer draw it.
- **CMYK colours look like they do in other PDF readers** (#2193). excise drew DeviceCMYK with a hand-made formula that was far from every reference renderer: a median colour difference (CIEDE2000) of 14 from mutool and Ghostscript on random CMYK colours, with dark mixes drawn navy (the blue text of IRS forms, for one). It now uses PDFium's conversion, a 9×9×9×9 table of the US web press (SWOP) that Chrome uses, with its values unchanged and its lookup translated to C# (BSD-style license; see `Excise.Core/ColorSpaces/LICENSE-pdfium.md`). The median difference is now 0.5, about what mutool and Ghostscript differ from each other. The same conversion is used for fills, text, images, CMYK groups, unreadable CMYK ICC profiles and the redaction audit's fill-colour verdicts. On the 682 corpus pages whose rendering changed, flagged pages fell from 115 to 16; one page, RGB overprint on a CMYK page, became flagged.
- **Text in embedded fonts is placed at the widths the PDF gives, so justified book text no longer breaks words apart** (#2195; renderer half of #2175). Inside one string the renderer placed glyphs by the font program's own advances, while the cursor between strings moved by `/Widths`. Where a subset's widths disagree, as in freeculture.pdf's ACaslon, words split at every `TJ` adjustment ("pour ed", "R CA"). Glyphs now sit at the `/Widths` positions, the same ones the text walker uses for selection and redaction boxes. All 270 affected freeculture pages now match the reference renderers.
- **Ligatures in LaTeX documents (fi, ff, fl, ffi, ffl) are drawn, found by search and removed by redaction** (#2200). A Type 1 font with no `/Encoding` uses the encoding built into its program, where TeX puts the ligatures at codes 11-15; excise read those codes as WinAnsi control characters, so "nonprofit" showed as "nonpro t", extracted as "nonprot", and a search or redaction for the word missed it. Both extraction and the renderer now follow the program's own encoding, also for `/Differences` without `/BaseEncoding`. Across the 4,920-file test corpus five files extract differently, each now closer to MuPDF (foss-primer.pdf: 791 missing letters to none).
- **Text and gray fills inside CMYK transparency groups are drawn on pages that are themselves CMYK groups** (#1534, #2201). On such pages the renderer assembles each group from a CMYK copy of its pixels, but text and gray or RGB fills were copied into it only when the group also contained a shading, so they came out blank. The Ghent PDF Output Suite 5.0 test pages lost every title, label and footer of their placed patches. Six of their pages now match the reference renderers' text; no page in the 55 corpus files with such groups got worse.
- **CFF fonts and Type 1 fonts using StandardEncoding decode by their own encoding, so their ligatures and quotes are found by search and redaction** (#2202). This completes #2200's rule for the two remaining font kinds: a compact (CFF, `/FontFile3`) font program's own encoding table, and a Type 1 program that declares StandardEncoding, where 0xAE is "fi" and 39/96 are curly quotes. excise read both as WinAnsi, so pdfium's bug_1029.pdf extracted "notification" with a control character instead of "fi", and redacting the word found nothing. Four corpus files extract differently, each now closer to MuPDF. Three veraPDF test pages whose math symbols were drawn wrong now match the reference renderers.
- **Non-embedded Times text: the italic "f" draws as an f, and apostrophes no longer leave a gap** (#2196). Squeezing a substitute glyph to the PDF width used its ink width, so an italic f, whose ink overhangs its advance, was pressed into a bar. And code 39 in a WinAnsi font took quoteright's width instead of quotesingle's ("don' t"). Affects older office PDFs that name Times without embedding it, such as producingoss.pdf.

## [3.20.0] - 2026-12-14

### Changed

- **New app icon: a white lowercase "e" on a teal tile, its left wall cut through at crossbar height** (#2169, #1827). It replaces the dog-eared page, which read as a generic document file and lost its one distinctive stroke below 48 px. macOS gets its own master on Apple's icon grid; Windows and Linux get pixel-snapped 16, 24 and 32 px drawings, every size from 16 to 512 px, and a GNOME symbolic icon. The README shows a matching wordmark.

- **GUI tests wait for the single-page view instead of a fixed delay after switching editing mode** (#1488). Form-authoring, freehand, line/arrow, polygon, redaction-drag and text-selection drag tests now wait through `SinglePageViewerWaits` (page image present, loading finished, `ZoomHost` sized) before clicking. Tests only; no product change.
- **The tab strip's list of tabs is built from plain records** (#2150). `DocumentTabsViewModel.OverflowMenuItems` returns `MenuEntry` records and the flyout templates them with the same `MenuEntryStyles`, so `DocumentTabsViewModel` no longer imports `Avalonia.Controls` or `Avalonia.Automation`. The list looks and behaves as before.
- **Recent Files and the Window menu are built from plain records, not view-model MenuItems** (#2150). `RecentFileMenuItems` and `OpenDocumentMenuItems` are now `MenuEntry` records (header, command and parameter, enabled, radio and checked, tooltip, accessible name); `Views/MenuEntryStyles.axaml` makes each a MenuItem in the view. `MainWindowViewModel.Session.cs` no longer imports `Avalonia.Controls` or `Avalonia.Automation`. The menus look and behave as before.
- **Drag-and-drop no longer hands the view-model platform storage items** (#2150). The window's drop handler resolves the payload's local PDFs with `DroppedPdfResolver.ResolveAllPdfs` and passes paths; `MainWindowViewModel.OpenDroppedFilesAsync` decides from those (every PDF in a workspace, else the first), so `Avalonia.Platform.Storage` is no longer imported there. No behaviour change.
- **The document-permission gate is its own class** (#2150). `/P` enforcement for GUI actions (the scripting override, Copy/Annotate availability and their reasons, and the refuse-with-a-toast check every gated command calls) moved from `MainWindowViewModel.Permissions.cs` into `DocumentPermissionGate`, behind a two-member `IDocumentPermissionHost` (the parsed document, and telling Print… to re-evaluate). The main view-model forwards the same names, so bindings, scripts and tests are unchanged; no behaviour change.
- **Document Security is its own class** (#2150). The set/change/remove protection flow (the no-document guard, the confirmation, the save picker and its suggested name, and the writes that carry the source's `/P` and `/EncryptMetadata`) moved from `MainWindowViewModel.Security.cs` into `DocumentSecurityActions`, behind a two-member `IDocumentSecurityHost` (the document name, and showing the dialog over the window). `Avalonia.Platform.Storage` is no longer imported there. The main view-model forwards `ApplySecurity` and `RemoveProtection`, so the command and tests are unchanged; no behaviour change.
- **The XFA form banner is its own view-model** (#2150). Classifying the open document, the laid-out / incomplete / certified wording and the certification-removed toast moved from `MainWindowViewModel.Xfa.cs` into `XfaNoticeViewModel`, behind a one-member `IXfaNoticeHost` (the open document). The main view-model forwards the same names and constants, so bindings and tests are unchanged; no behaviour change.
- **The type-over style inspector is its own view-model** (#2150). Font size, colour and alignment for the active box moved from `MainWindowViewModel.TypewriterStyle.cs` into `TypewriterStyleInspector`, behind a five-member `ITypewriterStyleHost` (typewriter mode, the boxes, find a box, record an undoable edit, refresh edit state). The main view-model forwards the same names, so bindings and tests are unchanged; no behaviour change.
- **Reveal Hidden Text is its own view-model** (#2150). The page scan, its cancellation and the stale-result guard moved from `MainWindowViewModel.HiddenText.cs` into `HiddenTextRevealViewModel`, behind a three-member `IHiddenTextHost` (document loaded, file path, page index). The main view-model forwards the same property names, so bindings, the macOS menu and tests are unchanged; no behaviour change.
- **Tests in Core, Cli, Avalonia and Ocr find fixtures through `TestRepoLayout`, not their own directory walks** (#1775). Twenty hand-rolled locators (unbounded `BaseDirectory` climbs, a `CLAUDE.md`-anchored walk, a `../../../../test-pdfs` chain) now resolve through the one shared locator, so a worktree sees the same corpora as the main checkout. Same 8698 tests; `LzwEarlyChangeTests.RealLzwImageStream_DecodesCompletely` ran as a skip from a worktree before and runs now.
- **Tests in Rendering and `CorpusScanClassificationTests` find fixtures through `TestRepoLayout`, not their own directory walks** (#1775). About 45 hand-rolled locators (`BaseDirectory` climbs, an 8-step bounded climb, `CLAUDE.md`-anchored and `../../../../test-pdfs` chains, `Directory.GetParent` loops) now resolve through the one shared locator. Measured on 35 affected Rendering test classes from a worktree: 154 passed / 28 skipped before, 180 passed / 2 skipped after (the two left skip because mutool reads too few glyphs, not because a fixture is missing).
- **`scripts/test-all.sh` runs the strict render-quality scan over the smoke and federal corpora** (619 pages, about 6.5 minutes with warm render caches). `RenderQualityStrictScanTests` runs `render-quality-scan --strict-contracts` in process with the same settings as `bench/run-render-quality-scan.sh` and fails with one line per page that departs from its contract. It is not part of the push check; the full contract set stays on demand through the bench script.
- **Every rendering fixture has a rendering contract.** 917 PDFs (1,236 pages) in the pdfua, pdfium, ghent, altona, itext, pdf20, encrypted, xfa-real, generated-regressions, pdfjs and poppler corpora had none, so the render-quality scan never compared them; they now do, and the 205 Isartor contracts are gone (Isartor is validated against veraPDF instead). `RenderingContractCoverageTests` fails when a PDF in a rendering corpus, or one of its pages, has no contract; the corpora that are not rendering fixtures are listed in the test with their reasons.
- **The Isartor PDF/A-1b suite is tested for what it is for.** `IsartorPdfA1bValidationTests` runs veraPDF once over the 204 deliberately non-conformant files and asserts each is rejected and that the clause named in the file name is among the failed rules; 17 files where veraPDF reports a neighbouring clause are pinned to the exact clauses it reports. The Isartor fixtures are being taken out of the rendering comparison.
- **One active tool at a time, by construction** (#2149). The eight tool and mode flags (redaction, text selection, typewriter, forms, path, shape, sticky note, markup) were separate booleans whose setters each switched the others off; they are now one `ActiveTool` value. Visible differences: switching to the continuous view also leaves the line/arrow/polygon drawing tool, as it already left the others; the shape tool no longer blocks restoring the continuous view when it is closed; turning text selection off also disarms an armed highlight.
- **Undoing an annotation delete is one Core call** (#2158). `PageAnnotationsSnapshot.Capture` and `Restore` (new public API in `Excise.Core`) save and put back a page's `/Annots` array and a widget's place in the form's field tree, replacing code that edited those PDF objects directly inside the main view-model. Nothing changes for users.
- **`Excise.Core` publishes the command metadata and the XFA image-decoder interface** (#2156). `PdfCommandRegistry`, `PdfCommandMetadata` and `PdfCommandParameterMetadata` (the command list the GUI, CLI and accessibility layer share) and `IXfaImageDecoder`, `XfaDecodedImage` and `XfaLayoutOptions.ImageDecoder` (so a host can supply PNG and BMP decoding for XFA forms) were internal and reached through `InternalsVisibleTo`. They are now public API. Nothing changes for users.
- **The viewer starts in plain reading mode: text selection is opt-in, and dragging pans the page.** A click or drag no longer selects a letter until you turn on Select Text, and closing another tool no longer turns it back on. With no tool active, dragging with the left button scrolls the page (the middle button still pans in every mode). The mouse pointer is a normal arrow over the scroll bars, even in text-selection mode.

### Fixed
- **Saving a damaged file whose page tree points at the cross-reference stream is refused instead of writing a file with no pages** (#2141). When the Catalog's `/Pages`, or a page in the tree, is the file's `/XRef` or `/ObjStm` stream, the writer omitted it as bookkeeping and saved the Catalog alone, reporting success. The save now fails with a `PdfParseException` before anything is written, and `Save(path)` leaves the target file untouched. qpdf finds no page tree in such a file either. excise still shows the cross-reference stream as a blank page when opening it.
- **An Indexed DCT (JPEG) image draws its palette colours instead of black** (#2182). A `/DCTDecode` image with an `/Indexed` colour space went to the generic JPEG decode, which paints the JPEG's own colours and never reads the lookup table. Its decoded bytes are now used as palette indices (ISO 32000-2 §8.6.6.3); a JPEG with more components than the dictionary declares is read byte by byte, as mutool, Ghostscript and pdftocairo do. veraPDF `6-2-4-3-t01-fail-k` (PDF/A-2b and PDF/A-4) and `t04-fail-b` now draw (231,237,243), palette entry 0, like every reference.
- **Oracle tests fail when their reference tool is missing instead of skipping.** 22 checks against mutool, PDFBox, PDFium, veraPDF and x-ray still used `Assert.SkipUnless(tool.IsAvailable)`, so a machine without the tool reported them green while they checked nothing. They now use `OracleTools.Require` like the rest (CLAUDE.md, "A tool must not be its own oracle"); `EXCISE_ALLOW_MISSING_ORACLES=1` still skips them on the CI runners.

- **A function-based (Type 1) shading under a scaled CTM paints its gradient, not one flat colour** (#2176). The sample grid was sized in user-space units, so a `/BBox [0 0 1 1]` under a 100x `cm` evaluated the function once. It is now sized in device pixels; the Isartor 6-2-3-3-t02 disc matches mutool.
- **Embedded TrueType fonts without a `cmap` table draw their glyphs** (#2177). Such a program maps no character to a glyph, so every code drew a `.notdef` box (pdf.js TrueType_without_cmap.pdf: four boxes where every reference draws Armenian text). The renderer now looks up each code's glyph name in the program's `post` table, as ISO 32000-2 §9.6.5.4 and the reference renderers do. Fonts with a `cmap` are unaffected.
- **TrueType fonts whose glyph table is stored out of order draw every glyph** (#2179). When a program's `loca` offsets were not in glyph order, the macOS font backend read the affected glyphs as empty. The advances stayed right and the letters disappeared, so pdf.js issue11131 showed "p r ti g" for "Operating Account Consolidated Statement". Such a program is now rewritten in glyph order before it is loaded, the way FreeType-based references and pdf.js read it. Well-formed fonts load unchanged.
- **Raw Type 1 fonts draw the glyphs their encoding names** (#2180). When a PDF's `/Differences` named glyphs but the font program's own built-in encoding was not in Unicode order, excise drew by Unicode through that built-in array, so pdf.js issue14462 showed `.` and boxes instead of "Issue 14462". The renderer now maps the names to the program's CharStrings when the Unicode route would pick another glyph. It also reads PFB-framed `/FontFile` programs and numbers glyphs the way the font backend does (which moves `.notdef` to glyph 0). This is a rendering-only change; text extraction is unchanged. On the 43 pdf.js files with raw Type 1 programs, three pages moved closer to mutool and none moved away.
- **The render caches key "no password" as one value** (#2174). The oracle and excise render caches hashed a missing password as `""` or `null` depending on whether the scan had a password manifest, so a scan over a subset of contracts missed every entry a full scan wrote. Both now key `null` and `""` the same. Entries written with the `""` key are orphaned, so the first scan after this re-renders what it needs.
- **Transparent fills, alpha soft masks, and soft-masked images and shadings render at the right opacity** (#2172). On a page whose transparency group is DeviceCMYK, a `/ca 0.5` fill was drawn solid because the page group's alpha was never composited with the paper (ISO 32000-2 §11.4.7; veraPDF 6-2-10-t03-fail-g: black, now grey like mutool). An `/S /Alpha` soft mask was read as luminosity (Isartor 6-4-t01-fail-a: pale blue, now the deep blue every reference draws). An ExtGState soft mask was ignored on image XObjects, inline images and the `sh` operator, and soft-mask groups were placed in the paint-time instead of the `gs`-time coordinate system (veraPDF 6-2-10-t07-fail-c and its PDF/A-4 copy; pdf.js issue18956, 65,610 pixels off mutool before, 90 after). An image whose `/SMask` is coarser than the image was resampled to the mask's grid (Isartor 6-4-t01-fail-b: a 64x64 image drawn as 2x2).
- **CMYK colours in PDF/A files with an RGB output intent render in the right colour** (#2171). PDF/A-1b requires an OutputIntent even on RGB documents, and excise converted DeviceCMYK through it whatever its colour space, so with an sRGB intent the cyan, magenta and yellow numbers were read as red, green and blue: a pale peach `0.01 0.2 0.3 0 k` drew as near-black blue. The intent's profile is now used for DeviceCMYK only when it is a CMYK profile.
- **Roman-numeral page labels and a few prefix checks no longer depend on the machine's language.** In a Turkish locale the lowercase label "iii" came out as dotless i's; text written into PDFs now always uses the invariant culture, and prefix checks compare ordinally (#2153).
- **Recovery scans no longer read a failed scan as "nothing found" (#2151).** A page of an earlier revision that would not lay out, a page whose thumbnail would not resolve, and an image-layer walk that threw each produced an empty result with no note. They now appear in the report as a partial channel with the reason, the way an unreadable revision already did. The remaining swallowed exceptions in `Excise.Core` carry a one-line reason.
- **A chain of references that loops back on itself no longer hangs** (#2140). An object whose value was a reference to itself (`4 0 obj 4 0 R endobj`), or a longer loop such as 4 → 5 → 4, made reference resolution spin forever at 100% of one core, and cancelling did not stop it. Area redaction under the Maximum profile reached it while collecting the page's fonts, so the redaction never returned. A looping chain now resolves to null, and the page reads as having no content, which is also how MuPDF draws it. Found by the new redact-and-save fuzz test (#984).

## [3.19.0] - 2026-11-29

### Added

- **A Print button in the toolbar, and a way to print a document whose permissions forbid it** (#2093, #2094). The toolbar has a Print button next to Save (it hides on a narrow window before Open and Save do). Document ▸ Ignore Document Restrictions (also in the native macOS Document menu) is a checkable item that, after a confirmation, lets print, copy and the other /P-gated actions run on a restricted document until you turn it off or quit; it is the GUI counterpart of `--ignore-permissions`. The disabled Print button's tooltip points to it.

### Security

- **Hardening from a full-codebase security scan** (#2092, #2096, #2097, #2098). Opening a link now accepts only an absolute http, https or mailto URI and never builds a `cmd /c start` command line (the Windows fallback treated an ampersand in a PDF-supplied link as a second command). Files staged for helper tools (OCR page images, the confidence-check snapshot, JPX decode input, the reference renderers) now live in a private per-process directory instead of the shared system temp folder. `install-from-release.sh` and `.ps1` verify the release's SHA-256 before extracting or removing the existing install. Self-contained and Native AOT publishes now bundle the .NET 10.0.15 runtime and ILCompiler, which fix a Brotli decoder out-of-bounds write reachable through a PDF's `/BrotliDecode` filter (GHSA-p3jp-9v83-76w9, fixed in 10.0.14) and a denial of service (GHSA-3g4v-f5gv-c7xf, fixed in 10.0.15).

### Fixed

- **Every stream decoder refuses a decompression bomb instead of allocating it** (#2104). The 512 MiB decode ceiling that guarded only FlateDecode and LZWDecode now also covers BrotliDecode, RunLengthDecode, ASCII85Decode, ASCIIHexDecode, predictor rows (a hostile `/Columns`), CCITTFaxDecode (`/Columns` and decoded rows), JBIG2 region, symbol and MMR bitmaps and aligned reads, JPXDecode (the codestream's own SIZ size and the opj_decompress output), DCTDecode where excise decodes with libjpeg (the JPEG's own SOF size; the dictionary size on the Indexed path; the optimizer's re-encode, which leaves such an image untouched) and the generic Skia full-size decode. Skia's reduced-scale JPEG decode is not capped: it never decodes more than 8192 x 8192 pixels. The image codecs check their declared size before allocating; JPX counts decoded sample bytes, so its int-per-sample buffers can reach four times the ceiling. A refusal is never returned as empty or truncated output: text extraction from a refused content stream fails with an error that names the ceiling, the renderer's content warning and image diagnostics say why something was not drawn, and CCITT no longer turns the refusal into an empty image.
- **The Linux `.deb` accepts newer ICU libraries, and the amd64 release job is pinned to Ubuntu 24.04.** The package declared `libicu70 | libicu72 | libicu74`, so it could not be installed on a release whose ICU is newer (the amd64 release build floated on `ubuntu-latest` and failed its install check on it). It now also accepts `libicu76 | libicu78`, and the amd64 job uses `ubuntu-24.04` like the arm64 one.

- **An object stream whose index holds an oversized integer no longer escapes `PdfDocument.Open` as a raw `OverflowException`** (#2134). Found by the deep fuzz sweep at 100,000 iterations per seed (seed 9602, iteration 53740); the object-stream index was read with a bare `int.Parse`. It now fails with a typed `PdfParseException`, like the other integer reads in the parser.

- **A checkbox or radio value must be one of its own states** (#2051). `fill-form` stored any name, so `Checkbox=banana`, `=true` or `=1` set `/V` while the box drew unchecked. It now refuses (exit 1) a value that is not `Off` or one of the widget's appearance states and lists the allowed ones. A state written with its leading slash (`/value3`, as the field listing prints it) is accepted. A button with no appearances takes `Off`, the name its producer stored, or, for a checkbox, `Yes`. In a radio group only the widget that draws the chosen state is turned on. In the GUI, checking a box now stores that box's own on-state rather than always `Yes`.
- **Document ▸ Security ▸ Apply keeps a document's unencrypted metadata unencrypted** (Refs #2085). On a file whose encryption leaves the XMP metadata in the clear (`/EncryptMetadata false`), Apply wrote the copy with its metadata encrypted, so indexers and readers that read metadata without the password no longer could. The copy now keeps the source's setting, as it keeps its permissions since #1548. Unencrypted sources and Remove Protection are unchanged.
- **`add-field` refuses a duplicate field name, and an inverted or off-page rectangle** (#2052). A second field with the same full name could not be reached by `fill-form`, and other readers link the two values.

## [3.18.1] - 2026-10-17

### Fixed

- **`excise redact` exits 3 whenever the redaction is not clean** (#2080). In 3.18.0 it exited 0 when the report ended "This redaction was NOT clean" for any reason other than a hyphen- or line-wrapped occurrence: a font or other carrier excise could not scrub, an attachment it could not clean, or text that survived. A script that checked only the exit code treated a leaky output as a success. Exit codes are now 0 clean, 3 not clean, 1 error, the same answer the native library already gave (`EXCISE_ERR_REDACTION_INCOMPLETE`). The report text and the saved file are unchanged.

## [3.18.0] - 2026-10-17

### Changed

- **Whole-word find and redaction treat a combining accent as part of its letter** (Refs #2068). `e` + U+0301 + `cafe` is the word `écafe`, as its precomposed spelling already was, so whole-word `cafe` no longer matches inside it. PDFs from macOS and LaTeX often store accents decomposed.
- **Opening a long document no longer freezes the window** (Refs #2077). On a 455-page book the redaction-mark count and the named-destination map held the UI thread for about 600 ms; the count now runs on a worker and the map is built only when a link needs it (open stall 625 -> 24-68 ms).
- **Applying redactions no longer freezes the window for the whole redaction** (Refs #2074). Apply All redacts a private copy of the document on a worker (the live document is never half-redacted, and a failure leaves it untouched); marks added while it runs are refused with a message. The window still pauses for the snapshot it takes first: 6-14 ms on small documents, about 0.4 s on a 126-page book. The scripted text-redaction runs leave the UI thread as well (UI stall 16 s -> under 45 ms).
- **Redaction allocates less** (Refs #2075). The content-stream writer no longer hashes each operator up to three times per write, and a page's covering boxes are drawn with one parse and one write; a 6-page form redacts with 22% less allocation. Output is unchanged (30 cached reference redactions byte-identical).
- **The NativeAOT macOS app returns memory after a scanned document is closed** (Refs #2072). The bundle's Info.plist now sets the allocator option `MallocSpaceEfficient=1`; closing a scanned PDF settles at about 135 MB instead of 430 MB, with no change in CPU or scroll time.
- **Find and text redaction ignore accents, by default.** Searching for or redacting "cafe" now also finds and removes "café" and "CAFÉ", "resume" finds "résumé", and the reverse: "café" also finds "cafe", since the term's own accents are ignored too. Before, `excise redact "cafe"` left "café" in the file. Only the accents of Latin, Greek and Cyrillic letters (the Unicode combining diacritical marks, whether stored as part of the letter or as a separate mark) are ignored; marks that are part of a letter in Indic scripts, Thai, Japanese and Korean always match exactly, letters such as "ø", "ł" and "æ" are their own letters, and Hebrew points and Arabic vowel marks are ignored as before. Search has a new option, **Ignore accents** (on); text redaction has the same in Preferences ▸ Redaction and `excise redact --exact-accents` turns it off. It applies to page text and to metadata, bookmarks, form fields, annotations and link targets alike, and the redaction report says when it is turned off. It does not apply to Regex search or to `--flatten-ocr`, which rejects `--exact-accents`.
- **Case-insensitive find and text redaction use Unicode full case folding.** With Case sensitive off, "strasse" now finds and removes "Straße", "STRASSE" and "STRAẞE", and "Straße" finds "strasse"; the other letters Unicode folds to two or three ("ŉ", "ǰ", the Greek letters with iota subscript) and the special cases ("ſ", the Kelvin sign) match too. Before, matching mapped one character to one, so redacting "strasse" left "Straße" in the file. A match that covers part of such a letter ("ss" inside "ß") takes the whole letter. It applies to page text and every carrier the term is scrubbed from, in search, `excise redact` and the GUI alike. There are no language-specific rules: the Turkish dotless "ı" does not match "i". With Case sensitive on, matching is exact as before. Regex search and `--flatten-ocr` keep their own case rule.
- **Find and text redaction treat a hyphen and a space inside the term as the same, by default.** Searching for or redacting "open source" now also finds and removes "open-source", "open–source", "open—source" and a compound hyphenated across a line break ("open-" at the end of one line, "source" on the next), and "open-source" finds the same set. Before, search found only the spelling typed, and `excise redact "open source"` left "open-source" in the file while search could show it. Search has two new options beside Whole words: **Hyphen = space** (on) and **No space too** (off; "open source" then also finds "opensource"). Text redaction has the same two, with the same defaults, in Preferences ▸ Redaction and as `excise redact --exact-separators` (turn the first off) and `--match-closed-compounds` (turn the second on); they apply to page text and to metadata, bookmarks, form fields, annotations and link targets alike, and the redaction report says when either is changed from its default. "No space too" is off by default because it can match across words ("pen nest" inside "pennest"). A term with no hyphen or space ("Anderson") matches exactly as before, so a word split by a line-end hyphen ("Ander-" / "son") is still reported, not removed. A hyphenated compound split across a break excise does not join (from one column into the next) is now reported as a hyphen-wrapped occurrence; before, a term with a hyphen or a space ("open-source" included) neither removed nor reported it. The options do not apply to Regex search or to `--flatten-ocr`, which rejects them.
- A saved Preferences choice of "Fixed-size marker, line reflows" from before this release is reset once to the new default (keep layout, wider box), because every settings file saved since 2026-09-27 stored the old default as if it were a choice. Choose it again in Preferences ▸ Redaction ▸ Covering Box Width and it is kept. Every other saved preference, including the Maximum profile, is unchanged (Refs #1715).
- **Redaction no longer moves anything on the page by default** (Refs #1715). A text redaction now keeps every other glyph exactly where it was: the removed text leaves its space, and the covering box is rounded up to a whole em into the space beside it, without covering the neighbouring text, so its width is not a ruler. Before, the default (`FixedMarker`) closed the gap and moved the rest of the line. **The cost:** the removed text's width is still in the file, and a determined analyst with the font metrics can measure it and narrow down what was removed (#1715 recovered 91% of names at rank 5 from that width). To close it, use the Maximum profile (`--profile maximum`, Preferences ▸ Redaction ▸ Output Profile), which still uses `FixedMarker`, or `--fixed-marker` / `--close-width` / Preferences ▸ Redaction ▸ Covering Box Width; the line then reflows. This applies to `excise redact`, batch `redaction.apply`, the GUI, scripting, the native library and `RedactionOptions.Default`; an explicit width flag or `RedactionOptions.Width` is unchanged. Under the default no "WIDTH NOT CLOSED" notes are printed, since no width is closed. An underline, box, strike-through or highlight sized to the redacted word, drawn or as a comment annotation, is still removed under the new default (#1753): an underline below the widened box, or an annotation drawn on top of it, would otherwise show the exact width the box hides. Only a decoration sized to the redacted word and on its line goes; one under the next word, across several words, or on another line is kept, and each removal is listed in the report. A saved GUI preference that names a width policy is kept, except that a `FixedMarker` saved before this release is reset once to the new default (see the entry above).
- The redaction report no longer buries the lines that matter under one "WIDTH NOT CLOSED" line per affected text line. The command line and the redacted-copy dialog now list text that was not removed, attachments and carriers excise could not clean first, then one summary line for the layout notes (how many lines, on how many pages, the largest shift in points). `excise redact --verbose` prints every per-line note as before. The saved report data, the batch JSON and the exit codes are unchanged (#2057).
- The window now uses the operating system's own title bar on every platform instead of drawing a 40-pixel one of its own. Dragging, snapping, double-click zoom, full screen and the macOS proxy icon are the system's; the title shows the document name, with the unsaved-changes mark each platform uses.
- **Pages with large CMYK images render with far less CPU** (Refs #2070). A repeated colour is converted once per band instead of once per pixel, and each colour lookup table is built once instead of once per render thread: a 150 dpi report cover drops from 2.6 s to 0.8 s of CPU (0.71 s to 0.51 s wall), and scrolling a 17-page image-heavy document uses about 23% less CPU. Pixels are unchanged.
- Saving and text extraction allocate less (Refs #1626): the first buffer of every Flate decode without a size hint comes from a shared pool, an XFA form's multi-line field names are read once per document instead of once per page, and redaction reads a form XObject's `Do` names with the shared content-stream walker instead of a second parser. Save round trips allocate about 18% less, text extraction about 22% less, and redaction-save about 15% less in the performance budgets. No redaction result changes.
- **Memory is returned sooner after the viewer trims its caches** (Refs #2071). A trim used to keep the decoded image samples of every page in the visible band, so an idle trim after scrolling back through a large document released nothing; at Background and Warn it now releases a page's samples once all of its tiles are drawn (Critical, which drops the tiles, still keeps the band). After the 30-second idle reclaim, a scrolled 17-page image-heavy document ends about 50-175 MB smaller. The cost: the first zoom of that band after a background trim decodes its images again (one extra band render, about 190 ms of CPU), and a background trim also happens when the window loses focus.

### Fixed

- Text whose letters are each drawn several times on top of one another (the "faux bold by stacking" trick: every letter stamped two or three times a fraction of a point apart) now reads once in page text, Find, the search index, copy and paste, and `excise text`. Before, "Test" stamped three times per letter read "TTTeeesssttt", so Find for "test" did not match it and copy gave the doubled letters; it now reads "Test", as MuPDF reads it. Text redaction already read such a word once and still removes every stamp. Real double letters ("letter", "Mississippi", "seen") are never merged: only copies of the same letter drawn within a quarter of its own width of each other are. A word drawn whole several times over itself still reads as its repeats, as in MuPDF.
- **Privacy:** a text redaction (`excise redact`, `RedactText`) now removes the redacted characters from the embedded font programs and their `/ToUnicode`, `/W` and `/Widths` entries (#1920). Before, a font subset kept every glyph of the removed text, so a short word in a script used nowhere else (a Cyrillic, CJK or Arabic name) could be read straight out of the font, and macOS-printed PDFs kept the removed word in order in `/ToUnicode`. Everything that stays renders and extracts identically. A font the edit cannot handle safely is reported as not scrubbed and left untouched.
- **Privacy:** redacting marked areas in the window (Apply Redactions, and `RedactArea` in the library) now also removes the redacted characters from the embedded fonts, as text redaction does. The text left the page, but the font that drew it kept each character's outline, its width and its text mapping, so a font tool could list the removed characters; a name in a script used nowhere else in the document could be read back in order. A character is removed from a font only when nothing in the document still draws it, and text that stays looks and copies exactly as before. A font excise cannot edit safely is left unchanged and listed under Warnings in the redacted-copy report (#2066).
- **Privacy:** a redaction made from a text selection (right-click ▸ Redact) now also removes an underline, box, strike-through or highlight sized to the selected words, drawn or as a comment annotation with its pop-up note, as text redaction does (#1753). Left in place it showed the exact width the covering box hides. Only the selected run is affected: the same words elsewhere in the document, a decoration under the next word, across several words or on another line are kept, nothing on the page moves, and each removal is listed in the report. A rectangle you draw is not treated as words and keeps today's behaviour (#1905).
- **Privacy:** a comment annotation that a redaction removes from the page (one over a redacted area, or sized to a redacted word) now leaves the file too. In a tagged PDF the structure tree still named it, which kept the annotation and its comment text in the saved file; that reference is now cut and counted in the report, and the annotation's pop-up note goes with it. If something else still reaches the annotation, the report says so (Refs #1753).
- **Privacy:** Reduce File Size no longer removes the record excise keeps on the pages of a dynamic XFA form it laid out. Without it, redacting the smaller copy left the values of the form's hidden fields in the file, and reopening the copy laid the form out a second time with a duplicate set of fields. Other programs' private data is still removed (#2038).
- Text redaction no longer erases a form field's text on pages where the redacted term never appeared. When one field shows different text on several pages, redacting a term from one page used to remove the field's appearance on every page, so other pages lost their text or showed the field's stored value instead. Those pages now keep their text. An appearance excise cannot read well enough to rule out the term is still removed, and the report lists it (#2059).
- **Privacy:** text redaction now removes a redacted term from a form field's pressed and hover appearances when they draw it in a font whose text excise cannot read correctly. Those appearances stayed in the saved file, still holding the term, while the report said it was removed. An appearance that cannot be cleaned is now dropped and listed in the report; the field shows its normal appearance when pressed or hovered (#2043).
- **Privacy:** a form field repeated on several pages (a name or case number in every page header) is now read on every page it appears on, not only the first. Text that the field showed on a later page was not found by search and not removed by text redaction, which reported nothing to remove; redacting a drawn area over the field on a later page also left its text in the file. Each page now reads the field as shown on that page, and redaction cleans it there. A field shown on one page reads as before (#2040).
- **Privacy:** redaction with the Maximum profile now removes link and comment annotations from the file, not only from the page. In a tagged PDF the structure tree still pointed at each removed annotation, so the saved file kept a link's target address and its text, and a term that appeared only in a link target survived. The structure-tree references are now cut and counted in the report, and an annotation that something else in the file still points at is reported as not removed. The same applied on the default profile to hidden comments, which redaction drops whole: in a tagged PDF their text stayed in the saved file (#2045).
- The notice on a form that also contains XFA data no longer says Adobe Acrobat may show the XFA copy of the values instead. Since a fill writes the same value into the XFA data as into the field, the notice now says excise keeps the two in step and lists fields it can't match when you save (#2044).
- **Privacy:** text redaction now removes a phrase that wraps onto the next line in text turned by an angle that is not a multiple of 90 degrees (30 or 45 degrees, for example). Previously such a phrase was either reported as not removed or, in most layouts, neither removed nor reported. Redaction now reads a turned line in the same direction as page text, Find and selection. A term that wraps from one vertical-writing column to the next no longer removes the glyph after it (#1891, #2011).
- Text redaction in text turned by an angle that is not a multiple of 90 degrees no longer removes glyphs from the lines above and below the term. Each line of a match was removed through a page-aligned box around it, which around a diagonal line is a square covering its neighbours: redacting "signed by" in a block turned 45 degrees also removed "he com" from the next line, and the report said clean success. Redaction now decides which glyphs go along the turned line itself. Upright text, text turned by a quarter turn, vertical writing and redaction of a drawn area remove the same glyphs as before (#2055).
- **Privacy:** text redaction now removes a term that a form field's appearance draws outside the field's box, such as the lines of a scrolled multiline text field that the box clips. Search found these lines, but redaction picked the fields to clean by where the match landed on the page, so it cleaned none, reported the term as surviving, and the saved file still held it in the appearance and the field value. Redaction now cleans the field whose appearance drew the match, wherever it landed, and a neighbouring field that the hidden lines overlap is no longer touched. When two fields share one appearance, both are cleaned and both keep an appearance; the shared original is never edited for one field (#2041).
- **Privacy:** changing or clearing a form field that another program (such as Acrobat) had filled no longer keeps the old value in the saved file. The field's old appearance, which drew the old value, used to be saved unchanged, and viewers that do not redraw fields showed the old value. excise now redraws text fields and drop-down lists from the field's own font and size (alignment, comb, multiline and password fields included); a list box or a rotated field instead loses its old appearance and is redrawn by the viewer. A rich-text value is removed with the old value (#2017).
- Sticky-note and FreeText text in Adlam, Hanifi Rohingya or Arabic Mathematical Alphabetic Symbols is now recognised as needing complex shaping, so the viewer declines to draw it unshaped (with the existing diagnostic) instead of drawing plausible but wrong glyphs (#1958).
- `excise redact --carrier-policy` now lists, accepts and documents `page-labels`, `name-tree-keys`, `signatures` and `optional-content`, the carriers the engine already scrubbed and reported; help and parser read one table (#1896).
- Search no longer hangs on a term that folds to nothing (a lone zero-width space or soft hyphen), and surrounding spaces in the term no longer change what it finds, matching what redaction removes (#1848).
- In single-page view, rotating a page now re-renders it. Previously, at a zoom you had set, or after two quarter turns at fit, the page image stayed at its old rotation while search highlights moved to the new one, so highlights were drawn off the text. The page cache now keys bitmaps by rotation, and a rotation clears any text selection on that page (#1983).
- Underline, Strikeout and Squiggly now run along text whose baseline is turned in the page's own coordinates, as on a scanned landscape page: the page is rotated 90 degrees and its text turned back, so it reads upright. Previously the line was drawn across the end of the word. The line direction comes from the marked glyphs. Upright text produces the same output as before (#1984).
- Scripted text redaction (the `.csx` harness) now runs the same redact-a-file workflow as `excise redact` and reports the same thing: verified count, survivors, hyphen- and line-wrapped occurrences, NOT SCRUBBED carriers and attachments, available as `LastTextRedactionResults`. It opens password-protected sources with the document's password, and no longer re-saves through a second safety pass that stripped all document metadata wholesale; the term is scrubbed from every carrier as on the CLI (#1501).
- Typewriter text saved on a rotated page now reads upright inside the box drawn on screen. Previously it was laid out in the page's unrotated coordinates, so on a page rotated 90 degrees it ran down the screen and out of the box. Pages that are not rotated produce the same output as before (#1985).
- Text turned by its own text matrix or by the page's coordinate transform, such as a header turned 90 degrees on a rotated page, is now extracted as one line. Find matches its words, `excise text` prints it as one line, and dragging across a word copies that word. Previously each glyph was extracted as its own line, so Find "Parklands" returned nothing on pdf.js `issue14497.pdf`. Redaction already removed such text and is unchanged. Upright text is extracted as before (#2008).
- **Privacy:** a removed page no longer stays in the saved file. Previously, if anything else in the document pointed at the page (a bookmark, a named destination, a link on another page, the open action or a tagged-structure element), Save kept the whole page: its text, fonts, images and annotations, readable with any PDF object tool. This happened on every save path, including encrypted saves. Save now removes those references: a bookmark to a removed page goes nowhere. It also removes a form field whose only widgets were on removed pages, so the field's value is not saved. Extract Pages was not affected. The fix also covers the placeholder pages an XFA layout replaces (#2012).
- **Privacy:** on a tagged PDF, a removed page's structure elements no longer stay in the saved file. Previously each kept its own text (replacement text, alternate description, expansion and title), which is often the removed page's text. Save now drops every structure element with no content on a kept page, with its parent-tree and ID-tree entries. An element that also has content on a kept page stays with that content only, and loses its replacement text, alternate description, expansion and title, since those described the removed part too (#2014).
- Filling a static XFA form (such as the IRS W-9 and W-4), with `excise fill-form`, Save Filled Copy or the form fields in the viewer, now writes each value into the form's XFA datasets as well as the AcroForm field. ISO 32000-2 Annex K.2 requires the two copies to agree. Previously only the AcroForm value changed. XFA readers such as Acrobat rebuild the form from the datasets, so they showed the old or empty value, and the old value stayed in the file. The value is written to the data node the field binds to. This covers text, check boxes (including boxes that share one data node), radio groups, choice lists, cleared fields and missing data nodes. Only the datasets packet changes. A non-empty `form` packet (saved form state) is reset to empty. `fill-form` warns about any field it could not map. Dynamic XFA forms are unchanged (#2013).
- Bates numbers now land where the position names on the page you see. Previously the stamp was laid out in the page's raw MediaBox: on a page whose MediaBox does not start at (0,0), or that has a CropBox, it was drawn outside the visible area (invisible), and on a page rotated 90, 180 or 270 degrees it sat on the wrong edge, turned sideways or upside down. The number now reads upright inside the CropBox on every page (#2047).
- **Privacy:** `excise redact --profile maximum` now applies the Maximum profile's carrier policy. Before, the command always handed the engine the all-strip policy that an empty `--carrier-policy` list parses to, so page labels, structure-tree text and every other carrier Maximum removes whole were only stripped of the term, leaving the text around it. Naming one carrier with `--carrier-policy` now changes only that carrier and leaves the rest at the profile's mode (#2046).
- Tab and Shift+Tab now move through a form's fields row by row, left to right. Before, two fields on one printed row whose top edges differ by a fraction of a point were visited right to left (Middle name before First name), so on the passport forms fewer than half of the Tab steps followed the order the form's author listed the fields in (#2056).

## [3.17.0] - 2026-10-08

### Added

- excise follows the system light or dark appearance and switches live; Preferences ▸ Appearance offers Match system (default), Light or Dark. Pages are never recoloured (#2002).
- Chrome colours, type and icons come from the Skeptical Engineering design system: theme tokens for Light and Dark with every text pairing at 4.5:1 or better, one moss accent with rust reserved for Apply Redaction, and one outline icon family for the toolbar, menus and Annotation Palette (#1992, #1993, #1827).
- Setting a new open password asks for it twice, and Apply stays disabled until both entries match. "Show passwords" reveals both fields. Encryption behaviour is unchanged (#2001).
- Field labels are linked to their fields, so clicking a label focuses its field; Windows gets Alt+letter access keys in Bates, Security, Make Searchable and Linux Print (#2005).
- New gate `check-chrome-color-literals.sh` (t0) fails a hard-coded chrome colour in a view unless it is allowlisted with a reason (#1827).

### Changed

- Preferences applies each change as it is made and again when the window closes, and has Close instead of Save/Cancel. Settings are grouped into General, Performance, Text, Redaction and Printing with one row per setting and details behind a toggle. The redaction leak warning is always visible. On macOS the window is titled Settings (#2000).
- Dialog footer buttons follow the platform order (Windows: Primary, Cancel; macOS and Linux: Cancel, Primary), and Tab order matches what is shown (#1999).
- Dialogs share one style: footer band, content-sized inputs, per-platform type scale and label placement, InfoBar for success and failure messages, and no title repeated inside the content on macOS (#1997, #2003, #2004, #2006).
- Option lists show plain-language labels instead of enum identifiers (for example "AES-256 (recommended)" rather than `Aes256`); settings files and CLI flags are unchanged (#1998).

### Fixed

- Security and Make Searchable no longer paint a dark palette inside the light app, and "Remove Protection" is no longer clipped (#1997).
- Number boxes are one Tab stop instead of three (#2007).
- The document tab band switches to dark with the rest of the app (#1827).
- UX audit captures wait for each window to be ready and render with the app's real styles, so they no longer record blank or "Searching..." frames; the Windows CI job now runs the platform-conditional UI tests and uploads its captures (#1971, #1996, #2003).

## [3.16.0] - 2026-10-06

### Added

- Deterministic, Git-tracked C# declaration inventories with source hashes, scope exclusions, and added/removed/changed comparison evidence; generated captures require review before baseline adoption, and no code-quality score or release verdict is inferred (#1939).
- Pinned IDE0051/IDE0052 and whitespace diagnostic capture with symbol/file provenance and verification-only ratchet support; formatter and analyzer self-tests catch planted violations. Noncanonical captures are not shipped as an adopted baseline (#1944).

### Fixed

- Setting a page rotation to zero now overrides inherited rotation, preserving upright orientation through save/reopen and Undo/Redo without changing sibling pages (#1981).
- Typewriter saves refuse text that overflows its box before applying any pending text, preserving edits for resizing; Undo/Redo no longer loses its redo history when restored editors report unchanged text (#1978, #1979).
- Removed bare R/T mode shortcuts so typing in typewriter and form editors cannot unexpectedly change mode; the toolbar and menu remain mouse- and keyboard-accessible (#1976, #1977).
- macOS command handlers accept Command-based shortcuts, including Command-G search navigation and Command-Shift-Z redo; menus and command help share platform-specific shortcut notation. Text editors retain navigation and native editing keys (#1977).
- New document tabs explicitly reset the shared viewport after layout, preventing the outgoing reading position from disagreeing with the incoming page counter (#1974).
- Continuous-view composites retained during a zoom scale their page-local placement with the page, avoiding oversized clipped content while replacement tiles render (#1975).
- Queued first-result search navigation cannot override a later result selection, a replacement search, or a cancelled search; deterministic dispatcher-order regressions preserve normal first-result navigation (#1970).
- Reading-order classification uses the extracted writing-mode flag, preserving short vertical columns without misclassifying stacked horizontal digits (#1915).
- Multiline form-field overlays inherit default-appearance font size through parent fields and AcroForm defaults, while respecting local auto-size overrides (#1922).
- File-backed document readers permit atomic replacement on Windows without allowing in-place write sharing; the Windows advisory lane explicitly exercises stale-file protection and symlink saves (#1955).
- MacRoman high-code regression discovery accepts LF and CRLF checkouts without changing encoding expectations (#1956).
- FormCalc ordinal searches and picture loops observe shared script/form/layout deadlines during a call; nested evaluation retains ancestor deadlines, and cancellation or layout-limit failures roll back the active script's value and presence writes (#1923).
- Resumed tiers copy same-commit checkpoint test evidence into the new run directory with provenance; missing or cross-commit TRX evidence causes the test producer to rerun (#1935).
- Large documents construct only visible thumbnail controls, keeping the UI responsive after load and when switching tabs (#1911).
- Soft-masked images now compose at device-target resolution using native pixel spans, reducing image-render memory and latency while preserving reference-render fidelity (#1821).
- Embedded CFF font rejection and empty-outline fallback now reach renderer diagnostics and CLI render warnings, naming the affected font (#1937).
- DeviceCMYK overprint read windows now use the painted stroke outline, preventing wide dashed, capped, joined, or transformed strokes from being clipped (#1932).
- GUI Combine prompts for each password-protected source, preserves the first source's password on encrypted output, and leaves existing output and unsaved edits intact when password entry is cancelled or rejected (#1947).
- Explicit CLI assistive extraction (`--for-accessibility`, or batch `forAccessibility: true`) ignores PDF permission bit 10 and treats bit 5 as set per ISO 32000-2; ordinary extraction still enforces bit 5 (#1952).
- Switching to continuous view while a page turn is still rendering preserves the carried reading position (#1931).
- GUI remove, insert, move, and rotate actions check the shared PDF assemble permission before page captures or file pickers, with a visible bit-11 warning when denied (#1946).
- GUI Extract preserves XMP metadata and output-intent ICC profiles using the same catalog selection policy as split (#1948).
- Shared image and embedded-font resources are revalidated after edits, replacement, or removal before reuse, including soft masks and font programs (#1919).

### Known limitations

- Malformed embedded Type1C recovery differs among renderers, including macOS font substitution in pdf.js `bug1308536.pdf`. This remains a deferred compatibility disagreement, not a confirmed defect or an acceptance of current behavior; raw differential status remains pinned (#1937).
- Extraction from a symbolic font with custom glyph names and no Unicode mapping remains ambiguous in `font_ascent_descent.pdf`. The exact observed cross-tool disagreement is retained and classified, without changing extraction behavior or corpus-wide thresholds (#1953).
- MuPDF plain and structured text disagree on coincident-draw counts in `issue1350.pdf`. Structured MuPDF and independent Poppler corroborate the existing removal report; residual-term and incorrect-count checks remain enforced (#1954).
- GUI interaction coverage still has explicitly tracked gaps (#1484); the exact slow RECAP fixture remains unavailable because its original URL/full digest were not retained (#1670, #1808).
- Workflow allocation/time budgets remain over their historical baselines in extraction and save paths; the measurements stay visible as accepted performance follow-up work, not a new correctness finding (#1626).
- Resting-memory attribution and heap-soak targets remain optimization work, not evidence of a confirmed leak or release-blocking defect (#1804).

## [3.15.0] - 2026-10-02

### Added

- **`Excise.Core` authoring: shapes, clipping and images (#1908, #1909, #1910).** `PdfGraphics` gains `DrawEllipse`,
  `DrawCircle` and `DrawArc` (angles counter-clockwise from +x in PDF's y-up space; arcs are split into pieces of at
  most 90 degrees with the exact control-point formula), `Clip`, `ClipEvenOdd` and `ClipRectangle` (use inside
  `SaveState`/`RestoreState`; a clip set outside them stays on for the rest of the page), and
  `DrawImage(PdfImage, x, y, width, height)`. A `PdfImage` is built from decoded pixels with
  `PdfImage.FromRgb(width, height, rgb, alpha)` or from a JPEG with `PdfImage.FromJpeg(bytes)`, which embeds the JPEG
  untouched (baseline, extended or progressive, 8-bit, gray or colour). Decode PNG and other formats with your own
  decoder and pass pixels; `Excise.Core` deliberately has no image decoder of its own. An equal image drawn on several
  pages is stored once per document (#1918). Output for callers that use none of these is unchanged.
- **XFA forms draw PNG, BMP and GIF images (#1575).** A dynamic XFA form opened in the app now shows its PNG, BMP
  (1-bit included, such as the Government of Canada wordmark on IRCC forms) and GIF images, not only JPEG. TIFF images
  are still listed as not drawn. `Excise.Core` still decodes no image format: the app decodes with SkiaSharp and passes
  pixels; library callers of `ApplyXfaLayout` see no change.
- **Preferences > Forms: "Run form calculations (FormCalc)" (#1570).** On by default. Off, a dynamic XFA form opens
  with the values stored in the file and none of its scripts run. Saved in window.json; applies to documents opened
  after saving.

- **XFA forms look and paginate more like pdf.js's.** A dynamic XFA form now draws the unfocused-field tint, the red
  outline on required fields, round radio buttons and a drop-down arrow on closed choice lists. Text outside
  WinAnsi (Cyrillic, Greek, CJK) uses the first installed wide-coverage Unicode font instead of drawing `?`; no font
  is bundled, so a machine with none still shows `?`. JPEG images in draws and image fields are drawn. Layout now
  resolves `$template` style prototypes and picks paginated page areas by `pagePosition`, and a container's design-time
  minimum height no longer pushes content onto an extra page (#1824). The "clipped" note appears only beyond
  pdf.js's 2 pt fit tolerance.
- **The Keyboard Shortcuts panel writes every chord with macOS glyphs on macOS.** Shift and Control now use glyphs
  like Cmd and Option do; Windows and Linux text is unchanged.

### Fixed

- **FormCalc hardening (#1570).** A `resolveNode` call with a very deep path overflowed the stack and ended the
  process; `Num2Time`/`Num2GMTime` of NaN threw an unexpected error; `Replace` could try to build a string of a
  trillion characters; `resolveNode` and `Eval` no longer get a fresh step budget per call; and all strings a script
  builds now count against one total. Found by the new deterministic fuzz tests; the threat model is in
  docs/architecture/xfa-rendering.md.
- **Text drawn with `PdfFont.FromTrueType` is found by search and text redaction before the document is saved.** Its
  ToUnicode map stayed an empty placeholder until save, so `RedactText` found 0 matches on the live document and
  reported success; only a save and reopen made the text readable. The app lays out XFA forms in memory and the user
  redacts that live document.
- **A multi-line form field's text is sized in the overlay's own units.** It drew at about 6 pt on the IRS W-9's
  `f1_09` in single-page view and did not follow zoom in continuous view.
- **Edit > Cut is a real command**, reachable from automation and AppleScript like Copy and Select All Text.
- **Lower peak memory when rendering.** Images are drawn without Skia copying every decoded bitmap first (about
  17 MB less on the IRS 1040 instructions' cover page, #1804); a DeviceCMYK overprint stroke or dashed fill no longer
  allocates a page-sized mask (#1924); the XFA fallback font (about 23 MB) can be reclaimed instead of staying
  resident for the whole process; and a viewer that leaves the window with a document still open releases its cached
  pages. Pixel output is unchanged except for about 0.001% of pixels on anti-aliased stroke edges in the overprint
  case.
- **Re-attaching the viewer restores its scrolling and viewport tracking.** Both were disposed on detach and never
  resubscribed.
- **DeviceCMYK pages: Hue, Saturation, Color and Luminosity blends follow ISO 32000-2 §11.3.5 (#1528).** In a CMYK space
  the spec complements C, M and Y to RGB, blends, complements back, and takes K from the backdrop (the source for
  Luminosity). Excise ran all four channels through the colour-managed preview conversion instead, which cannot give
  back the backdrop's own ink: a grey Hue-blended over pure black came out lighter and tinted. That drew the "X" the Ghent
  GWG160 and GWG161 pages exist to forbid, in eight cells. Lighten, Screen and Color Dodge inside an isolated group no
  longer take a separate path that applied them to ink values without complementing (GWG162). All ten cells now match
  mutool and Ghostscript and are gated again.
- **A `/Text` note with no appearance and no popup is no longer drawn as a card the size of its `/Rect`.** Since the
  post-it card rework a foreign file's note was drawn at its own `/Rect`, so veraPDF `6-3-3-t01-fail-a`, whose note
  covers the whole page, rendered as a pale-yellow page where mutool, Ghostscript and pdftocairo draw nothing. The
  fallback card is now capped at the largest card excise authors (220 x 150 pt), anchored at the Rect's top-left.
  Notes with a popup, and every note of normal size, are unchanged.
- **ZapfDingbats suit glyphs (club, heart) are no longer drawn horizontally compressed (#1502).** pdf.js
  `issue15716` now agrees with all three references.

## [3.14.0] - 2026-09-27

### Added

- **`Excise.Core` authoring: dash pattern, line cap/join, miter limit and opacity (#1851).** `PdfPen` gains
  `DashArray`/`DashPhase`, `LineCap`, `LineJoin`, `MiterLimit` and `Opacity`; `PdfBrush` gains `Opacity`. Opacity is
  emitted as a page-resource `ExtGState` (`/CA`/`/ca`), deduplicated by value per page. All new state is optional and
  defaulted, so existing callers see byte-identical output. Fixes a real ISO 32000-2 §8.2/§8.6.8 violation found while
  adding this: `Stroke`/`Fill`/`FillAndStroke` used to emit colour and line-width operators *after* the path was
  already under construction; they now buffer the path and write state first, matching `DrawLine`/`DrawRectangle`.
  First consumer: napkin's true-scale technical drawing sheets.

### Security (redaction)

- **The default width-closing policy is now `FixedMarker`**, not the old collapse-and-hide default (#1715, #1725).
  The old default left 91% of a redacted name recoverable at rank 5 just from the gap it left in the layout;
  `FixedMarker` closes the gap and draws a covering box of one content-independent size, so a redaction still leaves
  a visible mark. Explicit `--close-width`/`--fixed-marker`/`CollapsePreserveLayout` callers are unaffected — only
  the default changed. Width-closing now also removes or resizes an underline, box or highlight annotation sized to
  the redacted word, so a leftover decoration can no longer state the word's original width (#1753).
- **A stray or unbalanced `Q` inside a form no longer misplaces the glyphs after it (#1895).** The form flattener
  used to copy a form's content unchanged inside its own `q`/`Q` wrapper; a stray `Q` popped that wrapper early,
  so later glyphs (and later redaction searches) used the wrong graphics-state matrix and a redacted term could
  survive at its true, unsearched position. The flattener now drops a `Q` that would pop below its own entry depth
  and closes every `q` a form leaves open.
- **Marked content and structure-tree carriers are more complete:** a custom key in a BDC property list is now
  scrubbed generically instead of only a fixed named list (#1892); an XObject with no `/Subtype` or a `/PS` subtype
  is now treated as undrawn, the same as one nothing draws (#1893); an MCID reached through a named `/Properties`
  list, not just an inline MCID, now resolves correctly (#1849); a form XObject's marked content is now balanced
  when it is flattened (#1849); an optional-content-group name holding the term is now scrubbed under a new
  `RedactionCarriers.OptionalContent` flag (#1862); a dangling `/Dest`/`GoTo` `/D` naming no destination no longer
  keeps the term (#1862).
- **Phrase matching handles more real layouts:** a phrase wrapping in text rotated by its own text matrix (90/180/270
  degrees) is now matched and reported, not silently missed (#1882); a phrase split across a column break, drawn
  in geometric reading order rather than stream order, is now matched (#1883); crossing whitespace onto the next
  line on a wrap is now consistent whether or not the line happens to end in a space glyph (#1884).
- **A custom Helvetica width-table transcription error is fixed** (code 39 was 221, the AFM value is 222), and
  width lookup for codes 39/96 now resolves by the font's actual `/Encoding` instead of one fixed table, matching
  the authoring side (#1847).
- **The saved-file leak scanner masks `/ID` only when it is a real name token**, not wherever the byte sequence
  `/ID [` appears in a string, comment or stream body — the old masking could blank a string's own content before
  the leak search ran, hiding a real leak from the test oracle itself (#1858).
- **The redaction gate hygiene issues from #1527's class are narrower:** two env-var-gated code paths that used to
  report PASS while asserting nothing now report SKIPPED with a reason, and a per-class pass floor stops an
  all-skip run from reading as green (#1787, #1886, partially).

### Fixed

- **Sticky notes no longer render upside down.** The resting card's text renderer drew every note's text upside
  down and in reverse line order (and the drop shadow fell up-right instead of down-right) — a sign error in the
  #1794 post-it-card code path that the FreeText annotation typesetter never had. Also: the sticky-note edit box
  now sets its text direction (`FlowDirection`) from the note's own text via the UAX #9 first-strong-character
  rule, so typing Arabic or Hebrew into a note edits and displays in the correct direction (#1916).
- **Two W-9-shaped form-field editing bugs:** a small text field styled as a checkbox (type in an "x" to mean
  checked) now centers the mark instead of left-aligning it (#1897); a tall/thick text field now wraps its text
  at a real font size instead of scaling the font to the box's full height and scrolling (#1898, partial — the
  underlying XFA-vs-AcroForm multiline-flag mismatch is plumbed defensively but not confirmed as the root cause
  on every producer).
- **Cut (⌘X/Ctrl+X) is a real menu item**, acting on the focused editable text (form field, search box); it is a
  silent no-op on page body text, matching the #1162 spec decision (#1173).
- **Vertical (Identity-V) CJK text copies as one line per column**, not one line per glyph — `JoinText`'s
  line-break rule read the horizontal-writing axis for every script; it now reads the font's own writing-mode flag
  (#1902, #1204).
- **A scripted redaction now marks the document unsaved**, a scripted save no longer leaves temp files behind on
  multi-term redactions, and a scripted load's timeout actually bounds an already-running load instead of only
  giving up on waiting for it (#1501, partial). A scripted `LoadDocumentCommand` now sets the view model's document
  reference at the source, removing several `#917` mirror-guard workarounds (#1878).
- **The Unsaved Changes dialog's grammar no longer reads "1 page edit that have not been saved"** for singular
  counts (#1806, partial).
- Small polish: the Keyboard Shortcuts panel shows ⌘ notation on macOS instead of always showing `Ctrl+`.

### Known issues

- **Investigated and refuted:** #1629 (a second document lost during a cold-launch race) did not reproduce across
  30 clean-sweep runs plus 22 further runs deliberately widening the race window, including real foreground
  activation matching the original report's exact command. Closed as not reproducible; #1819's harness
  (`scripts/run-cold-launch-double-open.sh`) is merged for future use.
- **Open, deliberately paused pending an objective risk-severity standard (D16):** `--close-width`'s gap-relocation
  rate on real documents (#1751), remaining alignment-aware width-closing gaps — TJ-spaced/shared-`Tw` justified
  lines, ragged-right lines misclassified as justified (#1752), `WidthPolicy.QuantizeGap` (#1754), the new
  `FixedMarker` default's own residual gap on justified/centred/right-aligned lines (#1904), and `unredact --mode
  residue` treating the new default's fixed marker gap as a finding on every redaction (#1907).
- **Open, confirmed, deferred:** a stray `Q` inside a form still corrupts `ContentStreamWalker`/`SkiaRenderer`'s
  saved graphics state on an *unflattened* page — the redaction glyph pass itself is unaffected since it runs on
  the now-balanced flattened stream, but rendering and `page.Letters` are not (#1901). Width-closing decorations
  of moved text, or spanning the redacted term plus a neighbour, keep their old extent (#1906). The GUI's
  mark-then-apply path redacts as an area, so a word-sized mark under the new default keeps the word's width and
  its underline (#1905). After a 20,000-page PDF loads, the UI is unresponsive for 17-18 seconds and a subsequent
  tab switch reads "Untitled" for 10 more (#1911).

## [3.13.0] - 2026-09-26

### Breaking changes (library consumers)

`Excise.Core`, `Excise.Rendering` and `Excise.Avalonia` ship as NuGet packages, and this release closes their public
surface (#1836). The `excise` CLI and the app are unaffected. Source that compiled against 3.12.0 may not.

- **`PdfDocument.Open` takes one `PdfOpenOptions`** (`UserPassword`, `AllowEncrypted`, `OwnsStream`) in place of six
  overloads with loose bool and string arguments. Defaults are unchanged.
- **`RedactText`, `RedactArea` and `RedactAreas` take a `RedactionOptions`.** The overloads with loose flags
  (`drawBlackRect`, `closeWidth`, `overshootBox`, `scrubDocumentCarriers`, ...) are removed. The area overloads used to
  skip the Standard profile pass; they now run it.
- **The redaction engine, parser and writer are internal** (35 Core types): `GlyphRemover`, `LetterFinder`,
  `OperationReconstructor`, `TextSegmenter`, the recovery channel scanners, `PdfLexer`, `PdfParser`, `PdfObjectWriter`,
  `ContentStreamWriter`, `ToUnicodeCMapParser`, `CffSubsetter` and others. `RecoveryScanner` and its result types,
  `ObstructionStripper` and `CarrierTextRecovery` stay public.
- **Parsed models are built only by the parser.** `PdfField`, `PdfEmbeddedFile`, `PdfStructElement`, `PdfOcgConfig` and
  `PdfAcroForm` have internal constructors; `PdfAction`, `RedactedCopySafetyReport`, `RecoveredFinding` and `FitReport` are
  property records (`required` + `init`); `PdfObject.ObjectNumber/GenerationNumber` and the signature and Bates result
  types have internal setters; `VerifySignatures` returns a read-only list.
- **The GUI command catalogue** (`PdfCommandIds`, `PdfCommandRegistry`, `PdfCommandMetadata`) **and Rendering's
  reference-oracle wrappers** (`Excise.Rendering.Differential.*`) **are internal.** Rendering's public API is now the
  renderer, `RenderOptions`, its two exceptions and `PdfImageCodecs`.
- **The viewer control's coordinates cross only as `PdfPageRect`.** `RedactionDrawnEventArgs.Area/RenderDpi`,
  `TextSelectedEventArgs.Area/LetterBoundsDips`, the three `Add*(Rect)` overloads and `InteractionMode.Pan` are removed and
  `PdfPageSlot` is internal. New: `KeepPagesOnScreenUntilRendered` and `FormFieldEditGate`.
- **Duplicates removed:** `PdfName.Decode/ToEncodedString`, `PdfString.ToLiteralString/ToHexString` (use the writer),
  the parameterless `PdfEncryptionNotSupportedException()`, and `PdfRasterRedactionConverter`'s own `dpi` argument (it now
  renders, OCRs and paints at the OCR service's DPI).
- **`Excise.App` exports nothing** (every type is internal) and the Roslyn scripting host is no longer part of the product.

### Security (redaction)

- **One fold for page and carrier matching (#1871).** A carrier value (outline title, annotation, `/Info`, XMP, form value,
  page label, `/ActualText`, name-tree key, text attachment) holding the term with a curly quote, a typographic dash or a
  doubled space survived as "clean" because the page matcher folded those characters and the carrier matcher did not. They
  now share `MatchingNormalization.Fold`; the app's search uses it too, so `O'Brien` finds `O’Brien`.
- **The cut can no longer re-form the term (#1860).** Every carrier that cuts the term out of a string repeats the cut until
  it is gone through one shared mask: `KESKESTRELTREL` no longer leaves `KESTREL`.
- **A name that wraps across a line break is removed from both lines, whatever its length (#1791),** with one box per line.
  Before, the 3+ word case was silently missed and a two-line box wiped out the neighbouring text on both lines. Hyphen breaks
  are still reported, not removed.
- **Maximum removes signature identity (#1861).** Every reference to a signature dictionary goes (`/Perms` DocMDP and UR3,
  `/DSS` with its certificate chain), with a report row. Standard cuts a term in a signature's `/Name`, `/Reason`,
  `/Location` and `/ContactInfo` and refuses (reports) a term inside a certificate.
- **Objects that no content stream draws leave the file (#1868, #1872, #1873).** A form or image drawn only inside a removed
  optional-content layer, and forms and images nothing ever draws, are freed; one that cannot be proven undrawn is kept and
  reported.
- **Maximum flattens forms and removes the field carriers (#1857); page-label prefixes and named-destination keys are redaction
  carriers (#1852, #1853); marked-content `/ActualText`, `/Alt` and `/E` are scrubbed by term (#1854).**
- **A form excise cannot decode is reported and kept instead of aborting the redaction (#1863, #1866);** fields without `/T`
  are parsed, so a value in a nameless field no longer survives a Standard redaction (#1864); a save no longer throws on an
  undecodable catalog XMP (#1867).
- **`excise unredact`'s covered-content channel starts at the spec's black (#1856)**, like every other detector.
- **The leak scanner used by the tests reads UTF-16BE strings and finds stream bodies after the word "stream" in a title
  (#1846, #1855),** which is how the leaks above were found.
- **Permissions:** GUI page operations honour `/P` bit 11, extract, merge and split keep an encrypted PDF encrypted, and a form
  edit is checked against the document's fill-forms permission before the value is stored (#1874).

### Changed

- **Redaction preferences are stored once**, as one nested record in `window.json`. An existing file keeps its saved profile,
  width policy, attachment and carrier choices (#1840).
- **`Excise.Core` now contains one small native call**, six libc extended-attribute declarations on macOS and Linux
  (`Writing/ExtendedAttributes.cs`), and sets `AllowUnsafeBlocks` for the source-generated stubs. Nothing else in Core is
  native.
- **Developer tooling:** the asymmetry gate's base is the last state a push gated, so a batched tier run can pass and one bad
  range still fails (#1844); the release-smoke display step can no longer go green over zero pages (#1779); fixtures are found
  through `TestRepoLayout` and the locator gate fails on a literal `../..` path (#1756).

### Known issues

- **Open redaction leaks** (all reproduced, all filed): #1862 (optional-content layer names, property-list keys, forms
  without `/Subtype`, `GoToR`/`GoToE` strings, unmeasured), #1849 (an MCID through a named property list, a stray `EMC` in a
  form), #1760 (a bench document where a word survives), #1879 to #1885 (a kerned gap after a narrow glyph, wraps in
  matrix-rotated text or non-consecutive lines, a column-break continuation, the area path's `/Alt` and widget checks, a
  form an `/OBJR` references), and the width residue (#1715, #1725, #1751 to #1754).
- **`excise unredact` over-reports** on ordinary documents (#1669, #1703), so its exit code is not yet a reliable verdict.
- **A second open while the first is still loading can lose the first document** on a cold macOS launch (#1629, not
  reproduced).
- **Unsigned builds** (#1597).

### Fixed
- **Redacting a term now removes it from marked-content `/ActualText`, `/Alt` and `/E`, whatever glyphs the
  span paints.** A span whose `/ActualText` held the term over glyphs that did not spell it (a figure, a
  scanned image with replacement text) kept it: `RedactText` reported nothing to remove, and mutool and
  pdftotext both read the term as the page's text. The term is now cut from every property list, inline or
  named through `/Properties`, in page content, form XObjects, annotation appearances, tiling patterns and
  Type 3 glyphs, under a new `MarkedContent` carrier (`--carrier-policy marked-content=...`; Maximum drops the
  whole value). A content stream excise cannot read is reported rather than skipped, and the redacted-copy
  check and `unredact` now read these carriers too (checked with mutool, pdftotext and the saved-file
  scanner) (#1854).
- **The redaction audit judges a CMYK fill by the colour the page shows.** `unredact` and the hidden-text
  scan converted DeviceCMYK with `(1-c)(1-k)`, which paints 60% K as gray 0.40 where mutool and excise's
  renderer paint about 0.5, so a mid-gray bar counted as a redaction mark. The three detectors now share
  one colour conversion, one luminance (ISO 32000-2 §10.4.2.2) and one colour name (checked with mutool)
  (#1830).
- **Whole-word search and whole-word redaction now use one rule.** Search compared whole tokens, so a
  two-word term never matched and `Smith` did not match `Smith's`, while page annotations used a regex and
  redaction used a third rule: a user who saw no whole-word hits could still lose occurrences on redaction.
  Both searches now find the term as text and keep it when a non-word character (anything but a letter,
  digit or underscore) or the line edge bounds it, which is the rule redaction uses. Redaction had its own
  gap: a whole word ending one line and a word starting the next read as one word, so a whole-word
  redaction left that term in place and reported success; a neighbour on another line is now a boundary
  (checked with mutool and qpdf over one fixture) (#1834).
- **An area redaction's preview text now names what the redaction removes, and the bookmark and comment
  scrub uses that text.** The app assembled the preview with its own rules: a glyph counted only when half
  of it lay inside the box (the engine removes any glyph the box touches), right-to-left text read
  backwards, and letter-spaced words came out as single letters. The preview is the term list removed from
  bookmark titles, comments, form fields and the structure tree, so the real term could survive in a
  bookmark. The preview now comes from the viewer's selection engine under the engine's overlap rule
  (checked with qpdf, mutool and the saved-file scanner) (#1834).
- **A page merged, split or inserted from a nested page tree keeps its inherited size, rotation and fonts.**
  When `/MediaBox`, `/Rotate`, `/CropBox` or `/Resources` sat on a `/Pages` node above the page (ISO 32000-2
  §7.7.3.4), the copy landed as 612x792, unrotated and without its fonts. The page copy now takes those
  four values from its nearest ancestor, and one shared ancestor walk replaces the two that existed
  (checked against mutool for page size and text) (#1833).
- **A `/Kids` cycle in a name or number tree no longer kills the process.** A malformed `/EmbeddedFiles`,
  `/Dests`, `/JavaScript` or `/PageLabels` tree whose `/Kids` pointed back at itself was a stack overflow
  (uncatchable in .NET) in four readers and in the attachment scrub. One guarded walk now serves all
  eight readers and scrubbers of these trees (#1833).
- **Creating form fields now needs both /P bit 4 and bit 6** (ISO 32000-2 Table 22), in the app and in
  `excise add-field` / `excise autodetect-fields --apply`. Both used to check bit 4 alone, so a document
  that denied annotation editing still let you add fields. One table in `Excise.Core` now maps every
  gated action to its /P bits, and the CLI and the app both ask it.
- **The app's Extract Pages, Combine Documents and Split Document keep an encrypted PDF encrypted, and
  honour /P bit 11.** They wrote unprotected copies of a password-protected document and ignored a
  document that denied page assembly; the CLI was fixed for this in #1343. The CLI and the app now share
  one merge and split path in `Excise.Core` (#1829).
- **A Save no longer blanks the visible pages or scrolls the reader back to the top (#1876).** Every Save in continuous
  view used to clear the page composites for 235 to 598 ms on the documents measured and reset the scroll position; the old
  pages now stay until the new ones are drawn (a different document, an external change or a save that changed content
  still clears immediately).
- **After a plain Save the viewer and the app keep one document instance (#1877).** The saved file was reopened into a new
  instance but the viewer and view model stayed on the disposed one, so edits made afterwards went to a different instance
  than the one saved. The saved file is also opened once, not twice.
- **A form edit, its undo and its redo go to the field the edit came from (#1865).** Editing the second of two same-named
  fields overwrote the first, the save wrote the last same-named field's value into the first, and undo of a nameless field's
  edit did nothing.
- **A save keeps the replaced file's Finder tags and comments, quarantine and `user.*` attributes (#1802).**
- **Lowering the page-cache capacity evicts down to the capacity (#1887)**, and the accessibility tree uses each element's
  `/RoleMap` role, so a custom tag mapped to `H1` is announced as a heading (#1870).
- **Glyph names `Omega` and `dotlessi` decode as the Adobe Glyph List does (U+2126 and U+0131) in the renderer and the
  extractor; OCR text on `/Rotate` 90, 180 and 270 pages follows the page; raster redaction uses one DPI for the render, the
  OCR and the box.**
- **The PDF/UA title check agrees with veraPDF on more shapes (#1774, #1532, #1875)**, and an `/Encrypt` that references a
  literal `null` object opens as an unencrypted document (#1850).

## [3.12.0] - 2026-09-25

### Added
- **Transparent PNG signatures and image stamps.** An image stamp now keeps its alpha channel as a real
  soft mask, so a PNG with a transparent background sits on the page instead of in a box, in excise and
  in every other reader (checked with mutool over a coloured page). A scan or photo of a signature on
  white paper offers to make the white transparent while keeping the ink, soft pen edges included. The
  picture keeps its own proportions inside the box you drag, instead of being stretched to fill it.
- **`Excise.Native`: a NativeAOT shared library with a stable C ABI over `Excise.Core`.**
  Open (bytes or path, with password), page count and size, text extraction, glyph-level
  text and area redaction, save, encrypt and decrypt, from C, Python, Swift or Rust through
  `include/excise.h`. Handle-based, no exception crosses the boundary (status codes plus
  `excise_last_error`), redaction that is not clean returns an error instead of success.
  Rendering is not included. Build with `scripts/build-native-lib.sh`; see `docs/native-api.md`.

### Changed
- **Digital-signature verification and application, and Bates numbering, moved from `Excise.App` into
  `Excise.Core`** (`Excise.Core.Signatures`, `Excise.Core.Editing`), so the CLI, other apps and the C
  library can use them. Logging is now an optional diagnostics callback instead of `ILogger`, and Core
  takes a `BouncyCastle.Cryptography` reference (the version the app already shipped). Behaviour is
  unchanged except that the app's signature diagnostics are all logged at Information level.

## [3.11.0] - 2026-09-24

### Added
- **FormCalc in dynamic XFA forms** (#1570). `initialize` and `calculate` scripts now run
  when a dynamic XFA form is opened, so computed fields show their values and scripts that
  show or hide a field are honoured. The interpreter is our own (a tree-walker under
  `Excise.Core/Xfa/FormCalc/`): no JavaScript engine, no reflection, and no network, file or
  host functions. Each script is bounded (steps, depth, string size, time) and a failing one is
  undone and reported without affecting the others. JavaScript, `validate`, `click` and
  `docReady` scripts still do not run. Redaction of a laid-out form removes the page text and
  the whole `/XFA` packet as before; a value a script wrote is derived data, covered by two
  new redaction tests. `XfaLayoutOptions.RunFormCalc` turns it off.
- **Fillable-field overlays are the field's own size and quiet until hovered** . A form's
  input boxes no longer inherit the theme's 32 x 64 minimum (on the IRS 1040, up to 18 dips too
  tall and 45 too wide over the fields around them) and sit at a faint tint and border until
  hovered or focused. Colours are unchanged.
- **Highlight/Underline/StrikeOut/Squiggly: arm the tool, then select** (#1793).
  Click the Highlight tool (Annotate menu, annotation toolbar, or floating
  palette), drag over text, release the mouse — the markup applies
  immediately, no separate "select, then click Add" step. Matches the
  arm-then-gesture pattern Square/Circle/Stamp (#1792) and the path tools
  already use. The direct-apply commands (apply to whatever's already
  selected) are unchanged and still available. Tool stays armed for marking
  up several passages in a row.
- **Interactive sticky-note popup** (#1788). Click a page point with the
  sticky-note tool to drop a note and type into it immediately; click an
  existing note's icon to reopen and edit it in place — the first
  edit-in-place path for an already-authored annotation. Spec-correct: each
  note gets a real linked `/Popup` annotation (ISO 32000-2 §12.5.6.14) with
  `/Parent`/`/Popup` cross-references and `/Open` state, so a note left open
  persists as open and the popup round-trips through other PDF readers, not
  just excise. The existing `Add _Sticky Note...` modal-prompt command is
  unchanged and still available.
- **Sticky notes now look and behave like a real post-it card** (#1794).
  excise's own viewer replaces the old ~17pt icon-with-glyph rendering with a
  post-it-sized card (default ~200x150pt) that shows its `/Contents` text,
  wrapped, directly on the card — both at rest (`SkiaRenderer`) and while
  being edited (the same card, in place, no separate popup or "Done"
  button). Clicking an existing, resting note's card edits its text in
  place; a press-and-drag on one moves it, updating its `/Rect`; Escape
  commits an open card alongside the existing click-away. Viewer-only: the
  underlying `/Text` + linked `/Popup` structure #1788 authors is unchanged,
  so other PDF readers still show the traditional small icon + popup until
  #1795 (a real `/AP` appearance stream) closes that gap.
- **`WidthPolicy.FixedMarker` (`redact --fixed-marker`)** (#1755). Closes the
  width gap like `--close-width` (destroying the content-stream residue
  #1715 measured recoverable at 91% recall@5 under the default, not just the
  rendered box) AND draws a covering box of one CONTENT-INDEPENDENT SIZE, so
  the redaction still leaves a visible mark (#1725: `--close-width` alone
  draws no box at all). **Opt-in, not the default**: measured with `mutool
  -F stext` (real glyph positions, not excise's own) to visually overlap the
  text the gap-closing shift reflows into place, in the common case rather
  than only when a line has little slack — the shift reused from
  `--close-width` moves the following text to the removed run's own left
  edge, and the marker is drawn from there out to a fixed width regardless
  of what that edge actually left available. Making this safe to default to
  needs the shift itself widened to make room for the marker; tracked as the
  remaining half of #1755.
- **A term that wraps across an ordinary line break (no hyphen) is now
  flagged, not silently reported as removed** (#1750). `excise redact
  ... "Betty Mary"` on a page reading "…signed by Betty" / "Mary on behalf
  of…" used to print `Redacted 0 occurrence(s)` and exit 0 while the name
  stayed fully readable — a silent false success, worse than the hyphen-wrap
  case #1372 already reported. Generalizes that detector
  (`FindHyphenWrappedCandidates` → `FindWordWrapCandidates`) to the far more
  common plain-word-wrap shape; the CLI now prints `NOT REMOVED
  (line-wrapped)` and exits **3** — not 0 — when a hyphen- OR line-wrapped
  occurrence survives (the pre-existing hyphen case exited 0 too, before this;
  both share the exit-code fix now). Scoped to this specific case only —
  general exit-code semantics are unchanged. Known limit, not yet closed:
  the detector still stops each side at the nearest blank, inherited from the
  hyphen case, so a THREE-OR-MORE-WORD name wrapping mid-phrase (e.g. "Mary
  Jane Smith" breaking after "Jane") is not yet caught — see
  `FindWordWrapCandidates`'s remarks.
- **Optional annotation toolbar row and floating tool palette** (#1789).
  Two new, independently toggleable, OFF-by-default ways to reach the 15
  annotation commands the Annotate menu already exposes — a second toolbar
  row and a movable floating palette, both in View ▸ (`Annotation Toolbar`,
  `Floating Annotation Palette`). Either, both, or neither may be shown; the
  Annotate menu is unchanged and remains the always-available fallback. Both
  bind directly to the existing `MainWindowViewModel` commands — no new
  command logic. The palette is an owned, non-modal window
  (`AnnotationPaletteWindow`) that closes with its main window rather than
  orphaning itself, and remembers its screen position; both toggle states and
  the palette's position persist in `window.json` the same way the other
  panel toggles do.
- **Printing on Linux, through CUPS** (#1710). `DocumentPrinterFactory`
  returned `UnsupportedDocumentPrinter` on Linux, so File → Print… could not
  print at all there; the README and `CLAUDE.md` both said Linux printing was
  "not planned". It now prints.
  - PDF is CUPS's native spool format and the print workflow already writes
    one per job (with pending redactions *removed* from the printed copy), so
    `LinuxCupsDocumentPrinter` enumerates queues with `lpstat` and hands the
    file to `lp`. No native dependency, nothing reflection-heavy for Native
    AOT.
  - Linux offers no system print dialog excise can call, so excise draws its
    own chooser: the queues with the system default preselected, copies with
    collation, and a page range that is validated against the document rather
    than silently turned into a different job.
  - `/P` gating is unchanged and platform-neutral — bit 3 and bit 12 both
    gate Print…, and a denied document causes no `lpstat` or `lp` subprocess
    at all.
  - Every failure is user-visible and distinct: CUPS tools missing, scheduler
    unreachable (quoting CUPS's own message), no queues, chooser failed, `lp`
    refused the job. A job that was not submitted is never reported as printed.
  - Scaling: *Fit to page* becomes CUPS's `fit-to-page`; *Actual size* and
    *Shrink oversized* send no scaling option, because CUPS has no shrink-only
    mode and claiming one would be inventing behaviour excise cannot deliver.
  - **What is tested.** Queue parsing, the `lp` command line, permission
    gating and every failure branch run on every platform against a fake
    process runner (`LinuxCupsDocumentPrinterTests`,
    `LinuxPrintPermissionGatingTests`). A real `cupsd` with an `lpadmin` queue
    is driven by `scripts/run-linux-print-test.sh` in a podman container, and
    the PDF the queue produces is counted by **qpdf/mutool, never by excise**;
    `--demo-failure` points that harness at a queue that does not exist, so it
    is known to be able to go red. Physical printer hardware and the chooser
    window itself are unexercised.

### Changed
- **The Windows installer and portable zip are Native AOT, like the macOS and
  Linux packages, and every release job proves its package is.** The Windows
  build was a single-file self-contained publish. `scripts/build-windows-installer.ps1`
  now publishes `Excise.App` and `Excise.Cli` with `PublishAot`, and
  `scripts/check-aot-payload.py` (run by every `release.yml` job on the unpacked
  package) fails the release on a managed assembly, the .NET runtime files, or a
  single-file bundle marker in the main executables. The Windows job also
  launches the installed CLI and GUI. Scripting is off in every shipped build
  (it already was for Release) and OCR still shells out to the system `tesseract`,
  so no shipped feature changes.
- **`excise unredact` focuses on TEXT recovery; the image and OCR channels are
  deferred, not deleted** (#1690). Product decision by Marc Jones, 2026-09-20.
  The attack that breaks excise's own guarantee is a text attack (the PoPETs
  2023 glyph-shift work, #1689), and text is the only channel with crisp ground
  truth: a recovered string either matches or it does not, and mutool and
  pdftotext can confirm it independently.
  - One authority, `Excise.Core.Redaction.Recovery.RecoveryChannelTiers`, keyed
    by channel name, so the engine, the CLI and the bench cannot disagree about
    what was graded. Tier 2 is exactly three channels: `ocr-differential`,
    `image-layer`, and the RASTER half of covered content (`covered-image`).
    The VECTOR half stays Tier 1.
  - **Deferred is not deleted.** Every channel is still implemented and still
    tested; the deferred ones are declared SKIPPED **with their reason and the
    flag that brings them back**, never silently absent. `--include-deferred`
    runs the image channels, `--ocr` the OCR differential; the library
    equivalent is `RecoveryScanOptions.IncludingDeferred`, and the default is
    the same in the library as in the CLI, deliberately (a per-caller default
    would rebuild #1665).
  - A deferred finding is **reported but not graded**: it appears in the
    finding list, the per-mark summary and the JSON, and it does not move
    `recovered` / `fullyRecoverable`. An OCR hit used to be counted there as
    "text present" — a recognition presented with the authority of a
    byte-for-byte recovery. The exit status is unchanged and stays paranoid.
  - Every model finding carries its `tier` (`text` | `deferred`) in the JSON.
  - A report that skipped a deferred channel prints **what it does not cover,
    next to its own result** — including next to the all-clear, which is the
    branch that matters. The wording is built from the channels actually
    skipped, so `--ocr` alone does not claim a blind spot the run does not
    have.
  - ⚠️ **The blind spot is narrow, and the broad version is wrong:** the hole
    is a page whose mark covers PIXELS with no surviving text layer beneath.
    A scanned page whose invisible OCR text layer survives under the box **is**
    recovered, by the Tier 1 hidden-text channel.
  - Bench: the unredaction scorecard and confusion matrix print a graded (Tier
    1) total and a separate, still-printed deferred block; `excise vs best
    reference` covers Tier 1 only. The benches keep MEASURING Tier 2 — a
    permanent zero is indistinguishable from a regression — except over the
    real-world NEGATIVES, which are scored at the product's default, because a
    mark holding any finding grades `candidates-only` rather than
    `not-recovered` and running the image channels over 113 clean filings would
    invent false positives the shipped command does not produce.
  - `README.md` documents `excise unredact` for the first time.

### Fixed
- **Saving, and `decrypt`, on encrypted files with a usage-rights signature** (#1823). Files such as
  the Canadian IRCC visa and work-permit forms opened and displayed but threw "The input data is not
  a complete block" on Save. A signature dictionary's `/Contents` is not encrypted (ISO 32000-2
  §7.6.2), and excise was AES-decrypting it. It is now left alone, recognised by its `/ByteRange` and
  `/Contents` pair because Adobe's usage-rights signatures carry no `/Type`.
- **Text markup landed off the selected text** (#1796). Highlight, Underline,
  StrikeOut and Squiggly applied in the continuous view (the default) were
  placed at the wrong position and size, scaled by the zoom factor (72 pt off
  at 150 %), and on the wrong page when the selection was not on the
  viewport's current page. The viewer now reports the selection with its page
  and coordinate space.
- **Sticky-note button on the annotation toolbar and palette arms the
  click-to-place tool** (#1796), like every other tool on those surfaces;
  it used to drop a note at a default spot on the current page before you
  pointed anywhere. The main toolbar's quick-add button and the Annotate
  menu's `Add _Sticky Note...` still add a note on the current page or text
  selection.
- **Pressing "Select Text Mode" while a markup tool was armed exited text
  interaction entirely instead of dropping back to plain selection** (#1793).
  `ToggleTextSelectionMode()` did a plain boolean flip; markup mode
  (#1793) is the one mode that sets `IsTextSelectionMode = true` itself
  (reusing the gesture) rather than turning it off, so the flag was already
  `true` when the toggle ran — flipping it landed on `false`, not back on
  plain selection.
- **Square, Circle, Text Box, Stamp and Image Stamp annotations had no
  working path through the GUI** (#1792). Clicking any of them from the
  Annotate menu, the annotation toolbar row, or the floating palette always
  produced "Drag a box on the page before adding a..." — no sequence of
  clicks or drags ever got past it. They had no drawing mode of their own:
  their Add\*FromDrag commands read the rect the *redaction* tool's drag
  gesture stages, reachable only via a genuinely-enabled Redaction Mode —
  and enabling that, then dragging a box, also immediately marked the area
  as a pending redaction and cleared the rect as a side effect. Now give
  these five the same one-drag-places-it interaction mode Ink/Line/Arrow/
  Polygon/PolyLine and the sticky note already have, with no redaction
  involved at any point.
- **A pushbutton's custom caption text survived a term redaction** (#1760).
  `excise redact ... toggled` reported success while a page kept rendering
  "This Button can be toggled" — a widget's `/AP/N` appearance stream commonly
  draws a caption as real glyphs even though the field has no `/V` value
  (`/V` on a Button is an on/off state name, never text). Two blind spots,
  same stale assumption ("a Button has no readable text"): `TextExtractor`
  never emitted letters for a Button field's caption, so the text was never
  a candidate match; `InteractiveRedactionScrubber` also skipped every Button
  field outright, so even a match would never have reached the appearance
  rewrite that removes it. Both now route Button fields through the same
  appearance-text machinery #669 already built for Signature fields.
- **A shared NAMED marked-content property list (`/Span /P1 BDC`) the scrubber
  correctly declined to touch — because another surviving span still
  references it — was silently left off the report** (#1599 follow-up; the
  scrub itself already reached the named form). The redaction now reports it
  as an explicitly refused carrier, so `IsCleanSuccess` reflects that the
  term's `/ActualText` is still reachable there, instead of a report that
  looks clean over a leak the engine chose not to risk over-removing.
- **A redaction leak assertion routed through a local variable was invisible
  to `check-redaction-oracles.sh`'s method-level gate** (#1786). The gate only
  matched a self-oracle extraction CHAINED onto its own assertion
  (`.Text.Should(...)`); a method that read the extraction into a variable and
  asserted a derived value several lines later went undetected — the same
  failure shape as #636/#608, one level down in the tooling meant to catch
  it. Along the way, found and fixed the reason the widened check needed
  `-v`→`ENVIRON`: `awk -v x="$shellvar"` silently drops a backslash before any
  character it does not recognise as an escape, which is why the new
  `GetPage(...)` pattern matched nothing at first and (unnoticed until now)
  is why the pre-existing `\.Text\.Should` pattern only worked by the
  accident of an unescaped `.` still matching a literal dot.
- **A CLI test running in a git worktree spawned the MAIN checkout's `excise`**
  (`UnredactOcrChannelTests`, `UnredactCarrierChannelTests`), so it exercised
  whatever branch happened to be checked out there and passed on code the
  branch under test does not contain. Build output resolves through the LOCAL
  checkout now — the #1527 rule, applied where it had not been.
- **`excise unredact --mode residue` declared six of fourteen channels
  skipped** and silently omitted the rest, so a report over one channel read
  like one over seven (the #1181 Coverage rule). The list is derived from
  `RecoveryScanner.Channels.All` now.
- **Three XAML resource references named keys nothing defines** (#1800).
  The modern-button hover border and the status bar's operation text
  referenced `AccentBrush`, and the Bates preview referenced
  `MonospaceFontFamily`. A `DynamicResource` that resolves to nothing leaves
  the property unset and reports nothing, so each was dead from the day it was
  written. The two brushes now point at the brand blue; the status text uses
  the darker shade (#005A9E) because #0078D4 on the status bar is under WCAG AA
  for its size. `MonospaceFontFamily` is defined in `App.axaml`. The hover
  border is still not visible: FluentAvalonia draws its own button state
  colours over it (#1801). New t0 gate
  `xaml-resource-keys` (with a selftest) fails on any `{DynamicResource}` /
  `{StaticResource}` key in `Excise.App` that no `x:Key` defines.

## [3.10.0] - 2026-09-17

Milestones **P1.1 — Redaction correctness: geometry, leaks, and fail-open
safety** and **P1.5 — Redaction policy and de-redaction side channels**.

### Changed
- **Redaction output profiles: Standard is the new default everywhere, and Maximum is an explicit choice** (#1586).
- **PDF/UA identification survives the metadata strip** (#1586, extending #1507).
- **`PdfDocument.ScrubMetadata` now clears EVERY `/Info` key**, not the §14.3.3 Table 349 list (#1583).
- **The carrier-scrub 3-character floor applies to `Strip` and not to `RemoveWhole`** (#1586).

- **Redacted output carries no attachments by default** (#1572).
- **Any redaction of a document with an XFA form removes the XFA packet** (#1574).
- **The thumbnail sidebar no longer pre-renders the whole document while you are waiting for the first page** (#1565).
- **The background thumbnail pre-render is OFF by default** (#1565).
- **The quiet period IS the existing idle delay** (#1565) — Preferences › Performance › "Idle delay (seconds)", 30 s by default, formerly labelled "Idle delay before releasing caches".
- **Pre-warming a thumbnail no longer builds three bitmaps to throw them all away** (#1565).
- **The search-index status no longer redraws the status bar once per page** (#1565).

### Fixed
- **`unredact` saw NOTHING on the Manafort filing: both detectors treated an unset fill colour as white rather than §8.6.8 black** (#1617).

- **A long dialog message pushed its own buttons off the window** (#1622).
- **The attachments warning is a persistent banner, not a 5 s toast** (#1619).
- **The hidden-layer removal stopped at the page** (#1586).
- **An `/Alt` describing a redacted image could not be checked, and was not reported** (#1586).
- **Maximum could take an attachment the caller asked to keep** (#1586).
- **The redaction covering box was untagged content** (#1586).
- **Redaction leaks in interactive carriers** (#1581), each confirmed with qpdf's object dump after redaction and each now clean: a widget's `/AA /K` JavaScript, a widget's `/AA /F` JavaScript held as a **stream**, a non-terminal field's `/A` JavaScript, a `/Launch` action's file target, the appearance stream of a widget flagged hidden, and a text field's **`/RV`** rich value.
- **Redaction leaks in document-level carriers** (#1583): custom `/Info` keys, structure-element `/T`, and `/PieceInfo` private data.
- **`KeepAttachments` silently lost a file to the action strip** (#1586).
- **Ctrl+Tab switches document tabs on macOS** (#1598).
- **Windows printing now honours each annotation's `/Print` flag** (#1573).
- **The pre-push gate checked the wrong commit range on a stepped push** (#1600).
- **Closing a document after an idle trim kept the whole document in memory** (#1564, #1543).
- **Opening a second document as a tab crashed excise on macOS** (#1584).
- **On macOS, excise ignored PDFs opened from Finder** (#1585).
- **Attachments on page annotations survived "attachments scrubbed"** (#1572).
- **A failed open left the previous document's attachments listed** (#1563), and opening another document kept the old list on screen until the new one finished loading.
- **Remove All Attachments claimed removals it had not made** (#1563).
- **Area redaction deleted the `pdfaid` XMP, so it could never produce a PDF/A-conformant file** (#1507).

- **A PDF/A-1 file whose XMP declares `pdfaid:part` as an ATTRIBUTE was not recognised as PDF/A-1, so every save path wrote object streams into it — which ISO 19005-1 forbids** (#1524).
- **The four independent readers of the PDF/A identification were consolidated onto one parser, with presence and value kept as separate, named questions** (#1526, the cause of #1524).
- **excise signed PDFs with a BER-encoded CMS object where ISO 32000 requires DER, and its verifier could not locate that object inside the padded `/Contents` value** (#1494) — two halves of one defect, both in the signature path.
- **A signer certificate that was outside its validity window at the claimed signing time was reported as a digest mismatch** (#1494) — BouncyCastle throws before computing the digest, so the report claimed tampering that was never tested for.
- **Redacting a form field value cost the file its PDF/A conformance** (#1499) — the interactive scrub ended with `/NeedAppearances true` whenever anything changed, and PDF/A forbids that entry (ISO 19005-2 6.4.1#3, ISO 19005-1 6.9#1), so a redacted PDF/A form stopped being PDF/A while its XMP went on claiming it was.
- **`PdfA()` plus a date field produced a file veraPDF rejected** (#1498) — `AddDateField` writes Acrobat `AFDate` format and keystroke actions, and PDF/A forbids JavaScript actions outright (19005-1 6.6.1#1, 19005-2 6.5.1#1).
- **A FreeText annotation with Arabic `/Contents` and no `/AP` rendered blank** (#1363) — the synthesised appearance refused any string that needs complex-script shaping, and drew only the first line of the rest.
- **The TJ array adjustment was applied raw instead of composed through the text matrix** (#1391) — §9.4.3's horizontal branch did `_tm_e -= tx` with no `·_tm_a` and no effect on `_tm_f`, three lines below an already-correct §9.4.4 glyph advance.
- **The saved-PDF leak scanner scanned the trailer `/ID`** (#1295) — a random 16-byte file identifier written as uppercase hex, which no page text can leak into, so a short ASCII needle collided with it and made short-term redaction assertions intermittently red (observed four times with a provably clean redacted page).

### Added
- **`excise unredact` reads every carrier a redaction can leave behind.** The certain channel used to read only structure-tree `/ActualText`/`/Alt`/`/E` and annotation `/Contents`/`/RC`.

- **Carrier traps for the unredaction scorecard and the redaction bench.** `CarrierTrapFixtures` generates one synthetic PDF per carrier above in memory.
- **Several documents at once, in separate windows** (#1463, #1551–#1553).
- **Attachments pane in the sidebar, visible by default** (#1563).
- **Dynamic XFA forms are displayed** (#1547, phase 2).
- **Reduce File Size** (#1550).
- **XFA forms are detected and explained on open** (#1547, phase 1).
- **Printing on Windows** (#1546).
- **Printing on macOS** (#1545, superseding #621's won't-fix).
- **`unredact` covers every redaction failure mode the matrix names** (#1592, #1606, #1607, #1608, #1609).

- **`unredact` says what could fit each redaction that HELD** (#1589) — character range from the font's narrowest and widest glyphs, pattern classes that fit (SSN, phone, date, amount, each tested by MEASURING a sample, since in a proportional font "ten digits" and "ten letters" are very different widths), dictionary candidates ranked by width error, and bits leaked as log2 of the admissible set, with plain wording — "fits exactly", "narrowed", "wide open".

- **The unredaction bench's real-world documents: a committed vetting record, a manifest-driven fetcher, and a gate** (#1591).

- **A tier-A unredaction bench** (#1590), generated at run time with exact ground truth, whose axes are DERIVED from the failure-mode registry so a mode cannot be silently omitted.
- **`unredact` has ONE recovery model, and it reports coverage rather than a finding count** (#1587).

- **Safe-redacted-copy refusal for unresolved `/Redact` annotations** (#1430) — the `redactionReviewDrafts.safeRedactedCopy` product-policy rule was unimplemented, so excise would produce output treated as safely redacted while content a reviewer had explicitly flagged was still fully present.
- **Hyphen-wrapped occurrences are now reported instead of silently missed** (#1372) — a term wrapped across a line (`Ander-` / `son`) is never matched and never removed, and excise used to report a clean success over it.
- **Queryable live performance metrics** (#1491) — the `Excise.Viewer` and `Excise.App` meters publish band and single-page render times, composite sizes, per-viewer cache bytes and counts, document-open phase timings, text-index progress and thumbnail renders.
- **Preferences → Performance** — trade memory and CPU against scroll-back speed from the GUI.

### Fixed
- **Preferences applied on a thread-pool thread and could be reverted on close.** The dialog's Save ran through `ShowDialog(...).ContinueWith`, off the UI thread; and `window.json` had two whole-file writers (window close saved its startup snapshot, document close did load/modify/save), so the last one silently reverted the other.

### Notes
- #1180 (unredact certain channel missing visible-but-readable failed redactions) does not reproduce and was closed.

### Added
- **Per-carrier redaction scrub scope and mode** (#1188, #1169).
- **Whole-word matching as an explicit option** (#1052, `--whole-word`, Preferences → Redaction → Match Rule).
- **`WidthPolicy.OvershootPreserveLayout`** (#1189, `--overshoot-box`, Preferences → Redaction → Covering Box Width).
- **Unicode control diagnostics at every identifier display** (#1205).

### Fixed
- **The `Annotations` carrier was silently overriding the `ActionUris` carrier.** A link annotation's `/A /URI` was scrubbed under the annotation carrier's scope and mode (a leftover from #1155 that #1168's complete URI walk made redundant).
- **Redaction policy preferences now persist across launches.** A security preference that silently reset to the less-safe default on every launch is worse than no preference at all.

### Fixed
- **A form field made a `PdfA()` document non-conformant by embedding no font for its own appearance** (#1435).

### Changed
- **BouncyCastle.Cryptography 2.6.2 -> 2.7.0** (#1494).

- **Redaction no longer rewrites the operators it did not touch** (#1093).

### Fixed
- **Closing, quitting, Ctrl+W, or opening another file discarded unsaved changes with no prompt** (#1233).
- **Ctrl+Z / Ctrl+Y / Ctrl+Shift+C were menu labels with nothing behind them** (#1170).

### Added
- **Drag a PDF onto the window to open it** (#1002).
- **Attachments panel** (#1414) — Document ▸ Attachments… lists files embedded in the PDF (name, decoded size, description), saves one to a chosen path, and strips them all.
- **Bates numbering reached the UI** (#1306) — Document ▸ Bates Numbering… stamps a sequential number on every page (prefix, suffix, start, padding, position, size, with a live preview).

### Removed
- **`RecentFilesService`** (#1307), a dormant duplicate.
- **`FdfSerializer` / `XfdfSerializer`** (#921), 1,782 lines reachable from no shipping surface.

## [3.9.4] - 2026-09-09

**Corrects [3.9.3]'s "Closed as not-reproducing" entry below for
#1431/#1432/#1434.** Those three genuinely do not reproduce on the `v3.9.3`
*sample* that was checked before closing — but that check used a lower-level
API entry point than the one the actual failing tests exercise. Reopened
after re-verification against a package built from `v3.9.3` itself (not the
orphaned `v3.9.2` lineage) using the exact call pattern the original reports
used, and this time it reproduced. Root cause and fix below. If you're
reading the [3.9.3] entry first: skip its "Closed as not-reproducing" note
for these three, the entry here is the current, accurate one.

### Fixed
- **`/TU` tooltip, embedded font name, and `/Widget` annotations invisible to a raw-byte scan of the saved file** (#1431/#1432/#1434, one root cause).
- **The size-budget gate didn't watch its own worst case.** `Pdf15Save_SmokeCorpusCompressedOutputStaysUnderSourceSizeBudget` held three fixtures to a 1.20 compressed/source-size ratio, but the fixture most affected by the fix above — `irs-1040.pdf`, the corpus's most form-heavy document — wasn't in the list, and had silently reached 1.33× once the AcroForm carve-out landed.
- **No packable project shipped its XML doc file.** `Excise.Core`, `Excise.Rendering`, and `Excise.Avalonia` now set `GenerateDocumentationFile`, so a `///` comment actually reaches a NuGet consumer's IntelliSense instead of being silently dropped at compile time.

### Added
- **`ContentTransform.TransformPoint(x, y)` is public** (#1436), a follow-up to #1433.

### Investigated, no code change
- **#1437** (direct embedded-image extraction, for OCR input) — measured rather than assumed: `SkiaRenderer.RenderPage()` is bit-exact at a scanned page's native resolution (120,000/120,000 pixels identical, max per-channel delta 0, across RGB/1-bpc-bilevel/DCT fixtures), and that resolution is derivable from existing public API (`page.GetXObject(name).GetInt("Width")`).

## [3.9.3] - 2026-09-09

**Read this before upgrading from any 3.9.x build.** The `v3.9.2` git tag
sits on a lineage that is not an ancestor of `develop` — the two histories
share only a June 2026 common ancestor, discovered while investigating
issues #1431/#1432/#1434 (below). Nobody currently knows why or how the
divergence happened; it predates this release. If you consumed a package
built from `v3.9.2` (or any earlier `v3.x` tag) and hit a regression, a
rebuild from `v3.9.2` will still show it — the fix is here, on `develop`,
not on that lineage. `v3.9.3` is cut directly from current `develop`.

### Fixed — security
- **Four real redaction-content-carrier leaks**, each independently oracle-verified (qpdf/mutool), each with a `CanaryInjectionLeakTests` regression pin: AGL underscore-joined ligature names weren't decoded before matching, so a redacted term survived under an affected font (#1423); annotation `/Subj` and `/Redact` annotations' `/OverlayText` weren't in the document-carrier scrub list at all (#1427); `/FileAttachment` annotations' own `/FS` was invisible to `GetEmbeddedFiles()`/redaction — only catalog-level `/Names/EmbeddedFiles` and `/AF` were ever walked (#1428); annotation `/AP` appearance-stream text (Stamp, Watermark, and others) was rendered but not extracted, so it survived a redaction that removed the same text from the page body (#1429).
- **A decompression-bomb guard on Flate/LZW decode** (#1408).
- **`Tc`/`Tw` (character/word spacing) silently dropped or blown off-canvas within a `Tj` string** (#1392) — two distinct bugs in `SkiaRenderer.Text.cs`: with no `/Widths` array (the common case for base-14 fonts, which aren't required to carry one), spacing had zero effect on glyph layout; with `/Widths` present, spacing was incorrectly scaled by font size a second time, pushing glyphs off-page under a large `Tw`.
- **`/ImageMask true` stencils with no explicit `/BitsPerComponent` rendered as a blank page.** Per ISO 32000-2 §8.9.6.2 the key "shall not be specified" for a stencil mask (implicitly 1) and real producers commonly omit it; the renderer defaulted the missing key to 8 before checking `/ImageMask`, so the 1-bit decode path never triggered.

### Fixed — performance
- Three DeviceCMYK rendering hot-path fixes: reading the ICC profile PCS field so XYZ-PCS lut16 profiles decode correctly instead of as Lab (#1424); caching the vector CMYK→RGB conversion through the image lattice instead of per-pixel ICC (#1425); converting a per-pixel `GetPixel` call in the CMYK backdrop sync to raw spans (#1426).

### Added
- **Outline (bookmark) and embedded-file (attachment) authoring APIs** (#1412, #1413) — `PdfOutlineAuthoring`/`PdfOutlineParser` and the embedded-file authoring surface.
- **A save-warning before overwriting a digitally signed document's edits** (#1415).
- **`ContentOperator.GraphicsTransform` now populates for every content-stream operator**, not only text-showing ones, and is public along with the `ContentTransform` struct it uses (#1433).

### Registry
- The PDF capability registry's independently-oracled evidence grew substantially this cycle: **verified capability/mode pairs 71 → 209 (7.9% → 23.3% of 898 target modes)**, via a large parallel verification pass (six concurrent audits, one per registry section) plus the earlier RC22 milestone.

### Closed as not-reproducing
- #1431 (`/TU` tooltip not written), #1432 (PDF/A archival output not embedding a Unicode font), #1434 (exported fillable PDF missing `/Widget` annotations entirely) — all three were real regressions on the orphaned `v3.9.2` lineage described above, but do not reproduce on `develop`; verified with real repros against excise's actual public API before closing, not assumed fixed by association.

## [3.9.2] - 2026-09-05

151 commits since 3.9.1. Nothing user-facing changed in the PDF engine; this
release is testing infrastructure, one GUI capability that was implemented but
unreachable, and the measurement work that found several real defects.

### Added
- **Sign Document** in the File menu (#1308).
- **A registry of every interactive GUI function** (#1374): 93 menu items, 45 toolbar buttons, 9 viewer mouse gestures and 28 keyboard shortcuts, each joined to the command it invokes, and gated so a command cannot silently become unreachable.
- **Every control now carries an automation identity** (#1375), including the parameterised ones — 15 stamp items and 8 colour swatches share a verb and record their parameter values.

### Build and verification
- **GitHub Actions was removed.** All gates now run locally on macOS (`LOCAL_GATES.md`); `CI_GATES.md` is gone and `tests/coverage-floors.tsv` keeps only the `full` profile.
- **Every gate is one row of `tests/gates.tsv`** (#1358).
- **The report decides every runner's exit** (`scripts/report-gates.sh`): a NEW red blocks, a KNOWN one (an OPEN issue cited in the row's `knownIssue` cell) does not, and a cited issue that has CLOSED reads STALE and blocks until the acceptance is deleted.
- **The registry gate reads its test evidence instead of regenerating it** (#1366): the t0 `pdf-capability-registry` row regenerates from committed inputs and reads the test-outcomes snapshot, so a run's own trx files can no longer redden it; a full-tier GRADE row, `pdf-registry-outcomes`, imports the run's trx from its ledger, prints the report's `test evidence` line and stashes the regenerated snapshot for `--adopt` and commit.
- **The `--no-build` freshness guard reads solution files** (#1367): it crashed on `excise.sln`'s backslash project paths, and the runner read the crash as "stale", so the redaction suites did not run in the first manifest-driven full run.
- **Check-gates leave mtimes alone.** `verify-license-manifest.sh` restored the reviewed licence file with a fresh mtime on every pass, and the guard then refused every later `--no-build` row that reaches `Excise.App` — all sixteen App rows of the first full run failed on a file whose bytes had not changed.
- **What the first full run (2026-09-05, 4h01m) accepted or re-tuned:** the #1361 acceptance now also covers the chunked `Excise.Rendering.Tests` row (one defect must not read KNOWN on one row and NEW on another); the Rendering skip allowlist is re-tuned to this machine (two entries added with their reasons, one deleted because the test runs again, one count corrected); two PDFium corpus pages moved PASS_ONE → PASS and are accepted; `render-quality-scan` cites #1370 for its 47 contract departures and records its 2h28m cost.
- **`--resume` keeps trx consumers pointed at the evidence.** A row that reads another row's trx (`{TRX:x}`, `{TRXARGS:x}`: test counts, skip budgets, oracle floors) resolved it under the new run's log directory even when the producer had been taken from a checkpoint, so every such row failed on the first resumed full run.
- **PDFium never runs inside our process** (#1369).
- **The redaction bench measures with two engines on every axis** (#1372): leaked text by mutool and pdftotext, mark geometry by pdftocairo and PDFBox, visual survival by Ghostscript and pdftocairo.
- **`--suite` presets** name a slice of tier full (`redaction`, `rendering`, `benches`, `suites`, `gates`) as patterns over manifest row names, so a new row joins its suite automatically.
- **Silent skips are closed.** A gate that cannot run exits 77 and is reported SKIPPED or FAIL according to its `prereqPolicy`; five scripts that exited 0 on a missing prerequisite (accessibility, visual, perf budgets, copy-whitespace parity, bench tiers) no longer do.
- **Removed** the eight legacy runners (`run-all-tests`, `run-atomic-tests`, `run-passing-tests`, `run-avalonia-tests-linux`, `run-coverage`, `run-long-tests`, `run-corpus-tests`, `run-automation-tests`); what they ran is now manifest rows.
- **The macOS NativeAOT publish builds again.** Homebrew keeps OpenSSL and brotli keg-only, so the ilcompiler link line could not resolve `-lssl` or `-lbrotlienc`; the AOT release gate had been red on this since the toolchain bump.

### Architecture and registries
- A checked architecture registry with Roslyn-derived code topology, member-level reachability, XAML structural resolution, and observed boundary drift (#1234, #1247, #1248, #1300-#1304, #1316).
- PDF capability evidence scorecards, implementation-evidence progress scoring, and test/benchmark attribution.

### Fixed
- **Encrypted assembly output is preserved** through CLI `merge`/`split` (#1343).
- **Mutation-derived state is invalidated** rather than served stale (#1326).
- **Editing-mode cleanup is idempotent** (#1268).

### Known problems at this point
- The redaction bench segfaults the test host (exit 139) 13 minutes in under the full tier, so the `redaction` grade restates the 2026-08-27 history (#1369).
- The t0 registry gate still depends on four inputs that are not committed sources: a gitignored index file, the installed-tool probe, a test that reads `logs/`, and a solution-wide trx that keeps one project's results (#1368).
- 47 render-quality contract expectations depart under the full tier's five-oracle set; triage decides whether the pins or the oracle set change (#1370).
- The capability registry measures whether evidence paperwork exists, not what is implemented: its `testRefs` cannot join to real test names at all (#1344), and 929 of 964 modes read `unknown` because nobody filled a form (#1345).
- Rendering is 3.5-7x slower than mutool on heavy pages; 72% of the Altona render is per-pixel colour conversion (#1350).

## [3.9.1] - 2026-08-29

### Security and redaction
- **Redaction now handles image-only OCR overlays and region-level JBIG2/image redaction**, with independent extractor, rendered-ink, carrier, and save/reopen assurance gates.
- **Encryption identity crypt filters and non-display carriers are preserved or scrubbed according to explicit policy**, preventing previously unexamined secret-bearing paths from being reported clean.

### Text, copy, and accessibility
- **Copy/selection quality has new reading-order and Unicode-safety coverage**, including multi-column text and unsafe display-control diagnostics.
- **Automation and accessibility release smoke remains CLI-first and platform-neutral**, with no runtime scripting compiler in shipped AOT builds.

### Performance and verification
- **A fresh-process renderer benchmark now compares Excise with independent renderers** and records wall time, RSS, and fidelity separately, including ACC and Altona stress fixtures.
- **Release documentation no longer embeds a stale version number in command examples.**

### Fixed
- **An unsigned `/FT /Sig` widget no longer gets a placeholder border** (#1005).

- **A `/MK` with a background and no border colour no longer gets an invented border** (#1005, same code path).

- **`/DA` auto-size (`0 Tf`) fits the value to the field** (#1003).

- **A synthesized `/Highlight` overshoots its quad by the quad's height ÷ 5, not by half its height** (#1004).

- **A link with no `/Border` and no `/BS` gets the §12.5.6.5 default 1 pt border** (#987).

- **A negative `Tf` size in a widget's `/DA` is a real size, not "auto-size"** (#991).

- **A synthesized field value is clipped to its widget's `/Rect`** (#991).

### Added
- **`tests/annotation-synthesis-policy.json` — appearance synthesis as data, with its evidence attached** (#993). 45 rows, one per (subtype, state, condition), each carrying the decision, the shape drawn, the fixture in full, per-oracle evidence as **bbox + shape rather than a bare count**, and the majority verdict with the size of the pool it was taken over.

### Changed
- **There is now exactly ONE content-stream state machine** (#992, #995, #996, #997).

- **The ExtGState `/Font` entry (Table 58) is implemented** (#990).

### Removed
- **`ParserDifferentialTests` (58 tests)** (#997).

## [3.8.0] - 2026-08-12

One theme: **annotations, finished and independently verified.** The app could
author 2 of the 15 annotation types its own engine supported; it now authors all
15, and — more to the point — the suite can now tell when one of them is wrong.

### Added
- **All 15 annotation types are reachable from the Annotate menu** (#912, #934).

- **`PdfAnnotation.LineEndings`** exposes `/LE`, so an arrow is now readable and not merely writable.

- **An independent structural oracle for annotations** (#933) — `QpdfReferenceTool.ListAnnotations` reads the object graph with qpdf's own parser.

### Changed
- Annotation structural invariants grew from 37 cases to 58 (#933), covering every subtype the authoring API can produce except Stamp and ImageStamp, which are covered by GUI tests instead.

### Notes for anyone reading the tests

- the image stamp passed with red and blue swapped — *a Stamp exists and the file grew* is true of a picture with the wrong colours;
- *a non-empty `/InkList`* is true of a reversed stroke and a decimated one;
- the distinct-subtype guard used by every earlier type is blind to Arrow by construction, since an Arrow **is** a Line;
- a vertex list that resets on each click still yields a valid shape, just one built from the last click or two.

### Known limitations

- **The corpus gate still judges annotations by a single most-inked oracle** (#932, #907) — so ~21 pages remain pinned as excise defects for *agreeing with the majority of renderers*.
- **A document is still opened twice** (#917) — every annotation type added this release has to write itself to both the save document and the viewer document by hand, or the saved file is correct while the screen never changes.

## [3.7.0] - 2026-08-11

Two themes. The first is the continuation of 3.6.0's corpus work — renderer and
parser defects found by measuring against independent renderers, not by user
reports. The second is **redaction honesty**: excise used to report unqualified
success over document carriers it had never examined, and now says what it did
not look at.

**A caution carried forward from 3.6.0, because it still applies.** The corpus
expectation manifests are a ratchet recording each page's current status, not a
quality result. A green gate means "nothing regressed". The gate itself has a
known defect this release did not fix — see *Known limitations* below.

### Added
- **Redaction now reports the carriers it could not examine** (#916, #905) — bookmark titles carry no position, and annotations away from the redaction box are never visited, so an area redaction cannot know whether either mentions what it removed.

- **Underline, StrikeOut and Squiggly annotations from the GUI** (#912) — Core could author fifteen annotation subtypes and the app exposed two.
- **Coverage floors ratchet up** (#909) — `check-coverage-floor.sh --update` raises a floor when coverage improves materially and **never** lowers it; a regression exits non-zero and leaves the file untouched.

### Fixed
- **Area redaction left `/Info` and the XMP packet intact** (#897) — draw a box over a name, save, and the name was still in the document title.
- **The carrier scrub ignored the caller's case sensitivity** (#905) — `RedactText` matches page content case-insensitively by default while the scrub was `Ordinal`, so redacting `smith` cleared the page and left `Smith` in `/Info /Title`.
- **Default and regex search silently missed visible text** (#924) — both read `PdfPage.Text`, which drops content on multi-column pages; only "whole words only" read the complete word list.
- **OCR could hang the application indefinitely** — `PdfOcrService` read tesseract's stdout to end and only then its stderr, which deadlocks once the child fills the stderr buffer, and then waited with no timeout at all.
- **The AOT publish warned about the artifact it produces** (#906) — four IL3050 and two IL2026 warnings, now zero.
- **Renderer and parser defects found by the corpus scan** — annotation appearances for button widgets and FreeText, and `/AP` appearances that were present and ignored (#885, #888); `/Font` in an `ExtGState` (#886, 9 pages); the CFF standard-strings table held 244 of 391 entries (#886); format 4 and 6 symbolic TrueType cmaps (#891); two name→GID routes that did not exist (#892); the page group starting opaque instead of transparent (#890); inline images whose `ID` is followed by CRLF (#887); JBIG2 `/JBIG2Globals` resolution and sequential halftone MMR plane decoding (#874); CCITT `/EndOfBlock` classified by value rather than presence (#893) and `/EncodedByteAlign` correctly reported as Group-4-only; four parser recovery gaps, one of which returned the wrong object (#869, #884).
- **The viewer rendered the same page once per grid cell on first paint** (#855).
- **Two internal gates were reporting the wrong thing.** The `ci` coverage floor was derived on a developer machine — applying CI's test filter locally does not reproduce CI's environment, because 86 corpus-gated tests skip there without announcing it, and the resulting 24-point error kept CI red for four commits.

### Removed
- **292 lines of unreachable page-render machinery** (#920) — the legacy ViewModel render path, bypassed when the bound viewer control took over display rendering and never deleted, along with an entire adjacent-page prefetch feature reachable only from it.

### Known limitations

- **Open-and-save inflates every PDF, up to 2.79x** (#923) — the writer emits no object streams or cross-reference streams, so a document opened and saved with **zero** edits grows.
- **The corpus gate is one-directional** (#904, #907) — over-draw is computed and never gated, and under-draw is scored against whichever single oracle drew the most ink. 21 of 35 defect-class pages are that scoring, not excise bugs.
- **Redaction is slow on common terms** (#919) — 7-10 seconds to redact a frequent word from a six-page form, because each match re-extracts every letter on the page.
- **A document is opened twice** (#917) — two `PdfDocument` instances kept in sync by hand.
- **Multi-column text assembly still drops content** (#899) — the letter stream is complete; the loss is in serialising it to a string.

## [3.6.0] - 2026-08-03

This release is dominated by one thing: excise's renderer and parser were
measured, page by page, against independent renderers across all four test
corpora (3,915 documents), and the defects that measurement exposed were fixed
at the root. Seven of the parser/renderer fixes below (#871, #872, #873, #878,
#881, #884, #885) were found that way, not by a user report — as was a bug in
one of the reference oracles itself (#868).

**What the corpus gate does and does not claim.** The checked-in expectation
manifests (`tests/corpus-expectations*.tsv`) are a **ratchet recording each
page's current status**, not a quality result — `update-corpus-expectations.sh`
writes every status verbatim, including statuses that encode an excise defect.
A green gate means "nothing regressed", not "every page is correct". The
remaining known gaps are tracked and still open: #874 (JBIG2), #884 (14 parser
refusals), #885/#888 (annotation appearances), #886 (embedded-subset code→GID),
#887 (a 14-page blank tail), #875 (one ambiguous page).

### Fixed
- **Hybrid-reference files resolved to a SUPERSEDED revision** (#872) — a PDF written with both a classic xref table and a cross-reference stream (PDF 32000-1 §7.5.8.4) points at the stream from its trailer's `/XRefStm`, which must be consulted *before* `/Prev`.
- **Colour-key `/Mask` was silently ignored** (#873) — an image declaring a colour-key mask (§8.9.6.4: an array of sample ranges that must not paint) had every masked sample painted opaque, so pages that use it to knock out a background rendered with solid blocks over content.
- **A failed image decode fabricated a uniform fill instead of failing visibly** (#878) — when a decoder returned fewer bytes than the image geometry requires, the renderer painted the undersized buffer anyway, producing a plausible-looking flat colour where the real image should be.
- **A self-referencing `/Parent` hung inherited-attribute lookup** (#881) — a page whose parent chain cycles made the `/Resources`, `/MediaBox` and `/Rotate` inheritance walks loop forever on untrusted input.
- **Four parser refusals that condemned whole documents** (#884, partial — 36 pages → 14) — each was excise refusing a file that Poppler and MuPDF read without complaint: an undefined indirect reference now resolves to null per §7.3.10 (a free xref entry already did); a missing `endobj` keeps the object it already parsed; a `/Length` that overruns the file yields truncated stream data rather than throwing; and a page with no `/MediaBox` anywhere in its ancestry defaults to US Letter (measured from pdftocairo) instead of being refused.
- **11 unhandled parser exceptions on untrusted input** (#871) — including an `OverflowException` from an out-of-range object number in an xref header scan.
- **Line, Polygon, PolyLine and Ink annotations were invisible without an `/AP`** (#885, partial) — §12.5.5 lets a viewer synthesise an appearance when the annotation carries none; excise drew nothing.
- **Continuous view: a page's top strip stayed blank while scrolling** (#848, #849) — content-addressed tiles are now composited into one bitmap per page.
- **Selection drag jumped to the wrong line** (#845, #850) — the drag hit-test anchors to the pointer's own line rather than an X-closer neighbour on an adjacent line.
- **GUI tests leaked every window they opened** (#706) — `MouseInputTests` called `Show()` thirteen times and `Close()` zero times; `PointerInteractionTests`, eight and zero.
- **Binary fixtures were being corrupted on Windows checkouts** — the repo had no `.gitattributes`, so `core.autocrlf` rewrote LF to CRLF inside files git guessed were text.
- **PdfBoxReferenceRenderer returned the wrong page** (#868) — it matched no shipping PDFBox version, so an oracle the suite was about to start trusting would have corroborated the wrong thing.
- **Fit-Width / Fit-Page now handle mixed portrait+landscape documents** (#847) — the "Fit" toolbar button fitted only the *current* page's width, so in a document mixing portrait and rotated/landscape pages (which share one zoom in the continuous view) a wider page overflowed the viewport and pages shifted off-center.
- **Glyph rectangles: correct width/height (matrix scale) and resolved `/Widths`** (#833, #843) — two independent extraction-geometry bugs that gave wrong glyph bounding boxes (feeding copy spacing, selection highlights, and redaction boxes).
- **Copied text no longer fuses words on tight-tracking lines** (#835) — the word-space heuristic judged the horizontal gap against the glyph *height* (`0.5·lineHeight ≈ 0.5em`), a bar above a normal word space, so lines that position words with small gaps and no real space glyph fused (`ForewordItisagreat…`).

### Added
- **The corpus rendering scan is now a gate** (#862) — page 1 of all 3,915 documents across four corpora (veraPDF 2694, pdf.js 685, Isartor 205, PDFium 331) is rendered and classified against up to five independent oracles, then checked against a per-corpus expectation manifest.
- **PDFium and PDFBox are real oracles now, not decorative ones** (#857) — the file map advertised six reference renderers; two were referenced by zero tests (PDFBox) or only by argument-string unit tests that never invoke a binary (PDFium).
- **Refusals are corroborated instead of assumed** (#882, #877) — the scan reported `AGREED_REFUSAL` on pages where **the oracles were never invoked**, so "no renderer could open this" was an assumption, not a measurement, and it masked excise-only failures.
- **The gate can detect small missing content** (#883) — it previously compared excise against whichever oracle was *closest* to excise, which is backwards: adding oracles made it detect **less** (three genuinely-missing-content pages flipped to PASS).
- **A restartable, memory-bounded full-suite runner** — `scripts/run-full-suite.sh --resume` checkpoints per step so a 30-minute run survives interruption.
- **The skip allow-list is environment-conditioned** (#854) — entries may declare `[requires: tool:NAME corpus:NAME env:NAME]`.
- **Bomb and implementation-limit fixtures are tested for what they are FOR** — Isartor contributed 10,223 of the 14,589 pages across all four corpora, and almost all of them are a single PDF/A-1b implementation-limits *violation* fixture — one file whose 10,000 near-identical-by-construction pages are 69% of every page in every corpus.
- **Corpus scans no longer lose work or collide** (#879, #880) — a chunk timeout discarded every page it had already completed; pages are now published as they finish.
- **Live visual-mutation trace harness** (#695 Phase 3 / #846) — `scripts/run-visual-mutation-trace.sh` drives a page mutation (rotate/remove/move/zoom) then a scroll sweep, zoom, and save in the **real running app** (where the compositor re-renders the continuous view, unlike the headless host), capturing a PNG per frame plus an ink-centroid trajectory and a per-phase stability summary.
- **GUI expected-effect registry** (#695 Phase 2) — builds on the Phase 1 sweep with a per-command contract: for 16 view/zoom/navigation/mode/panel-toggle commands, clicking must keep the page surface inked, flip exactly its declared panel (Outline / Thumbnails / Clipboard / Search), and leave every OTHER panel's visibility unchanged — the "a click changed the wrong region" guard Phase 1 is blind to.
- **Universal GUI click-safety sweep** (#695 Phase 1) — a headless test enumerates every command-backed leaf Button/MenuItem in a real MainWindow with a document loaded and *invokes* each one (40 commands today), asserting none throws and the app still renders a document afterward.
- **Text selection spans pages in the continuous reading view** (#832) — a drag that starts on one page and ends on another now selects across the boundary instead of being clamped to the anchor page.
- **Selection highlights are guarded against the invisible-sliver regression** (#840) — a headless test drives the full continuous-view pipeline on a font with an all-zero `/Widths` array (glyphs extract at ~0 width) and asserts the RENDERED highlight `Rectangle` visuals are at least half a glyph-advance wide, not slivers.
- **Copy-parity now measures reading ORDER, not just token sets** (#838) — the copy-whitespace gate scored word/line agreement with **order-insensitive** multiset Jaccard, so a reading-order regression (multi-column scramble) was invisible — the #774/#824 fix did not move the numbers at all.
- **Parity gates can no longer green vacuously on a tool-less runner** (#841) — `check-copy-whitespace-parity.sh` skipped (exit 0) when poppler or the corpus was absent, so on CI it measured nothing while reporting success.
- **Redaction/extraction geometry now has two independent-oracle regression gates** (#842, #839) — both guard the glyph-box path the #833/#843 fixes touch, and neither lets excise grade its own homework.
- **Copy-whitespace parity is now a ratcheting CI gate** (#837) — the harness that measures copied-text word/line agreement against poppler `pdftotext` (`CopyWhitespaceParityHarness`) now enforces per-document floors from `tests/copy-whitespace/floors.json` and fails when a score regresses; `scripts/check-copy-whitespace-parity.sh` (wired into tier `t1`) runs it and skips loudly when `pdftotext`/corpus are absent, mirroring the extraction-parity gate.

### Fixed
- **Full-width headers/footers no longer scramble two-column copy** (#774/#824) — a continuous full-width running header, footer, title, or page-number line spanning the column gutter used to fill the horizontal sweep, so column detection found no gutter and the page copied in woven row-major order ("colA-line1 colB-line1 colA-line2 …").
- **Copied text rejoins soft (line-break) hyphens** (#836) — in Smart mode (the reader-friendly default), a hyphen at a line end followed by a lowercase continuation is rejoined (`unfamil-\niar` → `unfamiliar`), matching `pdftotext` and most readers; guarded so ranges, capitalised continuations and paragraph-break hyphens stay intact.
- **Degenerate glyph widths no longer break copy spacing or hide selection highlights** (#833) — some TrueType-subset fonts (e.g.

## [3.5.1] - 2026-07-28

### Fixed
- **macOS app menu now shows "About Excise" and opens the app's own About dialog** (#834) — the bold app-name menu was showing Avalonia's built-in default "About Avalonia" (which opened the framework's `AboutAvaloniaDialog`), not Excise's.

## [3.5.0] - 2026-07-27

### Added
- **Text selection is on by default in the reading view** (#831) — selecting text is now the resting affordance of the viewer: open a document and drag, and it selects, exactly like every other PDF reader — no "Select Text" mode to hunt for first.
- **Pointer-interaction test coverage + thumbnail drag-reorder fix** (#827, batch A) — new headless-Avalonia suite `PointerInteractionTests` that drives the *real* pointer/keyboard gesture on the *real* control and asserts the downstream effect (never the VM method directly) for eight surfaces that had only command-level or no coverage: external-link click (fires `ExternalLinkClicked` + runs the confirm dialog), dangerous `/Launch` link click (fires `DangerousLinkClicked` + runs the refusal), FormAuthoring drag-to-create (fires `FormFieldRectDrawn` with a Y-flipped PDF-point rect on the correct page), form-field checkbox toggle (fires `FormFieldEdited`, mutates the `PdfField`, marks the document dirty), thumbnail drag-reorder (+ the `from == to` no-op), thumbnail click-navigate, thumbnail batch-select checkbox, and search-result row click.
- **Ctrl+wheel zoom and middle-button pan in the PDF viewer** (#827) — the viewer now handles the mouse wheel directly: **Ctrl (or ⌘) + wheel** zooms in/out (reusing the existing 25%-step, min/max-clamped zoom), while a **plain wheel** still scrolls natively and is never consumed.
- **Copied-text whitespace fidelity: paragraph + list awareness, as the default** — copying text now inserts a blank line at detected **paragraph** breaks (a vertical gap meaningfully larger than the block's typical leading) and keeps **bullet/numbered lists** (•, -, –, *, `N.`, `N)`) on tight, own-line items with their indentation preserved, so a copied list still reads as a list.
- **Column-aware reading order for text copy, as the default** (#774) — copying a selection that spans a multi-column layout (or a whole multi-column page) now yields all of column 1 top-to-bottom, then column 2, instead of interleaving the columns line-by-line across the gutter.
- **About dialog now carries a completeness-gated third-party license manifest** — the About dialog already listed every shipped NuGet package (name, version, SPDX id, copyright, verbatim license text) from the embedded `Excise.App/Assets/third-party-licenses.json`, but nothing guaranteed the list stayed complete.
- **Interactive GUI tests for file-ops toolbar/menu commands** (#816 batch 2) — `Excise.App.Tests/UI/FileOpsCommandTests.cs` executes the real `ReactiveCommand` behind Save/SaveAs/SaveFlattenedFormCopy/Open/LoadRecent/ ExportCurrentPage/ExportPages/Print and asserts the effect (bytes on disk, loaded-document state, exported PNGs, or the shown dialog message), closing a false-coverage gap where these were previously only exercised via their underlying async method with an already-known path — a mis-wired command would have passed every existing test.
- **Text selection works in the continuous reading view** (#815) — text selection used to be a mode toggle that forced single-page layout, so the default continuous reading view had no way to drag-to-select and showed no highlight.

### Fixed
- **Three menu keyboard shortcuts were advertised but did nothing** (#827) — `Ctrl+E` (Export Current Page), `Ctrl+,` (Preferences), and `Enter` (Apply Redaction) each showed an `InputGesture` in the menu but had no key handler behind them (Avalonia's `InputGesture` is display-only — every *working* shortcut is explicitly duplicated in `MainWindow_KeyDown`).
- **Keyboard shortcuts now have effect-asserting GUI coverage** (#827) — the new `KeyboardShortcutEffectTests` suite dispatches the REAL key (raw headless input for window shortcuts; routed `KeyDownEvent` for viewer/search controls) and asserts the RESULTING EFFECT — loaded/closed document, advanced search index (`CurrentSearchMatchIndex` F3/Shift+F3), rotated page (Ctrl+L/R exact angle), toggled sidebars (Ctrl+Shift+O/T), clipboard-history copy (Ctrl+C), print-explanation dialog (Ctrl+P, #621), preferences/shortcuts dialogs (Ctrl+,/F1), pending-redaction apply (Enter), viewer page nav (Left/Right) and tagged-heading nav (H/Shift+H) — rather than the old `Command.Should().NotBeNull()`, which passed even when a key was unwired (see the three-bug fix above).
- **Text-selection highlight now has automated GUI coverage** (#815) — the single-page "selection box" drawing was untested at the GUI level, so any coordinate/z-order regression (e.g.
- **Interactive GUI tests for page-organization toolbar/menu commands** (#816) — a new `PageOrganizationCommandTests` suite executes the real `MainWindowViewModel` commands a user clicks (Combine, Split, Add/Insert Before/After, Extract Current/Selected, Remove/Move/Clear Selected, Move Current Earlier/Later, Rotate Left/180) and asserts the resulting page order, count, rotation, or saved-file content — closing an audit gap where these effects were proven only by calling the underlying async methods, so a button mis-wired to the wrong method would have passed.
- **GUI test coverage: annotate/style + dialog/misc commands, batch 4 (#816)** — `AnnotateAndDialogCommandTests.cs` executes the real `ReactiveCommand` behind ten toolbar/menu entries and asserts the real effect, closing a false-coverage gap where these were previously proven only by calling the underlying viewmodel method directly or by a `NotBeNull` wiring check (the same pattern that hid #815's bug): `AddHighlightAnnotationFromSelectionCommand` and `AddStickyNoteAnnotationCommand` now assert a real annotation lands on the saved page's `/Annots`; `SetTypewriterColorCommand` asserts the active box's `Style.Color` changes; `VerifySignaturesCommand` asserts the verification summary is actually surfaced; `SecurityCommand`, `ShowPreferencesCommand`, and `AboutCommand` assert the real dialog/window opens; `ShowDocumentationCommand` and `ShowShortcutsCommand` assert the real open/show path fires without launching a real external app or driving headless overlay internals; `GoToPageCommand` asserts `CurrentPageIndex` actually moves.

## [3.4.0] - 2026-07-27
- **Interactive GUI-command coverage for redaction and search (#816, batch 3)** — `RedactionAndSearchCommandTests` executes the real ReactiveCommands behind the redaction buttons and search bar (`ApplyAllRedactionsCommand`, `ApplyRedactionCommand`, `ClearAllRedactionsCommand`, `RemovePendingRedactionCommand`, `FindCommand`, `FindNextCommand`, `FindPreviousCommand`, `JumpToSearchMatchCommand`, `CloseSearchCommand`) and asserts their real effects — closing a gap where redaction removal had only been proven through the scripting path / "doc still open", never by executing the actual Apply command.

### Added
- **PDF/UA-1 and PDF/A conformance checker** (#772) — a new `Excise.Core.Validation` namespace adds a *checker* (not an emitter): `PdfUaValidator.Validate(document)` reports a bounded, honestly-scoped subset of PDF/UA-1 (ISO 14289-1) rules that are decidable from what excise already parses — document is tagged (`/MarkInfo /Marked`), has a `/StructTreeRoot`, declares `/Lang`, has a title (Info `/Title` or XMP `dc:title`) with `/ViewerPreferences /DisplayDocTitle true`, custom structure types are role-mapped (`/RoleMap`) to standard ones, figures carry `/Alt` or `/ActualText`, heading levels don't skip, tables use `TR`/`TH`/`TD`, lists use `L`/`LI`/`LBody`, and real page text is either inside the structure tree or marked `/Artifact`.
- **Type-over (typewriter) styling UI** (#781) — the type-over engine already supported font size, colour, and text alignment (`PdfTypewriterTextStyle`/`PdfTypewriterTextOperation.WithStyle`), but nothing in the GUI called it, so every box was Helvetica 12pt black left-aligned.
- **PDF 2.0 page-level and document-level structural features: parse, model, round-trip** (#331) — page transitions (`/Trans`, all twelve ISO 32000-2:2020 §12.4.4 styles: Split/Blinds/Box/Wipe/Dissolve/Glitter/R ("Replace")/Fly/Push/Cover/Uncover/Fade, plus duration/dimension/motion/ direction/fly-scale/fly-rectangle) via `PdfPage.Transition`; page display duration (`/Dur`) via `PdfPage.Duration`; embedded page thumbnails (`/Thumb`) via `PdfPage.ThumbnailStream` (parsed and preserved, deliberately not decoded/rendered — a thumbnail strip should fall back to the renderer when null); and document/page actions (`/OpenAction` — both the modern action- dictionary form and the legacy bare-destination-array form —, `/AA` on both document and page, and the `/Names/JavaScript` name tree) via the new `PdfAction` model (`PdfDocument.OpenAction`/`.AdditionalActions`/ `.DocumentJavaScriptActions`, `PdfPage.AdditionalActions`).
- **Accessibility MCID→letter bridge: screen readers read tagged elements' real body text (#776).** Follow-up to the tagged-PDF structure layer (#631, PR #775).
- **OCG-aware text extraction now resolves OCMD membership and visibility expressions** (#336) — the per-letter hidden-layer flag (`Letter.IsInHiddenOptionalContent`) previously identified only content inside a directly-referenced Optional Content Group named in the catalog `/OCProperties /D /OFF` array, matched by name.
- **ICCBased-CMYK (N=4) overprint participation** (#803, follow-up to #634) — a fill or stroke whose colour space is an ICCBased space with four components now takes part in overprint simulation, treated as DeviceCMYK under the same nonzero-overprint-mode (`/OPM 1`) gating: a component that is exactly zero leaves that colorant of the backdrop unchanged instead of knocking it out.
- **App-wide in-session undo/redo** (#782) — a single edit-history stack (command pattern with per-operation inverse closures, plus a collection snapshot for type-over edits) now covers the reversible, pre-flatten editing state: type-over create/edit/move/delete, annotation authoring (highlight and sticky-note add), and page reorder/rotate/delete.
- **Audit flag for symbolic (3,0) glyphs no extractor recovers** (#796) — a simple symbolic TrueType with a Microsoft-Symbol `(3,0)` cmap AND an `/Encoding` renders meaningful text through its `(3,0)` glyphs, but every extractor (excise, mutool, poppler — established by #794/#795) honours `/Encoding` and extracts the WinAnsi interpretation instead.
- **Overprint simulation for Separation and DeviceN colours (#634).** Overprint (ISO 32000-1 §8.6.7) previously engaged only for DeviceCMYK fills/strokes; it now also engages for Separation and DeviceN colours whose tint transform resolves to a DeviceCMYK alternate.

### Performance
- **Renderer image decode / colour-conversion allocation cuts** (#599) — the image decode path no longer stages a large transient managed pixel buffer per image.
- **Renderer glyph-outline caching on the text hot path** (#598) — glyph outlines are now tessellated once per (typeface, size, glyph) and reused for the rest of the page instead of re-decoding the same outline on every draw.
- **Text-extraction hot path: fewer allocations, less CPU** (#600) — the `TextExtractor` content-stream parse now caches all per-font derived state (ToUnicode map, `/Differences`, the Identity / Mac-glyph-order / embedded-CID / symbol-cmap decode tables, and the CID/CMap/`/W` width geometry) keyed by the resolved font dictionary, instead of re-parsing those streams on every `Tf` operator — the dominant repeated cost, since every text block re-issues `Tf`.

### Fixed
- **Flaky redaction test: `FullwidthFormsRedactionTests` collided with the random `/ID`** (#771, #800) — the fullwidth-forms redaction test intermittently failed on macOS and Windows CI (same commit could pass on Linux and fail on macOS — definitionally non-deterministic, and it was a false red, never a real leak).

### Changed
- **Linux coverage gate restored to green** (R6 CI health) — `Excise.Core` line coverage had drifted to 92.39% on `develop`, below the 93% ratchet, reddening every merge.
- **`Excise.Cli.Tests` wall-clock cut ~93% (72s → 5s measured, `-c Release` only) by removing an accidental full rebuild** (#731).

## [3.3.1] - 2026-07-26
- **GUI interaction latency: per-page search-highlight index (#601).** Page navigation recomputed the current page's search highlights with a linear `O(total matches)` scan over every match on *every* page flip, so the cost grew with document size (a dense search on a large book — thousands of matches — made each page change scan all of them).

### Fixed
- **Symbolic TrueType with a (3,0) symbol cmap: text extraction mis-decode** (#791) — a simple (non-Type0) symbolic TrueType font that carries a Microsoft-Symbol `(3,0)` cmap subtable and ships no `/ToUnicode` addresses glyphs through an F000-based Private Use offset.

### Investigated (no code change)
- **Symbolic TrueType with a (3,0) symbol cmap AND `/Encoding` present** (#794) — the sibling case of #791 was measured and found **not to reproduce** as a excise-specific mis-decode, so no extraction/precedence change was made.

## [3.3.0] - 2026-07-26

### Added
- **Type-over tool: GUI-save independent-oracle test coverage** (#780) — closed a no-self-oracle gap in type-over save verification.
- **Type-over tool: move/resize-handle and wrap-parity test coverage** (#780) — closed the two coverage gaps left after the type-over workflow work.

### Fixed
- **Typewriter (type-over) workflow: pending edits can no longer be lost or flattened unseen** (#780) — pending type-over edits used to persist silently after leaving typewriter mode and bake into the PDF on the next save with no signal, off-page edits were never shown yet still flattened, and a plain click placed nothing.
- **RTL redaction: numbers inside right-to-left lines no longer evade removal** (#632) — a number embedded in an Arabic/Hebrew line (an ID, date, or phone number) kept its surrounding words in visual order, so a phrase-spanning-a-number search matched nothing and `RedactText` silently removed nothing while reporting success.

### Security
- **RTL redaction in Type0/Identity-H (CID) Arabic/Hebrew fonts verified with independent oracles** (#632) — the redaction-critical case where the content stream carries the word only as 2-byte CIDs (glyph indices), so the Unicode string never appears in the file and a saved-bytes search — even UTF-16BE — is structurally blind to it.
- **Type0/CID horizontal advance now scales `Tc`/`Tw` by `Th`** (#734) — for Type0 fonts the character/word-spacing contributions were applied outside the horizontal-scaling factor (`Th`), drifting extracted glyph positions on text that combines Type0 fonts with non-default horizontal scaling and non-zero spacing (ISO 32000-1 §9.4.4).
- **Renderer: horizontal Type0/CID glyph advance now applies `Tc`/`Tw`** (#734) — `SkiaRenderer.RenderCidBytes` advanced the horizontal text matrix by summed `/W` glyph widths only, never adding character spacing (`Tc`) or word spacing (`Tw`, single-byte code 32 only per §9.3.3), unlike the simple-font path and the #515 vertical Type0 path, which both already applied them.
- **Redaction on a multi-run line no longer shifts the kept text** (#758) — when `GlyphRemover` removed a text-showing operator from a multi-run `BT` block, it dropped that operator's pen advance, so kept runs after the redaction on the same line shifted left.
- **Deterministic real-number formatting in the PDF writer** (#762) — every real-number emit site (content-stream operands in `ContentStreamWriter`, object serialization in `PdfObjectWriter`, `ContentOperator.ToString`) now formats through a shared `PdfNumberFormatter`: invariant culture, at most six decimal places, trailing zeros trimmed, never exponent notation.
- **CID glyph-selection matrix: deterministic handling of missing maps** (#515, final slice) — the renderer's CID→GID resolution for Type0 fonts now handles every cell of the matrix the way the reference renderers do, each behavior verified empirically against poppler/Ghostscript (and mutool where it has CMap resources) rather than assumed: instead of falling through to identity — which indexed the CFF's unrelated glyph order with the CID and **drew an arbitrary wrong glyph**.

### Added
- **Right-to-left text selection in the viewer** (#373) — selecting a line that contains Arabic/Hebrew now copies the text in logical reading order (the way it is read) rather than the visual order it is painted in, reusing the same bidi ordering the extractor already applies (#632) instead of a second bidi pass.
- **Visible signature appearance** (#623, last remaining bullet) — a signed signature field whose widget `/Rect` has non-zero area now gets a baked `/AP /N` appearance stream (`SignatureAppearanceAuthoring` in `Excise.Core`, mirroring the annotation-authoring baked-appearance pattern from #626): a bordered box with "Digitally signed by {name}", the signing date, and any `/Reason`/`/Location` the caller supplied.
- **Tagged-PDF structure accessibility layer** (#631) — the Avalonia viewer's automation peer tree now exposes the tagged-PDF structure tree to screen readers: the page's accessible text is ordered by the structure tree when a tagged document supplies orderable `/ActualText` (falling back to geometric reading order otherwise), structure elements are surfaced as role peers (headings H1–H6, lists and list items, tables/rows/cells; figures continue to come through as `/Alt` image peers), and `H` / `Shift+H` navigate to the next/previous heading across page boundaries.
- **Remaining #626 annotation subtypes: markup, shapes, stamps, edit/reply** (#626) — `PdfAnnotationAuthoring` now covers the rest of ISO 32000-2 §12.5.6's programmatic authoring surface, each with a baked, self-contained `/AP /N` appearance stream so third-party viewers render the same pixels (excise cannot be its own oracle for this — see below): `AddSquigglyAnnotation` (§12.5.6.10) mirror `AddHighlightAnnotation`'s single-quad shape but bake a stroked line/zig-zag appearance, since (unlike Highlight) most viewers do not synthesize one for these subtypes.
- **FDF annotation import/export round-trip** (#626) — `Excise.Core.Forms.FdfSerializer` reads and writes the PDF-syntax `/FDF` annotation interchange format (the counterpart to XFDF), so annotations round-trip with tools that prefer FDF.
- **DeviceCMYK overprint rendering** (#634) — the renderer now honours `/OP`, `/op`, and `/OPM` overprint state for DeviceCMYK fills and strokes (ISO 32000-1 §8.6.7): with overprint on, a zero colorant no longer knocks out the underlying separation.
- **Screen readers announce tagged-PDF `/ActualText`** (#631) — replacement text (`/ActualText`, ISO 32000-2 §14.9.4) is exposed to assistive technology through the viewer's automation tree, so hyphenation rejoins, ligature/symbol substitutions, and pages where glyph extraction fails are read correctly.
- **XFDF annotation import/export round-trip** (#626, final headline slice) — `Excise.Core.Forms.XfdfSerializer` speaks Adobe XFDF 3.0, the interchange dialect behind Acrobat/Foxit "Export comments as data file" review workflows.
- **Apply self-signed PDF signatures — PKCS#7/CMS detached** (#623, first slice) — `SignatureApplicationService` signs a document with a self-signed or locally-held certificate: `/Sig` dictionary (`/Filter /Adobe.PPKLite`, `/SubFilter /adbe.pkcs7.detached`), correct two-pass `/ByteRange` (a fixed-capacity zero-filled `/Contents` hex hole plus a fixed-width ByteRange placeholder patched in place after serialization, so no byte offset shifts), and a BouncyCastle detached CMS SignedData backfilled into the hole.
- **Ink (freehand) annotation authoring** (#626) — `AddInkAnnotation` writes ISO 32000-2 §12.5.6.13 ink annotations from one or more polylines: `/InkList` (one inner array of x/y pairs per stroke), `/Rect` (the bounding box of every point, padded by half the pen width), stroke color (`/C`) and pen width (`/BS`) — plus a baked, self-contained `/AP /N` appearance stream that strokes each polyline with round caps and joins, so the drawing renders identically in excise, Acrobat, mutool, and pdftocairo (verified by independent-renderer differential tests).
- **FreeText annotation authoring** (#626) — `AddFreeTextAnnotation` writes ISO 32000-2 §12.5.6.6 text-box annotations: `/Contents`, a `/DA` default appearance string (color + base-14 Helvetica + size), `/Q` quadding (left/center/right via the new `PdfFreeTextQuadding` enum), optional border (`/BS`) and background fill (`/C`) — plus a baked, self-contained `/AP /N` appearance stream that draws the text (word-wrapped with real Helvetica advance widths, quadding-aware) so the box renders identically in excise, Acrobat, mutool, and pdftocairo (verified by independent-renderer differential tests).
- **Signature trust-chain validation and consolidated result states** (#466) — signature verification now evaluates the signer certificate chain (OS trust store by default; an explicit trust-anchor policy is injectable) in addition to the existing ByteRange/CMS checks, and reports a consolidated state: valid+trusted, valid-but-untrusted, invalid (modified after signing / broken signature), or indeterminate (could not verify).
- **Square and Circle annotation authoring** (#626, first slice of #271) — `AddSquareAnnotation` / `AddCircleAnnotation` write ISO 32000-2 §12.5.6.8 shape annotations with border color (`/C`), optional interior fill (`/IC`), border width (`/BS`), and — unlike the earlier sticky-note/highlight authoring — a baked normal appearance stream (`/AP /N`), so the authored shape renders identically in excise, Acrobat, mutool, and pdftocairo (verified by independent-renderer differential tests).
- **Complete predefined CJK CMap coverage — the full PDF 32000 Table 118 set** (#515) — 50 more registered encoding CMaps ship embedded (Adobe cmap-resources, BSD-3), covering every predefined name a conforming reader must support: the legacy national encodings (GBK-EUC, GB-EUC, GBpc-EUC, GBK2K, Big5 `B5pc`/`ETen`/`ETenms`/`HKscs`, CNS-EUC, EUC-JP, the RKSJ Shift-JIS family, ISO-2022 `H`/`V`, KSC-EUC, KSCms-UHC, KSCpc-EUC) and the PDF 1.5+ `Uni*-UTF16` encodings including Adobe-KR's `UniAKR-UTF16-H` (ISO 32000-2).
- **Type 3 d0/d1 glyph metrics and d1 bounding-box clipping** (#514) — the renderer now honors the metrics a Type 3 CharProc declares: when the font has no `/Widths` entry covering a code, the advance falls back to the `wx` operand of the glyph's leading `d0`/`d1` operator (`/Widths` still overrides an inconsistent `wx`, per §9.6.5); glyph-space advances map through `/FontMatrix` as a displacement vector, so rotated matrices no longer drift glyphs apart by a bogus 1/1000 scale; and the glyph bounding box declared by `d1` clips the glyph description (an all-zero box declares no bounds).
- **Vertical writing mode for Type0/CID fonts** (#515) — the `/W2` and `/DW2` vertical metric tables (PDF §9.7.4.3) are now parsed and honored across the extractor, the redaction content-stream parser, and the renderer.

### Fixed
- **Word spacing (`Tw`) no longer fires on 2-byte character code `<0020>`** in CID fonts — per §9.3.3 it applies only to the single-byte code 32 (e.g. 90ms-RKSJ's 1-byte space still gets it).
- **CID width tables are parsed by one shared, hardened parser** (`CidFontWidths`) instead of three divergent `/W` walks: indirect references are resolved at every level, junk tokens are skipped, reversed ranges are dropped, and hostile ranges like `[0 999999999 500]` are clamped to the valid CID space instead of allocating billions of entries.

## [3.2.1] - 2026-07-24

A redaction-trust release. Search and redaction now match a word regardless of
how the PDF happens to store it — several of these were **silent redaction
failures** (the tool reported success and left the word in the file). CJK text
now extracts *and* renders, and page content is exposed to screen readers.

### Fixed — silent redaction failures (search/redaction now matches however text is stored)
- **Right-to-left text is matched in logical order** (#632) — Arabic/Hebrew stored in visual order (the common single-`Tj` encoding) extracted reversed, so `RedactText` matched 0 and reported success.
- **Arabic presentation forms fold to base letters for matching** (#632) — a base-letter search now matches text stored as shaped forms / lam-alef ligatures (U+FB50–FDFF, U+FE70–FEFF).
- **Latin ligatures fold for matching** (#722) — a search for "office"/"final" now matches text stored with `ﬃ`/`ﬁ` (U+FB00–FB06).
- **Canonical (NFC) accents match** (#724) — precomposed "café" and decomposed `cafe`+U+0301 now match.
- **Arabic harakat / Hebrew niqqud are matched insensitively** (#725) — a bare-letter needle finds vocalized/pointed text.
- **Invisible separators no longer break matching** (#726) — soft hyphen (U+00AD), zero-width characters, and non-breaking spaces.
- **Fullwidth ↔ halfwidth forms match** (#727) — a keyboard "ABC"/"123" finds `ＡＢＣ`/`１２３` and halfwidth katakana.

### Added
- **Text extraction for Type0 CJK / CID fonts** (#715, #515) — `/ToUnicode` `/Identity-H|V` (name form), non-embedded Identity-H CID fonts via the standard Macintosh glyph order (#532), and embedded fonts via reverse-cmap GID→Unicode now decode correctly instead of garbling (which previously made `RedactText` silently fail on CJK).
- **Registered (predefined) CJK CMap support in text extraction and redaction** (#515 slice 2; the CJK half of #715) — a Type0 font whose `/Encoding` is a registered CMap NAME (`/UniGB-UCS2-H`, `/UniCNS-UCS2-H`, `/UniJIS-UCS2-H`, `/UniKS-UCS2-H`, `/90ms-RKSJ-H`, and their vertical `-V` variants) now decodes code→CID through the actual Adobe CMap data, and — when there is no embedded `/ToUnicode` — CID→Unicode through the `Adobe-<Ordering>-UCS2` CMap selected from the descendant's `/CIDSystemInfo` (PDF §9.10.2 method (b)).

### Fixed
- **Renderer now selects glyphs through registered CMap names** (#515 renderer slice) — `SkiaRenderer`'s Type0 path only honored an embedded `/Encoding` CMap *stream*; a registered CMap NAME fell through to identity decoding, so 2-byte character codes were misread as CIDs and CJK pages rendered as .notdef tofu even though extraction (above) read them fine.
- **Content-stream parser no longer mangles multi-byte text operands** (#515) — `ContentStreamParser` round-tripped `Tj`/`TJ` string operands through `PdfString.Value`'s document-string decode heuristics and Latin-1, clamping any byte the heuristic mapped above U+00FF to `?`.
- **Text no longer renders heavier than reference renderers** (#710, root cause of #584) — fill-mode text was rasterized through `SKCanvas.DrawText`, whose glyph masks come from the platform scaler (CoreText on macOS, hinted FreeType on Linux, DirectWrite on Windows); on macOS that added ~+0.45px of width to every stem at body-text sizes (~17% more ink on an identical embedded Type 1C outline vs mutool/pdftocairo).
- **Raw Type 1 (`/FontFile`) text keeps the platform glyph-mask fill** (#710 regression fix) — the outline-path fill above made embedded raw Type 1 faces render *worse* against the references (highlights.pdf p5, URW Nimbus Roman: DifferingPixelFraction vs mutool 0.00067 → 0.0152), because the platform's raw-Type1 raster path never applied the CFF stem darkening the outline fill was fixing — DrawText already matched mutool almost exactly there.
- **Type 3 uncolored-glyph (d1) colour semantics** (#514) — a d1 CharProc's own colour operators are now ignored so the glyph paints in the text object's fill colour, per ISO 32000-1 §9.6.5.

### Added
- **PDF page text is exposed to the platform accessibility tree** (#631, first slice) — a screen reader entering the viewer now reaches the current page's text in reading order (via a `PdfViewerAutomationPeer`), updating on page navigation and content changes.
- **Direct per-font-class rendering test matrix** (#512) — embedded TrueType/CFF/OpenType, base-14, encoding, render-mode, and Type0/CID paths are now covered by focused render tests independent of complex corpus PDFs.

## [3.2.0] - 2026-07-22

A stabilization release: viewport continuity is preserved across zoom and
view-mode changes, the Native AOT release lane publishes with zero warnings,
and saved editing output (typewriter, forms) is now verified against
independent reference renderers.

### Fixed
- **Continuous viewport anchoring across zoom** (#700) — zooming in the continuous viewer now keeps the page under the viewport centre in place and the page-number label live, instead of jumping to the top and freezing the label.
- **View-mode switch visual continuity** (#693) — switching between single-page and continuous modes carries the reading position over and uses a unified display scale, so text no longer jumps or changes size across the switch.
- **Duplicate class-handler registration** (#700) — viewer input class handlers were registered in the instance constructor, so every constructed viewer added another static handler (N-plicated event dispatch, a source of UI-test flakiness).
- **Packaged/AOT startup crash** (#593) — `FluentAvaloniaTheme`'s compiled-XAML constructor hard-references the DataGrid themes at startup; an over-eager assembly trim broke app launch in the published bundle.

### Changed
- **Native AOT publishes with zero warnings** (#593) — `ReactiveUI.Avalonia` was dropped (the main-thread scheduler is vendored as `RxSchedulers.MainThreadScheduler`; `RxApp` is gone in ReactiveUI 23), and third-party AOT/IL warning roll-ups were eliminated at the source.
- **AOT support matrix documented** (#595) — `osx-arm64` is shipped and validated by the AOT CI lane and `run-aot-smoke.sh`; `win-x64`, `linux-x64`, and `osx-x64` are explicitly deferred with probe issues.

### Added
- **Editing-output fidelity gates** (#610, #611) — typewriter and interactive form saves are now verified against mutool/Ghostscript reference renders, so regressions in what excise writes are caught by independent tools.

### CI / Infrastructure
- **Windows veraPDF install fixed** (#666) — it had never actually run (a pwsh-wrapped bash string expanded `$(find …)` as its own subexpression behind `continue-on-error`); veraPDF setup failures are now explicit on all three OS jobs, and veraPDF prints its version on Windows for the first time.
- **Branch model** — `develop` is the default branch where work lands; `main` is a stable release pointer that only ever advances to release tags.
- Removed the never-configured Gemini workflows that reported red on every PR (#699).

## [3.1.0] - 2026-07-20

A display-correctness release: text is now crisp on HiDPI displays and at any
zoom, and two live-reproduced selection/zoom display bugs are root-caused and
fixed with pixel-level regression batteries.

### Fixed
- **Crisp text on HiDPI and when zoomed** (#682, #683) — both the continuous and single-page viewers render at device-pixel resolution (zoom × device-pixel-ratio), re-rendering as you zoom instead of upscaling a 96-DPI raster.
- **Selection highlights no longer drift left** (#693) — overlay canvases are pinned to the page image's origin; at narrow zooms the highlight previously landed up to ~400 dips left of the selected text.
- **Fit-after-selection display corruption** (#697) — pressing Fit in select-text mode at HiDPI showed ~2× oversized text over blank space with seemingly orphaned highlights.
- **Quick-win batch** (#675, #674, #668, #665) — in-page links no longer dispatch double click events; a flaky AES round-trip test stabilized; skip-budget comment hygiene.

### Added
- **Thumbnail viewport window** (#687–#690) — thumbnails are evicted, prefetched, and pre-warmed around the visible window with a disk-cache trim, keeping the sidebar responsive on large documents.
- **Page-assembly permission enforcement on CLI merge/split** (#677) — `/P` bit 11 now gates `excise merge`/`excise split` (`DocumentAction.AssembleDocument`).
- **Native AOT release lane for Excise.App** (#590), validated on osx-arm64.
- Deterministic SVG→raster icon generation script (#679).

### Tests / infrastructure
- Mode-switch display invariants across modes and device pixel ratios, pixel-level displayed-text verification for mode buttons, and a fit-after-selection live-repro battery (red-checked at dpr 2).
- Project-authored test-data drift gate and the skip-budget self-test wired into tier t0 (#678).
- `EXCISE_TRACE_VIEWER=1` viewer-state probes (ViewMode/render plans/overlay origins) used for the live #697 diagnosis.

## [3.0.0] - 2026-07-18

**The project is renamed from `pdfe` to `Excise`.** Same engine, same
philosophy (a tool must not be its own oracle for the property it exists to
guarantee) — new name, chosen to say what the product does: content isn't
covered, it's *excised*, and the removal is proven against independent tools.

This is the first tagged release since 2.28.0, so it also carries the changes
documented in the (never-tagged) **[2.29.0]** (test-integrity gates) and
**[2.30.0]** (the AES-256/AES-128 encryption epic, #624/#639–#644, and the
Make Searchable GUI) sections below.

### Changed — BREAKING (why this is a major version)
- **CLI command `pdfe` → `excise`.** `excise redact in.pdf out.pdf "secret"`, `excise info`, `excise render`, … — same commands, same flags.
- **Library namespaces / assemblies / NuGet ids `Pdfe.*` → `Excise.*`**: `Excise.Core`, `Excise.Rendering`, `Excise.Avalonia`, `Excise.Ocr`, `Excise.Cli`; the desktop app is `Excise.App`.
- **App identity**: window title, macOS bundle (`cl.skpt.excise`), and Linux desktop id updated to Excise.
- **Repository** renamed `github.com/marctjones/pdfe` → `.../excise` (old URLs redirect).

### Added
- **New document-first app icon.** A PDF page with a cleanly *excised* line — a see-through slot where text was, not a black bar hiding it — expressing the product in one mark.
- **First-class in-page links in continuous view** (#667) — click-to-follow and hover affordance for internal/GoTo and URI link annotations while scrolling.

### Notes
- No engine behavior changed in the rename; the redaction, encryption, and rendering pipelines are byte-for-byte the 2.30.0 code under new names.
- The two blocking roadmap tracks — **Redaction Trust** and **Document Security** — are complete and closed.

## [2.30.0] - 2026-07-17

The encryption release: excise now WRITES password-protected PDFs — the full
#624 epic (#639–#644) landed and closed in one pass, every piece verified
against independent readers (qpdf, mutool, Ghostscript, pdftoppm), never
against excise itself. Alongside it: a sweep of redaction-trust extraction
fixes that emptied the #651 adversarial-corpus allowlist, the "Make
Searchable" OCR feature reached the GUI, and a rendering positioning bug
that had been misattributed to font scaling for months was root-caused and
fixed.

Note: the `[2.29.0]` section below was documented on 2026-07-13 but never
tagged — v2.30.0 is the first tagged release containing those changes too.

### Security
- **Empty owner password no longer grants passwordless full authority** (found and fixed pre-release, during #644 verification — no released build was ever affected).

### Added
- **Encryption writer: AES-256 (V5 R6, PDF 2.0 native) and AES-128 (V4 R4, CFM=AESV2)** (#639, #640, part of the #624 encryption epic).
- **Password management: Document > Security dialog and `excise encrypt` / `excise decrypt`** (#641).
- **Multi-reader encryption interop gate** (#644). 37 assertions covering both algorithms × four independent tools (mutool, qpdf, Ghostscript, and a new pdftoppm oracle) × correct/owner/wrong/absent password, plus semantic `/P` verification via qpdf and an anti-vacuity guard (`EXCISE_REQUIRE_ENCRYPTION_INTEROP_TOOLS=1` makes an all-tools-missing run a hard failure).
- **Make Searchable in the GUI** (#658, completing #627).
- **Encryption is preserved across redact/edit/save round-trips** (#643, part of the #624 encryption epic).
- **Document permissions (`/P`) are surfaced and enforced** (#642, part of the #624 encryption epic).

### Fixed
- **Redaction-trust extraction sweep — the #651 adversarial-corpus allowlist is now empty.** The #648 gate's original finding (11 pdf.js fixtures where excise catastrophically under-extracted vs.
- **Embedded-CFF text ignored character/word spacing when drawing** (#652).
- **Trust PDF `/Widths` over embedded-font `hmtx` for inter-glyph advance** (#584) and **ShadingType 5/7 wired into pattern-fill dispatch** (#633).
- **PDF string-literal line-continuation escape handled** (#637).
- **Continuous-view cache is byte-budgeted** (#615): the page cache is bounded by memory (200 MB) instead of a flat page count, so mixed-size documents can't blow past intended memory use.
- **Four flaky/incorrect UI tests root-caused** (#653): a view-mode default mismatch, not layout timing — and the investigation found link click/hover has no continuous-mode implementation at all (filed #667).
- Test-infrastructure hardening: skip-budget gates extended to every test project with real CI-log-verified allowlists (#655, #663, #664, #654); corpus-resilience and adversarial-extraction gates (#648) plus the corpus-wide extraction-parity floor gate (#645); test tiers T0–T3 with one entry point (#646); per-OS CI jobs (#647); Excise.Core coverage gate restored to 93% (#603); font-parser fuzzing closed a real hang and crash (#648).

### Changed
- **`--allow-decrypt` flipped meaning** with #643 (see Added): #638 had made "saving an encrypted document decrypts it" loud and fail-closed because excise could not write encryption; now that it can, preservation is the default and `--allow-decrypt` is the explicit plaintext opt-out.
- Printing removed from the roadmap as an intentional decision (#621, #622).

## [2.29.0] - 2026-07-13

User-facing: continuous scroll is the default again, and "go to page N" now
actually goes there. Under the hood: the test suite can no longer lose coverage
silently, and a performance change can no longer quietly rewrite what a
correctness test considers correct.

### Fixed
- **Continuous mode swallowed programmatic navigation.** "Go to page N" — an outline click, the page-number box, a jump to a search hit — could be silently discarded and land the user on page 1.

### Changed
- **Continuous scroll is the default view mode again**, now that the navigation race above is fixed.

### Test integrity (#617, #618, #619, #620)
- **Coverage can no longer vanish silently.** `scripts/check-skip-budget.sh` fails the build when the set of skipped tests changes in either direction.
- **A perf change can no longer rewrite a correctness assertion quietly.** `scripts/check-gate-asymmetry.sh` (in CI) fails a change that touches a performance-sensitive path *and* rewrites a test's expected values, unless the commit says so explicitly.
- **The 144-page display sweep no longer fails on machine load.** It owns its deadline and reports what actually happened; `scripts/run-gui-display-sweep.sh` shards it (one shard of four: 1m24s, vs 5–20min).
- **Geometry tests state invariants, not pinned numbers**, so they survive a legal optimization and still fail an illegal one.
- **CLAUDE.md corrected**: it was pointing contributors at a redaction directory that does not exist, listing closed issues as current, and — worst — prescribing a redaction test assertion that is **blind** to three of the leaks fixed in 2.28.0.

## [2.28.0] - 2026-07-13

**Security release. Two redaction leaks are fixed. Upgrading is recommended for
anyone using excise to redact sensitive documents.**

Both fixed leaks share one root cause: redaction was verified by asking excise's
own text extractor whether excise had removed the text. That extractor reads the
content stream and nothing else, so text surviving in any other carrier was
reported as a clean redaction — by a fully green test suite.

### Security

- **Fixed: redacted text survived in the structure tree of tagged PDFs (#636).** `/ActualText` and `/Alt` restate the text of a marked-content span.
- **Fixed: redacted text survived in document-level carriers (#608).** The XMP `/Metadata` packet, outline (bookmark) titles, and annotation `/Contents` were never scrubbed — only `/Info` was, and only in the GUI.
- **Verified (was only asserted in a comment): a full save garbage-collects the previous revision**, so an incremental-update PDF cannot retain the un-redacted page.
- **New: redaction is now verified by tools that are not excise** (#606, #607, #609) — independent extraction (mutool), independent rendering (Ghostscript) as a before/after ink differential, and the full corpus.

### Known security limitations (unchanged from 2.27.1 — not introduced here)

- **Redaction is silently incomplete where text extraction is blind (#637).** Where excise cannot read text, it cannot redact it, and it reports success anyway.
- **Redacting an encrypted PDF returns an unencrypted copy (#638).** The writer cannot emit `/Encrypt`.
- **`/P` permissions are parsed but never enforced (#642).**

### Added
- Continuous scroll can now be enabled from View > Continuous Scroll and the choice is remembered across sessions (`ContinuousScrollEnabled`).
- `PdfDocumentSanitizer.ScrubTerms` (public API, additive) — removes redacted terms from `/Info`, XMP `/Metadata`, outline titles, and annotation `/Contents`.

### Deferred to 2.29.0
- **Continuous scroll as the default view mode.** Enabling it by default surfaced a pre-existing navigation race in the viewer: a programmatic "go to page N" (outline click, page-number box, search hit) issued before layout settles is swallowed by the scroll→page sync and silently lands on page 1.

### Changed
- Continuous-scroll page rendering now coalesces render passes and de-duplicates in-flight tile requests, so fast scrolling through large documents no longer queues and cancels a render for every intermediate scroll position.

### Fixed
- View and Tools menu checkmarks (Show Outline, Show Thumbnails, Show Clipboard History, Continuous Scroll, Reveal Hidden Text, Reveal Rasterized Hidden Text) stayed permanently checked and did nothing when clicked.
- Leaving an editing mode (redaction, text selection, form authoring, typewriter) now restores the saved continuous-scroll preference.
- Suppressed the tooltip on the status-bar page arrows, whose popup made the small footer targets hard to click while the status bar was re-measuring.

## [2.27.1] - 2026-07-08

macOS bundle identity correction release. No intended public API break.

### Changed
- Changed the macOS app bundle identifier from `com.marcjones.excise` to `cl.skpt.excise` so LaunchServices, Finder/Open With, and packaged GUI smoke target the skpt-owned excise app identity.
- Updated packaged GUI smoke shutdown to address the new bundle identifier.

### Tests
- Release smoke passed for `2.27.1` with the quick, package, and packaged-GUI gates: `logs/release-smoke_20260708_021515`.

## [2.27.0] - 2026-07-08

GUI search responsiveness and release-gate hardening release. No intended
public API break.

### Changed
- **Search and indexing hot paths.** Reused the page letter cache for page text and word extraction, made document text-index builds single-flight, skipped annotation search work on pages without annotations, and removed per-match word list allocations from search result bounds calculation.
- **Background indexing responsiveness.** Delayed search-index startup after document open and page mutations so first-page interaction stays responsive, while keeping the index available for fast repeated searches.
- **Search result publication.** Batched search-match publication to the UI, deferred first-match navigation behind the result update, and recorded worker, UI queue, UI publish, and total search timings for hotspot reports.
- **Status-message accuracy.** Cleared `Opening PDF…` once the document is usable and hardened search cancellation/close paths so stale `Searching…` status and inline progress text do not remain visible.

### Added
- **Status-message regression audit.** Added UI tests that verify document-open and cleared-search status transitions remain accurate.
- **Icon resource regression audit.** Added a main-shell `PathIcon` `StaticResource` sweep so toolbar and menu icon references fail tests if an icon resource is missing.
- **Search subphase hotspot reporting.** Added `gui.search.worker`, `gui.search.ui-queue`, `gui.search.ui-publish`, and `gui.search.total` to the GUI workflow performance reports.

### Tests
- Stabilized headless GUI fixture checks and encrypted redaction fixture skips on machines where optional encrypted fixtures are unavailable.
- Aligned the core coverage gate with the current baseline so CI fails on real regressions instead of stale thresholds.

## [2.26.0] - 2026-07-07

Native AOT and GUI hot-path responsiveness release. Additive public API change
in `Excise.Avalonia`; no intended breaking change.

### Added
- **Native AOT release lane (#590-#595).** Added `scripts/run-aot-smoke.sh` and wired `scripts/release-smoke.sh --only=aot` so the GUI AOT build can be published, packaged, warning-audited, and optionally exercised with packaged GUI smoke evidence.
- **GUI hotspot regression reporting (#596, #601).** Added structured GUI workflow hotspot reports for document open, continuous scroll, page jumps, search, annotation, forms, redaction, save, and close workflows.
- **Full GUI responsiveness coverage (#601).** Added end-to-end responsiveness tests and catalog coverage for the long-document and broad workflow phases that should stay below human-visible interaction budgets.

### Changed
- **Viewer-owned display rendering (#601).** Shifted display rendering ownership into the viewer, cached rendered pages as bitmaps, and exposed the additive `PdfViewerControl.RenderVersion` API so hosts can explicitly invalidate viewer caches after visual document changes.
- **Continuous-view hot path (#601).** Cached continuous page layout positions and optimized visible-page lookup for long-document scrolling.

### Tests
- Regenerated the `Excise.Avalonia` public API approval baseline for the intentional `RenderVersion` addition.
- Redaction gates remain required for this release line: `dotnet test ...

## [2.25.0] - 2026-07-04

Benchmarking and renderer-performance release. No intended public API break.

### Added
- **Benchmark suite (#344, #357).** Added `Excise.RenderTools benchmark-suite` and wired `scripts/run-benchmarks.sh` so one command emits `benchmark-report.json`, `benchmark-pages.csv`, and `benchmark-report.md` covering excise parse/text/render speed, external-reference fidelity, RMSE/SSIM metrics, tool availability, and subprocess-only license isolation.
- **Benchmark regression gate (#344, #357).** Added a release-smoke benchmark gate plus a deterministic CI gate that runs the benchmark suite in synthetic no-oracle mode and fails on excise parse/render/redaction regressions.
- **Redaction-completeness signal (#357).** The benchmark report now includes a synthetic glyph-level redaction check so speed reporting does not drift away from excise's security-critical differentiator.

### Changed
- **Benchmark wrapper (#344).** `scripts/run-benchmarks.sh` now runs the benchmark suite by default, keeps `corpus-hotspots` and `gui-display-hotspots`, and exposes `benchmarkdotnet` for the isolated `Excise.Benchmarks` microbenchmark project.
- **RenderTools exit codes (#344).** Utility commands now normalize handler `Environment.ExitCode` the same way the public CLI does, so failed benchmark gates return a non-zero process exit.

### Tests
- `BenchmarkSuiteTests` covers oracle parsing, report generation, license metadata, redaction-completeness reporting, and non-zero regression exits.
- Local reference smoke passed with MuPDF, Poppler, and Ghostscript available: `logs/benchmarks/v2.25-reference-smoke`.

## [2.24.0] - 2026-07-04

UX, icon, and visual-polish audit release. No intended public API break.

### Changed
- **Vector shell icons (#559).** Replaced the main menu, toolbar, and empty state emoji icon affordances with local vector `StreamGeometry` resources so the shell no longer depends on platform emoji fonts for core commands.
- **Toolbar layout (#559).** Reserved the right side of the toolbar for zoom controls and placed the main action strip in a horizontal scroll region.

### Added
- **Screenshot-backed UX/icon audit (#559).** Added `VisualPolishAuditTests` and `scripts/run-ux-icon-audit.sh`, which capture headless screenshots for empty/open, document navigation/page organization, search, redaction, forms, typewriter/annotation, and preferences states and write `ux-icon-audit.json` plus a markdown report.
- **UX release gate (#559).** Added `scripts/release-smoke.sh --quick --only=ux` and release-checklist coverage so design-quality review stays separate from renderer/display parity.

### Tests
- v2.24 UX/icon audit passed: `logs/ux-icon-audit/v2.24-local` (`VisualPolishAuditTests`, screenshots, and manifest).
- Full Debug build passed: `dotnet build excise.sln -c Debug`.

## [2.23.0] - 2026-07-04

Automation API and platform integration release. Additive public API change in
`Excise.Core.Automation`; no intended breaking change.

### Added
- **Stable CLI automation contract (#561).** Added `excise batch` for JSON workflows with structured final reports, optional report files, progress NDJSON on stderr, documented exit codes, relative-path resolution, and password-aware document open without writing passwords to reports.
- **JSON CLI output (#561).** Added `--json` output to `excise info`, `excise text`, and `excise render`, and added `--password` handling to `info` and `text` to match the render command.
- **Automation command metadata (#561).** Added `automation.batch` to the shared command registry and corrected hidden-text audit metadata to point at the existing `audit` CLI command.
- **Platform examples (#564, #567, #568, #574).** Added AppleScript, Shortcuts, PowerShell, Power Automate Desktop, and Linux/GNOME examples that call the CLI/batch JSON contract instead of clicking the GUI.
- **Automation release gate (#561, #574).** Added `scripts/run-automation-smoke.sh` and wired it into `scripts/release-smoke.sh --only=automation`.

### Security
- **Automation boundary (#565).** Documented the CLI-first threat model: no background GUI automation listener is enabled by default, Release builds still exclude Roslyn GUI scripting unless explicitly enabled, mutating batch commands require explicit output paths, in-place overwrite is refused, and redaction requires `confirmDestructive: true`.

### Tests
- Focused gates passed: `BatchAutomationCommandTests`, `CommandMetadataCommandTests`, `PdfCommandRegistryTests`, and `PublicApiApprovalTests`.
- Full Debug build passed: `dotnet build excise.sln -c Debug`.

## [2.22.0] - 2026-07-04

Accessibility and assistive-technology readiness release. Additive public API
change in `Excise.Core.Automation`; no intended breaking change.

### Added
- **Shared semantic command metadata (#562).** Added `Excise.Core.Automation` with stable command IDs, labels, descriptions, shortcuts, CLI verbs, parameters, result fields, disabled reasons, and destructive/security flags.
- **CLI command metadata (#562).** Added `excise commands` and `excise commands <id> --json` so automation and batch workflows can query the same command model used by the GUI.
- **Accessibility command binding (#569).** Added the Avalonia `CommandAccessibility.CommandId` attached property, binding command metadata into accessible names, help text, unavailable status, and tooltips across the main menu, toolbar, search bar, page controls, redaction controls, and status surfaces.
- **Accessibility release gate (#570, #573).** Added `scripts/run-accessibility-smoke.sh` and wired it into `scripts/release-smoke.sh --only=accessibility`, producing a JSON report with automated check status and platform accessibility-tree probe status.
- **Accessibility checklist (#566, #570).** Added `docs/ACCESSIBILITY_RELEASE_CHECKLIST.md` for macOS AX/VoiceOver, Windows UI Automation, and Linux/GNOME AT-SPI verification on dedicated runners.

### Changed
- **Keyboard-only and dialog semantics (#572).** Preferences, Save Redacted Version, About, and dynamically-created message/prompt dialogs now expose accessible names/help text plus default/cancel button semantics.
- **Release checklist.** Accessibility is now reported separately from GUI display parity and packaged-app smoke.

### Tests
- v2.22 accessibility smoke passed: `logs/release-smoke_20260704_135843` (`accessibility` gate PASS).
- Focused gates passed: `PdfCommandRegistryTests`, `CommandMetadataCommandTests`, `AccessibilityRegressionTests`, `GuiWorkflowCoverageMatrixTests`, `DocumentationClaimTests`, and `PublicApiApprovalTests`.
- Full Debug build passed: `dotnet build excise.sln -c Debug`.

## [2.21.0] - 2026-07-04

GUI responsiveness and packaged-app release-gate hardening release. No intended
API break.

### Added
- **GUI responsiveness reporting (#577, #581, #582).** The desktop app records open-to-first-page-visible timing, background phase ordering, render cache stats, and PASS/WARN/FAIL budget status in a JSON report that release smoke can consume.
- **Packaged app responsiveness smoke (#582).** `scripts/release-smoke.sh` now supports a packaged-GUI direct-exec mode that launches the built macOS app with a real PDF, captures app stdout/stderr, validates the first-page report, and avoids taking keyboard or mouse focus by default.
- **Interaction latency coverage (#578, #583).** Focused GUI tests cover direct input paths for search typing, text selection feedback, redaction preview, form authoring, and form edits, plus first-page-before-background-work ordering.

### Changed
- **Render scheduling and cache behavior (#575, #579).** Visible page renders cancel/drop stale work, adjacent-page prefetch is sequenced behind the visible page, lazy thumbnail placeholders avoid front-loading all thumbnail renders, and responsiveness reports include cache-hit/miss and cache-size signals.
- **macOS packaged smoke stability.** The packaged-GUI smoke now wakes the active display briefly before launching the app, avoiding Avalonia native render-timer startup failures when the laptop display is asleep.
- **Benchmark wrapper cleanup (#536).** `scripts/run-benchmarks.sh` now routes through the maintained render-tooling entry points so corpus hotspot reports can separate excise render cost from reference-render and comparison overhead.

### Tests
- Focused responsiveness and scheduling gate passed: `dotnet test Excise.App.Tests/Excise.App.Tests.csproj -c Debug --filter "FullyQualifiedName~GuiResponsivenessBudgetTests|FullyQualifiedName~MainWindowRenderSchedulingTests|FullyQualifiedName~PdfRenderServiceCacheTests|FullyQualifiedName~ResponsivenessReportTests|FullyQualifiedName~GuiWorkflowCoverageMatrixTests"`.
- Packaged release smoke passed: `logs/release-smoke_20260704_133123` (package and packaged-GUI direct-exec gate; app first-page visible in `108ms` on the generated six-page smoke PDF).
- Broader cross-library benchmark epics (#344, #357) remain open; this release ships the GUI responsiveness gate and hotspot aggregation cleanup, not the full future benchmarking system.

## [2.20.0] - 2026-07-04

GUI interaction and redaction hardening release. No intended API break.

### Added
- **Adversarial redaction regression coverage (#555).** Added generated tests for AcroForm values and appearances, annotations and appearance streams, partial glyph overlaps, rotated text, hidden optional-content layers, password-protected fixtures with documented passwords, incremental-update previous revisions, and OCR/scanned-image recovery cases.
- **Packaged GUI smoke evidence (#558, #571).** Added `scripts/run-packaged-gui-smoke.sh` and wired it into `scripts/release-smoke.sh --packaged-gui`, producing JSON/markdown reports, launch logs, and screenshot artifacts for the packaged macOS `.app`.

### Changed
- **Redaction save safety.** Saved redacted copies now serialize only objects reachable from the current trailer roots, which prevents stale previous revisions, annotation appearances, and orphaned image/form content from being re-emitted.
- **Scanned-image redaction.** Named image XObjects removed from redacted page content are pruned from page resources when no surviving page content uses them, so object bytes do not remain reachable after save.
- **Redacted-copy safety report.** The GUI safety report now includes a raster redaction audit that warns/fails closed when raster image content still overlaps requested redaction areas.
- **GUI input coverage.** Previously skipped headless keyboard/mouse tests now use Avalonia Headless input injection, and release docs distinguish those routed-event tests from packaged-app launch evidence and opt-in native System Events key/mouse smoke.

### Tests
- Required redaction gate passed after redaction changes: `dotnet test --no-restore --filter "FullyQualifiedName~Redaction"`.
- Focused OCR/image redaction and redacted-copy safety tests passed.
- v2.20 release smoke passed: `logs/release-smoke_20260704_124540` (docs, build, redaction, signature, UI workflow, macOS package, packaged-GUI evidence, and diffcheck).

## [2.19.0] - 2026-07-04

Everyday PDF workbench final release gate. No intended API break.

### Changed
- **Release rendering dashboard (#491, #535, #546).** The current full contract-driven rendering report classifies `14,979/14,979` scanned pages as release `PASS`, with `0` missing contract pages, `0` failed expectations, and `0` unreviewed or rejected `PASS_ONE` rows.
- **CMYK, ICC, and transparency rendering.** DeviceCMYK transparency-group preview now uses document output-intent information where available, ICCBased CMYK and `/DefaultCMYK` paths use the managed ICC preview evaluator, and CMYK soft-mask/screen-blend and knockout cases from the release corpus are classified against accepted reference targets.
- **GUI display parity (#537, #541).** The headless GUI display suite now checks that the displayed Avalonia bitmap matches the renderer output, including the ACC compensation-report cover page.
- **Corpus tooling and progress reporting.** Long rendering runs write incremental/progress JSON, support large-PDF page sharding, use documented passwords from rendering contracts, and reclassify existing raw reports against current contract expectations without rerendering reference pages.
- **Release scope.** Broad font-model completion (#512, #513, #514, #515, #532), renderer performance optimization (#536), and narrower future renderer-quality issues remain tracked, but are explicitly deferred from this tag because the current release dashboard is clean.

### Tests
- Rendering quality reclassification: `logs/render-quality/release-prep-20260704/full-current-quality.json` reports `14,979 PASS`, `0` missing contracts, and `14,979` expectation passes.
- `dotnet test Excise.Cli.Tests/Excise.Cli.Tests.csproj --filter "FullyQualifiedName~CorpusScanClassificationTests"` passed: `42` passed, `0` failed.
- Release smoke evidence: signature, UI workflow, and PDF 2.0 renderer-conformance gates passed.

## [2.15.0] - 2026-06-11

Form workflow hardening release. Additive; no breaking changes.

### Added
- **Explicit flattened form copy workflow (#457, #459, #460).** The desktop app now exposes **Flatten Form** / **Save Flattened Form Copy...** so users can choose between preserving interactive form fields and baking values into static page content.
- **Form widget metadata API (#459).** `PdfField` now exposes effective `/Ff` flags, checkbox/radio/choice helpers, and `PdfFieldWidget` metadata so consumers can distinguish checkboxes, radio groups, combo boxes, push buttons, and per-widget export values.

### Changed
- **Filled-form saves now persist the edited values (#460).** The desktop form overlay synchronizes edits and authored fields into the service-owned document before save, so interactive filled forms round-trip correctly through Save As.
- **Form field keyboard workflow is more deterministic (#458).** Fields are ordered top-to-bottom/left-to-right for tab traversal, focus styling is clearer, single-line fields commit on Enter, multiline fields commit on Ctrl+Enter, focus loss commits, and Escape restores the last committed value.
- **Flattened form appearances are stronger (#459).** Text is clipped/wrapped within widget bounds, radio groups draw only the selected widget, and `/NeedAppearances` is parsed using the spec key while remaining compatible with older pluralized fixtures.
- **Save labeling is clearer for original documents (#460).** Original PDFs with form edits now advertise **Save Filled Copy** rather than the generic **Save a Copy** label.

### Tests
- Build remains warning-free.
- Focused core AcroForm/public-API tests passed: 44 passed.
- Focused desktop form/viewmodel workflow tests passed: 157 passed.
- Required redaction filter passed after touching shared save workflow code.
- Full built test suite passed locally: 7034 passed, 53 skipped.

## [2.14.0] - 2026-06-11

Flat-PDF typewriter editing release. Additive; no breaking changes.

### Added
- **Typewriter flat text editing (#453, #454, #455, #456).** The desktop app now has a Typewriter mode for placing, editing, moving, resizing, and deleting pending text boxes on ordinary PDF pages.
- **Core typewriter operation model.** `PdfTypewriterTextOperation`, `PdfTypewriterTextStyle`, and `PdfTypewriterTextApplier` provide a small immutable operation model and flattening service on top of `PdfGraphics`.
- **Viewer typewriter overlay API.** `PdfViewerControl` exposes `TypewriterTextOperations` plus created/edited/bounds/deleted events so hosts can keep pending flat-text edits in their own view models.

### Changed
- **Save state distinguishes redaction from ordinary edits.** Original files with pending redactions still use the redacted-copy workflow; original files with typewriter/form/page edits now advertise **Save a Copy** instead of the redaction-specific save label.
- The macOS native menu and in-window Edit menu now include Typewriter Mode.

### Tests
- Build remains warning-free.
- Core typewriter/edit/public-API tests passed: 11 passed.
- Avalonia public-API tests passed: 2 passed.
- Focused desktop viewmodel/viewer/typewriter workflow tests passed: 172 passed.
- Required redaction filter passed after touching the redaction save path.
- Full built test suite passed locally: 7025 passed, 53 skipped.

## [2.13.0] - 2026-06-10

Architecture hardening checkpoint release. No intended PDF behavior changes.

### Changed
- **MainWindowViewModel workflow split (#449).** Command initialization, form-authoring, hidden-text reveal, and redaction workflow code now live in focused partial modules, reducing the size and review risk of the main desktop view model while keeping the existing command and binding surface intact.
- **Renderer component split (#450).** `SkiaRenderer` path rendering and rendering state types were moved into focused renderer files without changing the public rendering API.
- **Viewer-control type split (#451).** `PdfViewerControl` event argument types and view/interaction enums now live in a separate partial file, keeping the control implementation more focused while preserving API compatibility.
- **Edit-operation foundation (#452).** Added a small immutable `PdfEditOperation` model for future typewriter, form, page-organization, redaction, and annotation workflows without enabling new editing behavior yet.
- **Dictionary optional-read helpers (#427).** `PdfDictionary` now exposes explicit `TryGetString` and `TryGetArray` helpers, and the document writer uses `TryGetArray` when preserving trailer `/ID` values.

### Tests
- Build remains warning-free.
- Focused core public API/edit/dictionary tests passed: 87 passed.
- Avalonia public API tests passed: 7 passed.
- Focused desktop viewmodel/keyboard/redaction tests passed: 238 passed, 4 skipped.
- Focused rendering/operator/differential tests passed: 222 passed, 2 skipped.
- Full built test suite passed locally: 7011 passed, 53 skipped.

## [2.12.2] - 2026-06-10

macOS integration checkpoint release. No PDF behavior changes.

### Fixed
- **macOS native menu integration (#447).** The desktop app now installs a native macOS menu bar and hides the in-window menu on macOS, while keeping the in-window menu visible on Windows and Linux.
- **macOS titlebar spacing (#447).** The custom title label is shifted away from the traffic-light window controls on macOS so the title text no longer overlaps the close/minimize/zoom buttons.

### Tests
- Build remains warning-free.
- Focused GUI/viewmodel slice passed: 176 passed, 3 skipped.
- Full built test suite passed locally: 7001 passed, 53 skipped.

## [2.11.0] — 2026-06-08

Archival conformance + viewer-quality release. Additive; no breaking changes.

### Added
- **PDF/A-1b conformance (#425).** Embedded subset CID fonts now emit a `/CIDSet` in the FontDescriptor (covering all glyph slots of the retain-gid subset, as PDF/A-2 §6.2.11.4.2 requires it be complete).
- **Sharp high-zoom in the continuous reading view (#371 pt1).** Continuous mode now renders each page at a zoom-aware DPI (scaling with zoom, capped to bound memory) and caches by `(page, dpi)`, so zoomed reading stays crisp instead of upscaling a fixed-DPI bitmap.

### Developer tooling
- **`Excise.Benchmarks` (#344).** A BenchmarkDotNet project measuring parse / render / text-extract (replacing the orphaned `run-benchmarks.sh` target); kept out of the shippable graph.

## [2.10.0] — 2026-06-08

Library DX + authoring-correctness release. Additive; no breaking changes
(public-API gates confirmed).

### Added
- **Public-API gate for the viewer libraries (#384).** A new lightweight, non-GUI `Excise.Avalonia.Tests` project snapshots the public surface of `Excise.Avalonia` and `Excise.Rendering` against committed baselines (same treatment `Excise.Core` got in #383) — any API change now fails CI until the baseline is intentionally regenerated.
- **`PdfField.ButtonExportValues` (#424).** For a Button field (e.g.

### Fixed
- **Base-14 text encoding mojibake (#426).** `PdfFont.EncodeString` formatted the Unicode code point in decimal as a `\ddd` escape, but PDF reads `\ddd` as octal — so `é`, `—`, `·`, curly quotes etc.

## [2.9.0] — 2026-06-08

Viewer + macOS-reader + archival release. Additive; no breaking changes
(public-API gate confirmed for `Excise.Core`).

### Added
- **Continuous (reading) view mode for `Excise.Avalonia` (#371).** New `PdfViewerControl.ViewMode` (`PdfViewMode.SinglePage` default | `Continuous`).
- **macOS: open PDFs from Finder / be a default reader (#420).** The app handles the macOS file-activation event (Finder double-click, Dock, `open -a`), and the generated `.app` `Info.plist` declares `CFBundleDocumentTypes` for `com.adobe.pdf` so excise registers as a PDF handler.
- **PDF/A archival output.** `PdfDocumentBuilder.PdfA(PdfAConformance.PdfA2B)` adds the document structures PDF/A requires at save time — an XMP metadata packet with the `pdfaid` identifier and an sRGB OutputIntent (embedded ICC profile).
- **Trailer `/ID`.** Newly authored documents now always get a file-identifier array in the trailer (ISO 32000-1 §14.4) — required by PDF/A and recommended generally; an existing `/ID` is preserved.

### Fixed
- **Chronic headless GUI test host-crash (#363), part 2.** The headless test runner now closes each test's windows afterward (tracked via Avalonia's global routed-event streams), bounding the shared dispatcher's live-window set, and the heavy `*_MatchesBaseline` visual-regression tests are excluded from the PR gate (owned by the nightly job).

## [2.8.0] — 2026-06-08

Operator render-coverage release (#350). Additive; no breaking changes.

### Added
- **Dash pattern (`d`) rendering.** The dash operator was parsed but ignored by the renderer, so dashed strokes drew solid.
- **Authoritative operator inventory test.** One stream exercising every standard content-stream operator, each asserted to parse **and** survive a parse→write→parse round-trip through `ContentStreamWriter`.

### Tests
- **Shading (`sh`) render output is now actually verified.** Earlier shading tests referenced a `/Shading` resource the test PDFs never contained, so the axial/radial gradient code path ran as a no-op.
- Dash render tests assert real behavior (a dash leaves measurable gaps vs.

## [2.7.0] — 2026-06-06

Fillable-table authoring + PDF/UA accessibility hardening. Additive; no breaking
changes (public-API gate confirmed).

### Added
- **`PdfDocumentBuilder.FillableTable(...)`.** Renders a table whose body cells are interactive AcroForm fields (text input, checkbox, or dropdown per cell) — a fillable grid.
- **PDF/UA hardening for tagged output (#407).** is wrapped in `/Artifact` so every piece of page content is tagged or an artifact.

## [2.6.0] — 2026-06-06

Font, accessibility, and image-filter additions. All additive; the public-API
gate confirms no breaking changes.

### Added
- **Font subsetting + CFF/OpenType embedding (#393).** Embedded TrueType fonts are now subsetted to the glyphs actually drawn (retain-GID `glyf`/`loca`, composite-glyph closure, subset tag) — e.g.
- **Embedded fonts in the high-level builder (#398).** `TextStyle.WithFont(...)` and `PdfDocumentBuilder.DefaultFont(...)` let the friendly facade render arbitrary Unicode (not just base-14); the same typeface across sizes/weights embeds as one subset.
- **Tagged-PDF authoring / PDF-UA (#275).** `PdfDocumentBuilder.Tagged()` emits a logical structure tree (StructTreeRoot + Document→H1-H4/P/Table), marked content (`BDC`/`EMC` + MCID, `/MCR` with `/Pg`, `/ParentTree`), and catalog `/MarkInfo`, `/ViewerPreferences /DisplayDocTitle`.
- **Image filters: JBIG2 + JPEG2000 (#325).** Pure-managed JBIG2 decoder (MQ arithmetic + generic region, template 0) wired into the stream decompressor with strict decode-or-passthrough fallback (no silently-wrong images).

### Notes
- Remaining tracked follow-ups: full PDF/UA conformance (artifacts, TR/TD, form-field tagging), CFF glyph subsetting, JBIG2 symbol/text regions, full JPEG2000 decode.

## [2.5.0] — 2026-06-06

Completes the **PromptResponse writer epic (#382)** — excise can now author
accessible, fillable, Unicode PDFs from structured content. All additive; the
public-API gate confirms no breaking changes.

### Added
- **Unicode text + embedded fonts (#378).** `PdfFont.FromFile(path, size)` / `FromTrueType(bytes|Stream, size)` embed a TrueType font as a Type0 / Identity-H composite font with a ToUnicode CMap, so arbitrary Unicode (CJK, Arabic, accented Latin, Greek, Cyrillic, …) both renders and stays extractable.
- **High-level text layout (#379).** `PdfGraphics.DrawText(text, font, brush, PdfRectangle, …)` word-wraps into a box and returns a `TextLayoutResult` (used height + overflow) for flowing across boxes/pages; `MeasureText(...)` returns wrapped size.
- **AcroForm field options (#380).** `/TU` tooltip (accessible name) on all field types; `/MaxLen` + comb for text fields; `AddDateField` (Acrobat `AFDate` format/keystroke actions); `SetTabOrder` (page `/Tabs`).
- **Document metadata (#381).** `PdfDocument.SetTitle/SetAuthor/SetSubject/ SetKeywords/SetCreator/SetProducer` (creates the `/Info` dict on demand) and a read/write `Language` property (catalog `/Lang`, required by PDF/UA).
- **`PdfDocumentBuilder`** gains `Title/Author/Subject/Keywords/Language`, `DateField`, and `tooltip`/`maxLength`/`comb` passthrough on fields (with `/TU` defaulting to the visible label for screen readers).

### Changed
- `PdfFont` text-encoding/measurement/metrics members are now `virtual` so embedded fonts can override them; standard-font behavior is unchanged.
- Dependencies: bumped `FluentAvaloniaUI` to the latest preview (#340; full de-preview is blocked on an upstream FluentAvalonia 3.x stable for Avalonia 12).

### Tests / CI
- Raised `Excise.Core` CI line coverage to ~93% and ratcheted the gate to 92.5% (#351); CI installs `fonts-dejavu-core` so the embedding tests run deterministically.

## [2.4.1] — 2026-06-06

Packaging, API-stability, and CI hardening on top of v2.4.0. No public-API
changes (enforced by the new gate) — a pure patch.

### Added
- **Public-API gate (#383).** `PublicApiApprovalTests` snapshots the full `Excise.Core` public surface against a committed baseline (`Excise.Core.Tests/PublicApi/Excise.Core.approved.txt`); any public-API change fails CI until intentionally re-approved (`APPROVE_PUBLIC_API=1`).
- **SourceLink + symbols.** The three publishable libraries (`Excise.Core`, `Excise.Rendering`, `Excise.Avalonia`) now ship portable `.snupkg` symbol packages with SourceLink and deterministic CI builds (shared `Packaging.props`), so consumers can step into the source while debugging.
- README "Versioning & API stability" section documenting the SemVer policy, the `Excise.Core.Authoring.*` stable writer surface, and local-feed (not nuget.org) distribution.

### Fixed
- **Release pipeline cold-cache restore (#387).** `release.yml` now sets `DOTNET_NUGET_SIGNATURE_VERIFICATION=false` (matching `ci.yml`) so a version-bump cache miss no longer fails the license-manifest step with NU3012 (revoked ReactiveUI/Splat signing cert).
- `generate-license-manifest.sh` no longer hard-fails on a cold NuGet cache and no longer suppresses restore output.

### CI / dev
- Headless GUI tests (`Excise.App.Tests`) now run only when GUI-relevant paths change (or on `main`), so library-only PRs aren't gated on the slow GUI suite.
- Quarantined the flaky `KeyboardShortcutTests.CtrlS_SavesFile` on headless CI (#363) — it intermittently deadlocked the Avalonia dispatcher and crashed the test host.

## [2.4.0] — 2026-06-05

Adds a friendly, high-level **PDF authoring** API so third-party .NET apps can
generate PDFs from structured content without touching coordinates — the
writer-side facade tracked by #383 (PromptResponse writer epic #382).

### Added
- **`Excise.Core.Authoring.PdfDocumentBuilder` — high-level writer facade (#383).** A fluent, flow-layout builder over the existing `PdfGraphics` / `AcroFormAuthoring` API.
- **Authoring value types.** `PageSize` (Letter/Legal/A4/A3/A5 + `Landscape()`/`Portrait()`), `PageMargins` (`All`/`Symmetric`/`Default`), immutable `TextStyle` record (family/size/bold/italic/color/alignment/ line-spacing/space-after with `With…` helpers), `FontFamily`, `LayoutContext`.
- README: a copy-paste "Authoring PDFs from scratch (high-level)" sample.

### Notes
- Targets the base-14 fonts and Latin text available today; Unicode / embedded TrueType-OpenType fonts (#378), richer text layout (#379), more AcroForm field options (#380), and document metadata setters (#381) extend the facade.
- Verified against external readers: generated forms pass `qpdf --check`, `pdfinfo` reports a live `AcroForm`, content auto-paginates, and `pdftotext` extracts all text. 17 new tests; full `Excise.Core` suite green (2744 passing).

## [2.3.1] — 2026-06-04

### Fixed
- **Thread-safe object resolution (#376).** A single `PdfDocument` resolved indirect objects through one shared lexer with a mutable stream position, so concurrent reads — e.g.

## [2.3.0] — 2026-06-04

Turns excise's engine into reusable libraries for the wider .NET/Avalonia ecosystem.

### Added
- **`Excise.Avalonia` — reusable Avalonia PDF viewer control (#365).** The `PdfViewerControl` (zoom/pan, navigation, text selection, search highlights, annotations, links, form-field overlays) is extracted from the `Excise.App` app into a standalone, dependency-light library (depends only on `Excise.Core` + `Excise.Rendering` + Avalonia + SkiaSharp).
- **Framework-neutral render API (#366).** `Excise.Rendering.SkiaRenderer` gains `RenderPage(page, options, CancellationToken)` (cancellable between content-stream operators, companion to #346) and `RenderPageToPng(page, Stream, …)` for non-Skia consumers.
- **NuGet-packable trio.** `Excise.Core`, `Excise.Rendering`, and `Excise.Avalonia` carry package metadata + per-package READMEs; `dotnet pack` produces three valid `.nupkg`s (attached to this release; not pushed to nuget.org).

### Changed
- `Excise.App` now consumes `Excise.Avalonia` rather than embedding the control; behavior is unchanged.

## [2.2.2] — 2026-06-03

### Fixed
- **Outline and page-preview (thumbnail) sidebars are now independently toggleable (#369).** The outline panel was nested inside the thumbnails sidebar, so "Show Outline" did nothing unless "Show Thumbnails" was also on, and hiding thumbnails hid the outline too.

### Added
- **Toolbar toggle buttons** for the outline (📑) and page previews (🗐), plus **keyboard shortcuts** Ctrl+Shift+O (outline) and Ctrl+Shift+T (thumbnails) — the toggles were previously buried as View-menu checkboxes only.

## [2.2.1] — 2026-06-03

Maintenance release: parser-robustness hardening, a rotated-page render fix,
CI test-flake fixes, and a documentation refresh. No new user-facing features;
closes the remaining open **bug/fix** issues on top of v2.2.0 (the v2.2.0
release shipped the redaction-security trio; this release adds the
parser-hardening / known-issues batch that landed afterward).

### Fixed
- **Rotated PDFs render unrotated** — `SkiaRenderer` now honours the page `/Rotate` entry (0/90/180/270), sizing the bitmap in visual dimensions, so rotated pages display the right way up.
- **Writer re-emitted cross-reference plumbing** — `/ObjStm` and `/XRef` streams are no longer copied into the rewritten body, so a Form XObject flattened out of a compressed object stream can't survive redaction.
- **Inline-image `EI` scan was unbounded** on malformed image data lacking a `/L` length, causing O(n²) blowup; the scan is now bounded.
- **Parser hardening against hostile input** — content-stream array recursion is depth-bounded and a `CancellationToken` is threaded through parsing so a malicious/degenerate document can't hang or stack-overflow.
- **Exception-swallowing audit** — best-effort `catch` blocks no longer swallow `OutOfMemoryException` (and other critical failures) during the ToUnicode-CMap parse and related paths.
- Added an end-to-end CID/Type0 (CJK) redaction regression test on a real Identity-H PDF, locking in the v2.1.0 `RawBytes` reconstruction fix.

### Security / robustness
- **Malformed-PDF fuzz / property tests** for the parsers (`ParserFuzzTests`): on hostile or malformed bytes the parser must parse them or fail with a *typed* `PdfParseException` — never a raw CLR crash.

### CI / tests
- Removed a redundant 15s `OperationStatus` wait in the AcroForm overlay test and raised over-tight GUI timeouts (3s → 15s) that masked CI slowness as a hang; raised the cold-CI first-render budget (15s → 60s) in the headless render baseline test, which renders in ~2s locally but can exceed 15s on a cold CI runner (JIT + xvfb + SkiaSharp native init).

### Docs
- Refreshed stale `CLAUDE.md` notes: the redaction-engine architecture now points at `Excise.Core` (not the removed `Excise.App/Services/Redaction/`), and the frozen "Current Status (v1.4.0)" block now points at `CHANGELOG.md` / GitHub Releases so the version no longer goes stale in-file.

## [2.2.0] — 2026-06-03

Redaction-security release: closes the remaining content-type and
coordinate gaps so redaction reliably removes — not merely covers — every
way content can land under the redaction area. Also restores a working CI
gate (it had been silently broken) and raises Excise.Core coverage.

### Added / Security
- **Inline-image redaction** (`BI…ID…EI`) — the parser now retains the embedded pixel bytes and the writer re-emits valid inline-image syntax, so an inline image overlapping the redaction area is removed, not just covered.
- **Form XObject redaction** — overlapping forms are flattened into the page (Matrix/BBox-correct, resources merged with collision renaming, nested forms recursed) and redacted; the now-orphaned form objects are pruned so the writer can't re-emit the removed content.

### Fixed
- **Rotation-aware redaction** — `PdfPage.ToContentStreamCoordinates` maps a visual-space rectangle into content space for `/Rotate` 0/90/180/270; the GUI no longer mis-targets redactions on rotated pages.
- **Outline / text-string decoding** — `PdfString` now decodes the PDFDocEncoding 0x80–0x9F / 0x18–0x1F / 0xA0 ranges (em/en dash, curly quotes, ligatures, €, …) instead of rendering C1 control characters as tofu boxes (e.g.

### CI / tests
- Restored the Build/Test/Coverage gate, which had been masked by a failing veraPDF-install step: best-effort veraPDF, NuGet signature-verification workaround (revoked ReactiveUI cert), refreshed the redaction-architecture check, and fixed the coverage-report path.
- Raised Excise.Core coverage and set the enforced gate to the level CI meets.

## [2.1.0] — 2026-06-01

Graduates the `v2.1.0-rc1..rc8` line to a final release. v2.1 builds out the
pure-.NET stack with encryption, forms, advanced transparency, full CJK, and a
much broader content-stream operator set, then this release caps it with a
performance pass, dependency hygiene, and a round of stability/security
hardening.

### Added
- PDF **encryption/decryption** — RC4 (V1/V2) and AES-128/256 (V4/V5).
- **AcroForm** read, edit, and authoring — fill, flatten, create fields.
- **Advanced transparency** — soft masks, transparency groups, full blend-mode set.
- **Type0 / CID (CJK)** fonts — Identity-H/V, ToUnicode CMap, vertical writing, CFF wiring.
- **Optional content groups** (OCGs) + **XMP** metadata extraction.
- **Embedded-file** extraction.
- Full content-stream **operator coverage** — text-state ops, color spaces, marked content, shading.
- veraPDF / corpus **conformance harness**.

### Changed / Performance
- GUI **Release startup profile** — ReadyToRun + TieredPGO + concurrent GC; **~36% faster cold start** (1.18 s → 0.75 s).
- ReadyToRun for `Excise.Cli`.
- Moved off preview packages and bumped to latest stable: **Avalonia 12.0.4, ReactiveUI 23.2.27, SkiaSharp 3.119.4, .NET 10.0.8**.
- Removed the IdlerGear integration; refreshed stale docs (versions/architecture) and archived obsolete plan docs.

### Fixed (stability & security hardening)
- Parser **recursion-depth guard** — deeply nested hostile PDFs throw instead of StackOverflow.
- Inline-image **`/L` length** used to avoid false-positive `EI` in binary data.
- **Redaction re-encodes kept CID/CJK text** with original codes instead of unrenderable Unicode.
- ToUnicode CMap parse no longer swallows fatal exceptions.
- Headless test harness wires ReactiveUI to the Avalonia dispatcher — fixes a cross-thread `CanExecute` crash.

### Tests
- +18 tests: parser recursion limits, inline-image `/L`, CID-redaction pipeline, and previously-untested operators (`sh`, marked content, `BX`/`EX`, `d0`/`d1`).

### Known limitations / deferred
- Inline-image redaction round-trip (#354), Form XObject redaction (#355, flatten-then-redact), and rotated-page redaction (#356) remain open.

## [2.0.0] — 2026-04-25

The headline of v2.0 is **a complete rewrite of the PDF stack**. v1.0 sat on
top of PdfPig + PDFsharp + PDFtoImage (PDFium) + Tesseract.NET; v2.0 ships a
pure-.NET stack of excise-owned libraries — Excise.Core (parser/writer),
Excise.Rendering (SkiaSharp renderer), and Excise.Ocr (system tesseract shell) —
with no external PDF dependencies remaining. Same redaction guarantee, same
GUI, fewer moving parts, and the renderer now handles real-world PDFs from
WeasyPrint, Word, XEP, and CJK toolchains without falling back to garbage.

### Added

#### Excise.Core — pure-.NET PDF parser, writer, and content-stream library
- M1: parser for objects, indirect references, xref, encrypted streams.
- M2: text extraction with letter-level positions, replacing PdfPig.
- M3: document writing — incremental save, full rewrite, object streams.
- M4: graphics API — `PdfGraphics` with path, text, image, and state ops.
- Content-stream parsing + serialization (`ContentStreamReader` / `ContentStreamWriter`) backing redaction.
- Glyph-level text segmentation: `LetterFinder`, `OperationReconstructor`, `GlyphRemover`, plus `PdfPageRedactionExtensions.RedactArea` / `RedactAreas` / `RedactText`.
- Image redaction: `ImageRedactor` tracks the CTM through `q`/`Q`/`cm` and removes Image XObject `Do` ops that overlap the redaction area.
- Hidden-text detection: `HiddenTextDetector` finds text occluded by later opaque obstructions (the classic "black box on top of text" bad-redaction pattern).
- Document authoring: `PdfDocument.CreateNew()`, `Pages.AddBlank(w, h)`, `page.GetGraphics()` — synthesize PDFs in-memory without the legacy stack.
- Page manipulation APIs: `Pages.Add`/`Insert`/`RemoveAt`, `page.Rotation`.
- Indirect /Length stream resolution via parser callback (XEP, LibreOffice, and other toolchains routinely use this).
- `PdfPage.GetFont` resolves indirect /Font references (WeasyPrint, Word, Office, and almost every browser-derived PDF).

- M5: full renderer covering text, paths, images, transparency, clipping paths, soft masks, ExtGState, color spaces, shading, and inline images.
- Embedded font support: OpenType container with a Unicode cmap derived from /Differences.
- Type0 / CIDFontType2 (Identity-H) — full CJK rendering pipeline.
- Browser-style flipped text matrix (`Tm = 1 0 0 -1 e f`) handled correctly in both the simple-font and Type0 paths — fixes upside-down rendering found in the IRS-1040 footer, every WeasyPrint-produced page, and all CJK.
- Layout-correct text advance for non-embedded fonts via the PDF's `/Widths` table (instead of the system fallback's `MeasureText`).
- Tc / Tw scaled by the text-matrix X-scale, per PDF spec 9.4.4 (fixes the "Word-derived government form mid-word gap" pattern).
- TJ array kerning routed through the text-matrix X-scale, not Y-scale — fixes 6%-per-glyph drift in non-uniform Tm headers (SCOTUS opinions).
- Td/TD offsets transformed through the text matrix per PDF spec 9.4.2.
- Wingdings / dingbat fallback: when an embedded CFF subset wraps cleanly but Skia can't extract any glyph outlines, fall back to a system symbol font (Noto Sans Symbols2) so the user sees a glyph instead of `⊠`.
- Visual regression test infrastructure with PNG baselines.
- Dropped `PDFtoImage` / `PDFium` native dependency.

- New project.
- Differential OCR auditor: render the page twice (once with overlays stripped, once without), OCR both, diff the word sets — surfaces text hidden inside rasters by overlay, the rasterized analogue of structural redaction.
- Replaces the previous Tesseract.NET nuget binding (which pinned to a leptonica version no longer shipping on modern Linux).

- `excise render <file> -o out.png [--page N] [--dpi N]`
- `excise redact <file> -o out.pdf --text "PHRASE"` — glyph-level removal.
- `excise audit <file> [--deep] [--json]` — structural and (with `--deep`) differential-OCR audit of hidden text.
- `excise ocr <file>` — OCR the page and emit TSV.

- New reusable `PdfViewerControl` (Avalonia UserControl) with overlay layers for selection, search highlights, redaction marquee, and hidden-text reveal.
- `MainWindow` rewritten on top of `PdfViewerControl`.
- Reveal Hidden Text — Tools → "Reveal Hidden Text" toggle.
- Open PDF from command-line argument on startup.

### Changed

- All seven GUI services migrated from PdfPig / PDFsharp / PDFtoImage to Excise.Core / Excise.Rendering: `PdfRenderService`, `PdfTextExtractionService`, `PdfSearchService`, `SignatureVerificationService`, `PdfDocumentService`, `BatesNumberingService`, `RedactionService`.
- `RedactionService` unified — `RedactArea` (mouse marquee) and `RedactText` (find-and-redact) now share a single Excise.Core pipeline; the previous parallel PdfSharp+PdfPig path is gone.
- The legacy `Excise.App.Redaction` library (and its `pdfer` CLI) deleted — glyph-level redaction lives in Excise.Core; the Excise.Cli `redact` command replaces `pdfer`.
- System-font fallback widened: strip the 6-letter PDF subset prefix, match by family prefix instead of exact name, and recognize Semibold / Medium as Bold.
- Build is clean — 0 warnings, 0 errors across all projects.

### Removed

- **PdfPig 0.1.11** — replaced by `Excise.Core.Text`.
- **PDFsharp 6.2.2** — replaced by `Excise.Core.Document` + `Excise.Core.Writing`.
- **PDFtoImage 4.0.2** + native PDFium — replaced by `Excise.Rendering` (Skia).
- **Tesseract.NET nuget** — replaced by `Excise.Ocr` (CLI shell).
- **Excise.App.Redaction** project + **`pdfer` CLI** — replaced by Excise.Core glyph-level redaction + `excise redact`.
- **Excise.App.Demo** + Validator tools — superseded by Excise.Cli + the new visual regression suite.

### Fixed

- Stream `/Length` as an indirect reference no longer rejected (XEP, LibreOffice).
- `\<EOL>` line continuations in literal strings (PDF spec 7.3.4.2) stripped correctly — fixes the `⊠` placeholders that appeared at the end of long underline runs in Word-derived government forms.
- Embedded-font /Widths loaded *before* the CFF→OpenType wrapper runs; previously every embedded font got hmtx widths from the previously-active font (or zero for the first font), producing visibly broken layout on multi-font pages — every page after the cover of any XEP-produced book.
- AGL reverse lookup synthesizes `uniXXXX` names for BMP codepoints not in the named-glyph table — required for CFF subsets keyed on uniXXXX names.
- Post-wrap outline probe: if a wrapped CFF resolves cmap entries but produces no glyph outlines, fall back to a system font instead of rendering empty space (catches a class of XEP-produced ZapfDingbats subsets where Skia's CFF interpreter can't extract charstrings).
- Y-flip applied conditionally on the sign of `Tm.d`, fixing upside-down text in browser-flipped Tm content (CJK, WeasyPrint, IRS-1040 footer).
- Effective font size computed from the text matrix Y-scale (handles the common `1 Tf` + scaled `Tm` idiom).
- Cursor advance honors text-matrix non-uniform scaling.
- `CodePagesEncodingProvider` registered for Windows-1252 / WinAnsi support.
- Search highlights refresh when the user changes pages manually.
- Birth-cert form layout: routes non-embedded fonts through the PDF's `/Widths` array for cursor advance instead of the substituted system typeface's metrics — fixes mid-word gaps in TJ-kerning-heavy PDFs.

- `PdfViewerControl_PageChanged_FiresEvent` deflaked.

### Verified rendering

### Migration

- `Excise.App.Redaction` (library) → `Excise.Core.Text.Segmentation` — use `page.RedactArea(rect)` / `page.RedactAreas(rects)` / `document.RedactText("phrase")` from `PdfPageRedactionExtensions` / `PdfDocumentRedactionExtensions`.
- `pdfer` CLI → `excise redact` — same options.
- PdfPig text extraction → `Excise.Core.Text` — `PdfDocument.GetText(page)` and `PdfDocument.GetLetters(page)`.
- PDFsharp `PdfDocument` → `Excise.Core.Document.PdfDocument` — note that `PdfDocument.Open(stream)` now takes ownership semantics via `Open(stream, ownsStream)`.
- PDFtoImage → `Excise.Rendering.SkiaRenderer.RenderPage(page, options)`.

### Known gaps deferred to v2.1+

- PDF encryption / password handling (#237) — v2.1.
- Partial glyph rasterization for redaction cuts that bisect a glyph (#278).
- PDF Annotations (#271), Interactive Forms (#272), Tagged PDF (#275), Advanced Transparency (#274), Multimedia (#273) — v2.2.
- Compass-image-style inline-image-with-Smask cases that still fall back to placeholder rendering (covered indirectly by #274).

### Test counts at release

- Excise.Core.Tests: 442 passing, 2 skipped
- Excise.Rendering.Tests: 175 passing
- Excise.Cli.Tests: 7 passing
- Excise.App.Tests: 221 passing, 2 skipped (require Tesseract installed)

## [1.0.0] — 2026-01-11

First major stable release. Cross-platform PDF editor with **true
glyph-level redaction** — content removed from the PDF structure, not just
visually covered. Built on PdfPig + PDFsharp + PDFtoImage + Tesseract.NET.

See the GitHub release for full v1.0.0 notes:
https://github.com/marctjones/excise/releases/tag/v1.0.0
