# Using the desktop app

Common workflows and keyboard shortcuts.

## Desktop redaction (mark-then-apply)

1. **Enable redaction mode** — **Redact** in the toolbar's Tools group, or press `R`
2. **Mark areas** — click and drag (red dashed outline = pending)
3. **Review pending marks** — sidebar shows preview text
4. **Apply** — **Apply Redactions…** in the strip under the toolbar, the Redaction menu, the
   sidebar or the status bar removes the content under every marked area (permanent removal)
   - It first opens the **Apply Redactions** dialog. It holds the matching
     choices (Whole words only, Hyphens match spaces, Match without spaces,
     Ignore accents, Also match word forms) and Keep attachments in the redacted copy. Each starts
     at the value you chose last time. **Choose Location…** goes on to the save picker; Cancel
     applies nothing.
5. **Verify** — the verification report lists what was removed and checked
6. **Save** — defaults to `filename_REDACTED.pdf`

Multiple areas across multiple pages can be marked and applied as a single batch.

The status bar says where the redactions are. **"N areas marked for redaction, not yet
removed"**, with a dashed box and an Apply Redactions button, means nothing has been
taken out of any file yet. A plain Save or Save As writes the marks out unapplied and
leaves them pending. **"Redacted copy: <file>; original <file> not changed"**, with a
solid box, means the redacted copy is on disk. Other edits show as "N unsaved
changes". A failed save keeps every edit, says why and what to do, and has a Details
button with the error.

By default nothing else on the page moves. The removed text's width is then still
recoverable from the file by a determined analyst with the font metrics. To close it,
choose Preferences ▸ Redaction ▸ Output Profile ▸ Maximum, or Covering Box Width ▸
Fixed-size marker; the rest of the line then moves.

## Find in document

`Ctrl+F` opens the search bar. It searches as you type; `Enter` then goes to the next match and
`Shift+Enter` to the previous one. **Options** at the end of the search box sets how the text is
matched, and its label says when anything differs from the defaults. A word that is hyphenated at
the end of a line ("Ander-" and "son" on the next line) is found as one word.

- **Case sensitive**, **Whole words**, **Regular expression**: as named.
- **Hyphens match spaces** (on by default): a hyphen and a space inside the term match each
  other, so "open source" also finds "open-source", "open–source", "open—source" and a
  word hyphenated across a line break, and "open-source" finds the same set.
- **Match without spaces** (off by default): "open source" also finds "opensource". Off because
  it can match across words ("pen nest" inside "pennest").
- **Ignore accents** (on by default): accents are ignored in the term and in the text, so
  "cafe" finds "café" and "CAFÉ", "resume" finds "résumé", and "café" finds "cafe".
  Only the accents of Latin, Greek and Cyrillic letters (the Unicode combining
  diacritical marks, stored either as part of the letter or as a separate mark) are
  ignored: "ά" finds "α", "ё" finds "е" and "й" finds "и". Marks that are part of a
  letter in Indic scripts, Thai, Japanese and Korean always match exactly, and letters
  such as "ø", "ł", "đ" and "æ" are their own letters. Hebrew points and Arabic vowel
  marks are ignored whatever this option says, as before.
- **Also match word forms** (off by default): a one-word term also finds its other English forms, as
  whole words in any case: "goose" finds "geese", "burn" finds "burnt", "burns" and
  "burning", "went" finds "go" and "gone". Irregular forms come from a table written for
  excise; regular ones (-s, -es, -ed, -ing, -er, -est) from suffix rules, which can
  over-match ("numb" also finds "number", "man" finds the surname "Manning", "best"
  finds "Wells" through "well"), which is why it is off. The term itself still
  matches under Case sensitive and Whole words as before. A term with a space, a hyphen
  or punctuation in it is unaffected. English only.

The last four do not apply to a regular expression. Text redaction uses the same rules with the same
defaults (the Apply Redactions dialog's Hyphens match spaces / Match
without spaces / Ignore accents / Also match word forms), so redacting a term removes every
spelling search finds for it.

With **Case sensitive** off, search and text redaction compare under Unicode full case
folding (Unicode 16.0): "strasse" finds "Straße", "STRASSE" and "STRAẞE", and "Straße"
finds "strasse". A match that covers part of a letter that folds to two ("ss" inside
"ß") takes the whole letter. There are no language-specific rules: the Turkish dotless
"ı" is its own letter and does not match "i" or "I". With **Case sensitive** on, every
character matches only itself. A regular expression keeps the regular-expression engine's own
case-insensitive rule, which does not fold "ß" to "ss".

A letter drawn several times on top of itself to look bold (copies a fraction of a point
apart) reads once in search, page text and copied text, so "test" finds a "Test" stamped
three times per letter; text redaction removes every copy.

## The toolbar

The toolbar groups the document actions (Open, Save, Print, Flatten Form), then the Tools
group (Select Text, Type, Highlight, Note, Redact), then rotation; Find, Undo, Redo
and Zoom sit at the right. One tool is active at a time: its button is filled and outlined,
keeps its label, and screen readers announce it as selected. A tool with settings of its own
(Type, Redact, Form) shows them in a strip under the toolbar while it is active; switching
tools never applies or discards pending edits. Undo and Redo name the operation they would
undo or redo in their tooltip and accessible name.

Two more toolbars are off until you turn them on from **View → Toolbars**: **Annotation**
(every annotation tool) and **Forms** (Form Authoring and Auto-detect Fields). Excise
remembers which ones you showed. Every tool is also in the **Annotate** menu: common tools
first, the stamps, check marks and today's date in **Stamp** (rarer ones in **More Stamps**), and Squiggly, Polygon and
PolyLine in **More Tools**.

The toolbar never scrolls or wraps. As the window narrows it drops labels, then shrinks the
icons, then moves the lowest-priority commands into a **More** menu at the right; More
appears only when something no longer fits.

## Pages

The page commands in the **Document** menu, the page's right-click menu and the
thumbnails' right-click menu act on the selected thumbnails, or on the current page when
none are selected; the menu item says which ("Remove Page 3", "Remove 4 Pages").

- **Select pages** in Thumbnails: click a thumbnail to go to it, `Ctrl+click` (`⌘`-click on
  macOS) to add or remove one, `Shift+click` to select a run. Right-clicking an unselected
  thumbnail selects just that page. Click a thumbnail or press `Escape` to clear the selection.
- **Extract Pages…**, **Move Pages Earlier / Later**, **Move Pages To…**, **Rotate Left / Right / 180°** and
  **Remove Pages** (`Delete` in Thumbnails) each work on that selection. After Extract Pages, **Open**
  on the message opens the new file.
- **Insert Pages…** asks for PDFs or pictures, then which pages to bring in from a single PDF
  (all of them, or a list such as `1-3, 7`, inserted in the order typed) and where they go:
  before or after the current page, or at the end. Each picture becomes one page.
- **Drop files on Thumbnails** to insert all their pages where the line shows.
- **Drag thumbnails out** of the strip to copy those pages as a PDF: to a folder, another app, or the
  Thumbnails of another Excise window. Drag them within the strip to move
  them to the line; hold near the top or bottom edge to scroll, and press `Escape` to cancel.
- **Move Pages To…** moves pages further than is easy to drag: to the start, the end, or before or
  after the page whose number you type.
- After pages are moved or added, a message says where they went, with an **Undo** button.
- **Insert Blank Page** adds an empty page before or after the current one, in its size.
- **Crop Pages**: drag a box around the part to keep, then choose which pages to crop.
  Cropping only hides the margins. They stay in the file, and anyone can bring them back; use
  Redact to remove something.

## Document properties

**File → Document Properties…** shows the title, author, subject and keywords, which you can
edit, and the creating application, PDF producer, dates, PDF version, page count, page size,
file size and security. An edit is one undo step; save to keep it.

## Typewriter text on flat PDFs

1. Click **Type** in the toolbar's Tools group. Its text style (size, alignment, colour) is in the strip under the toolbar.
2. Click or drag on the page to place a text box.
3. Type, move, resize, or delete the pending box before saving.
4. Save to flatten the text into the PDF page content. The first save of a file you opened asks whether to replace it or save a copy.

If text does not fit its box, saving is refused and the pending text is retained.
Enlarge the box with its resize grip or reduce the font size, then save again.
Undo/Redo reverses pending edits; saving commits the text and clears edit history.

## Combine files, or make a PDF from pictures

Choose **Document → Combine Files into PDF…** and select PDFs, pictures (JPEG, PNG, TIFF, BMP,
GIF, WebP) and DjVu files. One picture or DjVu file is enough to make a PDF. A list shows them in
the order they will be combined: select one and use **Move Up** / **Move Down** (`Alt+↑` /
`Alt+↓`), **Remove** it, **Add Files…**, or add the open document by name (its saved file;
unsaved changes are not included). **Combine…** then asks for the output file, and **Open** on the message opens it.
If a source needs a user password, enter it in the password dialog naming that file.
Cancelling the prompt or entering an incorrect password leaves the existing output and
your open document's edits intact. Encrypted sources must have compatible protection
settings; the combined PDF keeps the first source's user password.

## Passwords and permissions

**Document → Security…** writes a protected copy; the open document is not changed.
When the dialog closes, **Open** on the message opens the copy.

- **Passwords.** The *password to open the copy* (the PDF user password) is needed to open it;
  the *password to change permissions* (the owner password) opens it too, and unlocks its permissions. A document
  that already has an open password asks for it first.
- **Permissions.** The check boxes (print, high-quality print, copy, change, comment, fill in forms,
  rearrange pages) start at what the open document allows. Apply keeps exactly those until you
  change a box. Most PDF readers enforce these limits for anyone who opens the copy without the
  password to change permissions. If you set permissions or a new password for a copy that restricts
  something, it needs a password to change permissions, different from the one to open it. Otherwise
  anyone who can open the copy could lift the restrictions.
- **Remove Protection** saves an unprotected copy and needs the open password. On a document that
  opens without a password, the button is **Remove Restrictions…** instead.

**Restrictions are not enforced by default.** Print, copy, export, comments, form filling and
page changes work on a document whose author restricted them, and printing is at full quality.
When the open document restricts something, the status bar says so, for example **Not enforced:
printing, copying**. Its tooltip lists every restriction; clicking it opens Document Security.
Nothing asks for confirmation. Saving keeps the file's own restrictions and encryption, and a
document that needs a password to open still asks for it.

To have excise refuse what a document restricts, turn on **Preferences → General → Enforce document
restrictions**. **Document → Enforce Document Restrictions** turns it on or off for the current
session only. While it is on, the status bar shows **Restricted: …** and refused actions explain why.

**Document → Remove Restrictions…** saves a copy that allows everything. It lists what will no
longer apply and asks you to confirm. The copy has no password and no encryption, so anyone with
the file can open it, even if the open document needed a password. It asks for no password: the
document is already open.

## Form fill (existing AcroForm)

1. Open a PDF with form fields. Each field becomes an inline editor on the page: text fields use text boxes, choice/radio fields use selectors, and checkboxes use checkboxes.
2. Edit a value. Single-line text commits on Enter or focus loss; multiline text commits on Ctrl+Enter or focus loss; Escape restores the last committed value.
3. Use **Save** or **Save As** to preserve interactive form fields and values.
4. Use **Flatten Form** to create a copy where form values are baked into static page content and widget annotations are removed.

## Comments and form data as separate files (FDF and XFDF)

FDF and XFDF files hold what was added to a PDF, without the PDF: comments, or the answers in a
form. Acrobat and other PDF programs exchange them.

- `File → Export → Comments...` and `File → Export → Form Data...` write one. The ending you
  choose, `.fdf` or `.xfdf`, decides the format. If areas are marked for redaction, Excise asks
  first, as for every new file, and can leave out what they cover. Attached files, pictures of
  signatures and password fields are left out, and Excise says so.
- `File → Import Comments or Form Data...` adds what such a file holds to the open PDF. It is one
  undo step, and only Save changes the PDF. Excise lists what it could not use, such as fields the
  PDF doesn't have, and asks first when the comments were made on a different PDF.

Opening such a file opens its PDF and imports into it. Excise takes the PDF the file names when it
is in the same folder, or one that is already open, and otherwise asks you for it.

On Android the same three commands are under `More → Comments and Form Data`.

Excise never runs a script in such a file, opens an address in it or sends anything.

## Form authoring (create new fields)

1. Choose **Edit → Form Authoring Mode**, or turn on **View → Toolbars → Forms** and click **Form Authoring** (or call `doc.AddTextField(...)` etc. from code).
2. Pick a field type from the combo (Text / Checkbox / Choice / Signature).
3. Drag a rect on the page — the new field appears immediately and is editable.
4. **Auto-detect Fields** (Tools menu or the Forms toolbar) scans the current document for likely field positions — long horizontal strokes (text-field underlines) and small square outlines (checkboxes) — and creates them in one click.

## Authoring PDFs from scratch (high-level)

`Excise.Authoring.PdfDocumentBuilder` is a friendly, flow-layout writer that
handles word-wrap, pagination, and field placement so you never touch raw
coordinates. It sits on top of the low-level `PdfGraphics` / `AcroFormAuthoring`
API (drop down to those any time via `.Custom(...)` or `.Build()`).

```csharp
using Excise.Authoring;

byte[] pdf = PdfDocumentBuilder.Create()           // US Letter, 1-inch margins
    .Heading("Membership Application")
    .Paragraph("Please complete all required fields.")
    .HorizontalRule()
    .KeyValue("Date", "2026-06-05")
    .TextField("Full name", "fullName", required: true)
    .CheckBox("I agree to the terms", "agree")
    .Dropdown("Tier", new[] { "Basic", "Standard", "Premium" }, "tier", "Standard")
    .TextField("Comments", "comments", multiline: true, lines: 4)
    .Table(new[]
    {
        new[] { "Item", "Qty", "Price" },
        new[] { "Widget", "3", "$9.00" },
    }, columnWeights: new[] { 2.0, 1.0, 1.0 }, headerRow: true)
    .SaveToBytes();                                 // or .Save("form.pdf")
```

The result is a real, fillable AcroForm PDF: text is extractable, content
flows onto new pages automatically, and the form fields are live in any viewer.
Styling is via the immutable `TextStyle` record (family/size/bold/italic/color/
alignment); page size/margins via `PageSize` and `PageMargins`. See issue #383.

## Reveal Hidden Text

`Tools → Audit → Reveal Hidden Text` finds text that's been visually hidden by overlays:

- **Yellow boxes** — structural detections from `Excise.HiddenContent.HiddenTextDetector` (text covered by later filled rectangles, the classic bad-redaction pattern)

Text inside images (a scanned page, a screenshot) is not checked: excise has no OCR (#2413).

Useful for auditing third-party redactions before relying on them.

## Show Extended Layer Content

PDF viewers disagree on one malformed construct: a form XObject that leaves a layer
(optional content) open, or closes one it did not open. By default excise follows
the PDF standard (ISO 32000-2 §14.6), as Poppler and PDFium do. MuPDF and Ghostscript
read the same file differently and can show text that excise hides.

`Tools → Audit → Show Extended Layer Content` also shows anything those viewers show. Text
that every reading hides stays hidden: this does not switch on every layer.

**While you mark or review redactions the view is always extended**, whatever the
menu item says: in Redaction Mode, and whenever a redaction mark is pending (Redact
Selection marks without entering the mode). So you see any text a recipient's viewer
might show. Search and redaction already treat that text as visible. Thumbnails,
exported images and printing keep the standard reading.

## Screen readers

The page is exposed to screen readers (Narrator and NVDA on Windows, VoiceOver on macOS,
Orca on Linux) as a document. Its text is one item per line, in reading order, so the
screen reader's next and previous item keys step through it. In a tagged PDF, headings,
lists and tables stand where their text is: a heading has its level, list items and table
rows say their position ("2 of 5"). Each link on the page follows the text and is named for
what it says, with its target as help text; activating it does what clicking it does. Each
comment is read as "Comment by author: text", unless comments are hidden. Selected text is
announced as you select it.

## Keyboard shortcuts

Press **Ctrl+/** (**⌘/** on macOS) to view all in-app; **F1** opens the documentation. On
macOS every `Ctrl` below is `⌘`, except where the macOS column says otherwise.

| Category | Action | Windows and Linux | macOS |
|---|---|---|---|
| File | Open / Save / Save As / Close | `Ctrl+O` / `Ctrl+S` / `Ctrl+Shift+S` / `Ctrl+W` | |
| File | Exit (Windows) / Quit (Linux, macOS) | `Ctrl+Q` (`Alt+F4` also works on Windows) | `⌘Q` |
| Edit | Copy / Select All | `Ctrl+C` / `Ctrl+A` | |
| Edit | Find / Find Next / Find Previous | `Ctrl+F` / `F3` / `Shift+F3` | `⌘F` / `⌘G` / `⇧⌘G` |
| Edit | Use Selection for Find | `Ctrl+E` | `⌘E` |
| View | Zoom In / Zoom Out | `Ctrl+Plus` / `Ctrl+Minus` | |
| View | Fit Page / Actual Size / Fit Width | `Ctrl+0` / `Ctrl+1` / `Ctrl+2` | `⌘9` / `⌘0` / `⌘1` |
| Navigation | Next/Previous/First/Last Page | `Page Down/Up`, `Space` / `Shift+Space`, `Home`, `End` | |
| Navigation | Go to Page / Go Back / Go Forward | `Ctrl+G` / `Alt+Left` / `Alt+Right` | `⌥⌘G` / `⌘[` / `⌘]` |
| Redaction | Mark the drawn area (in Redaction Mode) | `Enter` | |
| Pages | Rotate Left / Right | `Ctrl+L` / `Ctrl+R` | |
| Pages | Remove selected pages / Clear page selection (in Thumbnails) | `Delete` / `Escape` | |
| Tabs | Next / Previous document tab | `Ctrl+Tab` / `Ctrl+Shift+Tab` (or `Ctrl+PgDn` / `Ctrl+PgUp`) | `⌃Tab` / `⌃⇧Tab`, also Window ▸ Show Next/Previous Tab |
| Help | Documentation / Keyboard Shortcuts | `F1` / `Ctrl+/` (or `Ctrl+?`) | `F1` / `⌘/` |
