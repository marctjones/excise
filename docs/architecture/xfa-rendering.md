# XFA forms (#1547)

A dynamic XFA form (the XML Forms Architecture, deprecated in PDF 2.0) keeps its
real form in `/AcroForm /XFA`. Its PDF pages hold only a "Please wait..."
placeholder that an XFA engine is expected to replace. This document describes
how excise replaces that placeholder with the form's initial layout, how filled
values reach the XFA `datasets` packet, and the rules that keep both from
becoming a redaction leak.

Status, evidence and gaps belong to the issue tracker (#1547, and the follow-ups
named below), not to this page.

## Decisions (defaults Marc can veto)

1. **Synthesise ordinary PDF pages; do not add a renderer.** The layout engine
   produces page content streams (base-14 fonts, paths, text) that the existing
   Excise.Rendering renderer, text extractor, search and redaction consume
   unchanged. There is no second renderer and no second content-stream state
   machine ("One walk, many sinks", CLAUDE.md).
2. **Replace the placeholder pages in the live document, in memory, at open.**
   The app shares one `PdfDocument` between viewing and saving (#917), and
   thumbnails, search, the text index, printing and redaction all read it.
   A separate "view document" would fork every one of those paths. The layout
   runs in `PdfDocumentService.LoadDocument`, before the view model activates
   the document, so nothing else ever sees the placeholder. The document is not
   marked modified.
3. **Keep `/XFA` and `/NeedsRendering` on save.** Acrobat is expected to regenerate the form
   from the XFA on a saved file (unverified since #2028; an Acrobat hand-check is on #2028);
   every other viewer shows excise's rendition instead of "Please wait". Firefox (pdf.js) used
   the XFA until #2028: it does not once the file carries the generated AcroForm fields of
   decision 11, and shows excise's rendition instead (#2036).
4. **Generated pages carry a marker.** Each generated page has
   `/PieceInfo << /Excise << /LastModified (date) /Private << /XfaLayout true >> >> >>`
   (ISO 32000-1 §14.5, the standard place for application-private page data).
   When a document is opened and any page carries the marker, excise does not
   lay the form out again. The pages are already a rendition, possibly with the
   user's annotations, redactions or added pages, and a second layout would
   replace them. A tool that rewrites all the pages, Acrobat included, drops
   the marker, so its output is laid out afresh.
   Reduce File Size removes other applications' `/PieceInfo` entries and keeps this one,
   holding only the keys excise writes (#2038).
5. **Any redaction of a document with an XFA form removes `/XFA` and
   `/NeedsRendering` whole.** For a form excise laid out, the generated pages
   ARE the form, so the XFA packet is a positionless copy of everything on
   them. For a static XFA form (#1574 — the IRS W-4/W-9/1040 shape), the
   `datasets` packet repeats each field value and Acrobat merges it back onto
   the page when the file opens. Area redaction never scrubbed XFA (it has no
   term), and a term-strip cannot see every way a value reaches the page.
   Without this rule, a redacted-and-saved file would be re-rendered from the
   untouched datasets by Acrobat, pdf.js, or excise itself. A static form
   keeps its AcroForm fields, which every non-XFA viewer already uses; what is
   lost is the XFA behaviour in Acrobat. This deliberately overrides the XFA
   carrier's "RemoveWhole is not defined" refusal, which still applies to a
   direct `PdfDocumentSanitizer.ScrubTerms` call. The removal is reported as an
   `/XFA` carrier row (`XfaFormRedaction.Remove`) and, for area
   redaction, on the redacted-copy report.
   A static form's filled value also sits in its widgets' `/V`, `/AP`, `/AS` and `/Opt`, and
   under decision 11 a dynamic form's will too. Removing `/XFA` does not touch those; the
   `form-fields` carrier does, for the widgets a redaction reaches. Generated widgets of a
   dynamic form add hidden and duplicate (`match="global"`) copies that an area redaction does
   not reach; decision 17 flattens them before the redaction. The `form` packet
   (decision 14) is removed with `/XFA`.
6. **FormCalc runs: `initialize`, `calculate` (#1570) and the scripts of a field a person fills (#2690).**
   JavaScript is decision 16. The interpreter is a tree-walker over our own AST under `Excise.Xfa/FormCalc/`
   (no reflection, no dynamic code, no `Get`/`Post`/`Put` and no host functions: absent, not
   stubbed). A script reaches the form only through `IFcHost`/`IFcObject`, and can write three
   things: a field's value, in `initialize` and `calculate` a field's or label's text color
   (`font.fill.color.value` or `fontColor`, #2633), and any object's `presence` (kept per instance in
   `XfaFormNode.Scripted`, never in the template element that repeated instances
   share). `XfaScriptProperty` has one row for each property either language can change: its names, the parts that have
   it, its valid values, and whether a new layout and the file keep it. Steps, call depth, string length, list size, `Eval` nesting and wall time are
   bounded; a nested `Eval` spends its parent's remaining budget. Each script is a
   transaction: a failure undoes its writes, is reported in `XfaLayoutResult.ScriptFailures`,
   and the rest carry on. `initialize` runs first; then `calculate` repeats until the values
   settle, capped at ten passes. Both may ask `xfa.layout.pageCount()` (#2633) and nothing else about the
   layout. They run before it, so they get the count the pages had; when the form then takes another number,
   it is calculated and laid out again, three times at most. XFA 3.3 p407 (Rule 3) orders a merge's calculations before its
   initialize events, repeating calculations whose inputs change; no fixture pins the difference.
   Scripts run in the layout pipeline and nowhere else: `ApplyXfaLayout` at open (the GUI and
   `fill-form`) and `PdfXfaLayout.Relayout` after a dynamic fill (#2029). Redaction, save,
   print-copy creation and every other command never execute one (`FormCalcContainmentTests`
   reads the sources and fails on a new caller). `XfaLayoutOptions.RunFormCalc` turns it off; in the app,
   Preferences > Forms sets it (`WindowSettings.RunFormCalc`, `PdfDocumentService.XfaLayoutOptionsForOpen`).
   **After a fill (#2690, `XfaEventScripts`)**, the filled field's own `change`, `click` (check boxes and radio
   buttons) and `exit` scripts run once each, then those of the exclusion group around it, on the form as it
   is after the entry. What they write is an answer: values go into the datasets as a fill writes them, and
   shown or hidden objects into `XfaFillSession.Presence`, applied before `calculate` on every layout and
   saved in the first page's `/PieceInfo` record. So these scripts are held to more than a calculation: a root
   or property excise does not provide (`$host`, `access`...) ends the script instead of reading as
   blank, and a value with nowhere to be stored undoes it. The person's entry is kept whatever happens. A value
   a script sets sets off no further event, so nothing loops. The field's `validate` script test runs last, its
   writes are undone, and a "no" is a warning. Undo restores a snapshot of the data and presence
   (`XfaFillSession.LastChange`); it runs no event script. A failure is reported after the fill, as is a formula
   that starts to fail (#2689, `XfaFillSession.CalculationProblems`).
   Buttons are decision 16. Not run: `mouseDown`, `enter`, `docReady` and every other event, a
   script marked `runAt="server"`, and an event that listens to another object (`ref`).
7. **A laid-out dynamic form is fillable through `PdfField.SetValue` (#2029, slice S2).** Its
   values are drawn by AcroForm widgets the layout generates (decision 11, #2028). A generated
   field is read-only (`/Ff` bit 1) exactly when the field map says it is not editable
   (`XfaFieldInfo.ReadOnlyReasons`: an XML signature, `access` not open, a button, barcode,
   signature or image field, a `calculate` with `override` error or ignore, page-area content,
   no binding, or a bind picture the picture engine cannot apply, decision 19). `SetValue` on an editable
   generated field runs `XfaDynamicFill`: write the data node (created along the normal or
   `dataRef` path, p199; for `Name[3]` with none there, the ones before it are created empty, #2631), remerge and run FormCalc, lay out again and update the pages in place
   (`PdfXfaLayout.Relayout`, decision 13). A refusal leaves the document unchanged. A form
   saved by excise and reopened is fillable again (decision 18, #2031). The GUI form overlay (slice S3, #2030)
   offers the generated fields of a form laid out in this session that have a shown widget
   (`XfaDynamicFill.OffersInput`), through `FormFieldInputFactory` like any field: no XFA input
   type. Read-only ones are disabled with their reasons, in plain words, in the tooltip
   (`XfaFieldInfo.ShownReadOnlyReasons`, #2641). The notice says that the form cannot be completed
   when a script that would run on opening adds instances (`XfaReport.ScriptsAddSections`) or when
   nine in ten of the fields a person would fill are read-only (#2640). A
   commit (blur, or Enter in a one-line field) calls `SetValue`; every generated field is then
   replaced, so the view-model never sets the committed field again, undo and redo find the
   field again by its SOM path, both overlays rebuild on a changed field dictionary
   (`FormFieldSetSignature`) and give the focus back to the field it was on. The form's
   declarative tests (`nullTest`, default `disabled`; `formatTest`, default `warning`, only with a
   `validate` picture; the datatype test of an `integer`, `float` or `decimal` value; p381-386,
   p880-881) are hints and a warning after the commit (`XfaValidation`), never a refusal: p383
   recommends letting the user move on, and excise does not block a save. Its script test runs after the fill (decisions 6 and 16).
   After Save the open document is the saved copy, made fillable again on reload. Static XFA forms are
   fillable: their AcroForm fields are edited as usual and `PdfField.SetValue` writes the same
   value into the datasets (`XfaStaticDataSync`, #2013). Converting to AcroForm (#1569) is closed. A
   flattened static copy (layout applied, `/XFA` removed) comes from
   `ApplyXfaLayout` + `RemoveXfaForm` through the library API.
8. **Values are drawn through the field's picture clauses (#2033).** The Data and Form DOMs hold
   canonical values (XFA 3.3 p152); a `format` picture changes only what is displayed (p164
   Rule 3); without one, a date or time is shown in the locale's `med` pattern and a decimal or
   float with the locale's radix (p165 Rule 4); a value that does not fit the picture falls back
   to the locale default, then to the canonical text (p156). One engine (`XfaPicture`, date, time,
   num and text clauses, `|` alternatives, `null{}`/`zero{}`, predefined `category.sub{}` clauses
   from the form's `localeSet` over an en_US root, never the machine culture) serves the format
   path here and the bind path of decision 19. What it cannot apply (`E` exponents, `w` week
   numbers, an undefined non-English locale) is drawn canonical. The app's form overlay shows the same text (`PdfField.XfaDisplayText`) until the input
   has the focus, then the canonical value, which a fill takes back. A formatted rendition does not
   weaken term redaction: a term found in the drawn text redacts the generated field, and the
   redaction removes the whole `/XFA` packet with every stored form of the value (decisions 5
   and 17); `XfaPictureOracleTests` pins it for a value stored three ways ("$4,321.50" drawn,
   "4,321.50" in the data, "4321.50" in `/V`).
   pdf.js (5.4.530) applies no picture clause: Ohio's totals are `0` there and `$0.00` here,
   IMM's postal code `123456789` there and `12345-6789` here. Formatting is pinned to the
   spec's worked examples (`XfaPictureTests`), not to pdf.js.
   A value a script WRITES is derived data of the same kind: a term redaction cannot see
   `Concat(A, B)` as the two strings that made it. Rule 5 covers it (redaction removes the
   whole `/XFA` packet, script text included, and the page text is ordinary page content), and
   `XfaFormCalcRedactionTests` pins both a secret written literally by a script and one that
   only a calculation produces. `XfaLayoutResult.FieldsWrittenByScripts` names the fields.
9. **Password fields never show their value.** A `passwordEdit` draws its
   `passwordChar` once per character.
10. **Fields look the way pdf.js shows them on screen (#1825).** The field tint
    (rgba(0, 54, 255, 0.13) on text-like edits and choice lists, not on
    `readOnly`/`protected`/`nonInteractive` edits), the 1.5pt red outline of a
    field with `validate nullTest="error"`, and a closed drop-down's arrow are
    pdf.js viewer chrome, not template content: pdf.js drops the tint and the
    arrow when printing. They stay in the page content when the value moves into a
    generated widget (decision 11), and a
    saved or printed rendition carries them. A `checkButton` inside an `exclGroup` with no `shape` is a circle, as
    pdf.js renders it (a radio button); an explicit `shape` is honoured.
11. **AcroForm widgets and the datasets are kept consistent (ISO 32000-2 Annex K.2).** A
    writer that creates or modifies a PDF with `/XFA` provides an AcroForm field for each XFA
    field, named by its XFA-SOM path (XFA 3.3 p72-74), with `/V` consistent with the XFA value
    and no `/A` or `/AA` on widgets whose actions the XFA specifies. A datasets-only design does not
    conform. Static forms: done (`XfaStaticDataSync`, called from `PdfField.SetValue`, the
    setter behind `fill-form`, Save and the GUI overlay). Dynamic forms (#2028):
    `ApplyXfaLayout` generates one field per field-map entry (`XfaWidgetWriter`): `/FT` by ui
    kind (text, numeric, date, password and barcode `Tx`; `choiceList` `Ch` with `/Opt [save
    display]`; `checkButton` a checkbox and a named `exclGroup` a radio field whose kids are the
    members, appearance states named by the on values; `signature` an unsigned `Sig`; `button`
    and `imageEdit` push buttons), `/V` the form value (none for a password, ISO 32000-2 Table
    231), `/MaxLen`, `Comb` and `Multiline` from the template, `/DA /Helv 0 Tf 0 g`, never
    `/NeedAppearances`. The value the layout drew moves from the page into the widget's `/AP`,
    a form XObject whose `/BBox` equals `/Rect`, so it draws exactly where the page did. A field
    not drawn gets one hidden zero-size widget on the first page, so the #2012 cut keeps it.
    Each page's `/PieceInfo /Excise /Private` records its generated widgets (`/XfaWidgets`), the
    page ordinal, the layout-engine version and the datasets hash. The datasets stay the stored
    value; a fill (#2029) writes the datasets and regenerates the widgets. Widget `/Rect` serves
    non-XFA viewers only: an XFA processor places a field by the template (p74).
    **Names (#2035).** The full name is the field's SOM expression in the normal syntax: each
    named object `name[i]`, indexed among the same-named objects its SOM parent sees (p73-74);
    transparent objects are not written, namely nameless subforms and exclusion groups, areas even
    when named (p95) and `scope="none"` subforms (p849), so their children count as the parent's
    (p95). An object the normal syntax cannot reach (a nameless field, a name containing a dot,
    which XML allows, p75) is written by class, `#field[n]`, `n` counting every true sibling of
    that class, named or not (p96 note, p119-120), with its transparent ancestors up to the nearest
    written one by class too. No leading `form.`. Each segment is one partial name of a
    hierarchical field, so no partial name holds a dot (ISO 32000-2 §12.7.4.2); p73 would allow a
    dotted global name for an XFA pointer field, so dot-free partial names are a project rule. The
    static write-back resolves another producer's names leniently: a `#class[n]` index read both
    among all siblings (p96) and among the nameless ones (excise's count before #2035; Designer's
    count is unverified, no corpus file has a `#` segment) is accepted when both readings agree or
    only one resolves, and refused when they name different objects.
12. **A filled save strips `/Perms /DocMDP` and `/Perms /UR3` with their signatures, and
    reports it.** A full rewrite re-serialises the XFA stream, which can void a PDF signature over
    it (XFA 3.3 p557-558), and excise has no incremental writer. Keeping a certification valid
    needs an incremental fill-in save, which is a separate issue and is never used in a session
    that contains a redaction. Built (#2024) for the static fill path: once a field of a static
    XFA form is set (`XfaStaticDataSync`, whether or not its datasets value could be written),
    every save runs `CertificationStripper` (a pre-save action). It
    removes the catalog's `/Perms /DocMDP` and `/Perms /UR3` (and `/Perms` when nothing else is
    in it), the signature dictionaries they name, `/Legal` when a DocMDP signature went
    (ISO 32000-2 §12.8.7), and AppendOnly from `/SigFlags` when no signed field remains. The
    certification field is kept unsigned (its `/V` and widget `/AP` removed, `/Lock` kept, Table
    235), because K.2 asks for a field per XFA field; it is removed only when another field has
    the same full name. Approval signatures that `/Perms` does not name are untouched, and the
    GUI still asks before a save that would invalidate a signed `/Sig` field (#1415, which walks the
    whole field tree since #2025). Each removal is reported: `fill-form` warnings on stderr, a
    GUI warning toast after Save, Save As and Save Flattened Copy, and the Reduce File Size
    summary. A static form opened and saved without a fill keeps `/Perms` as before.
13. **User annotations survive a re-layout by page index.** A re-layout replaces the
    generated content and widgets of each page and carries every other `/Annots` entry on the
    same page index when the page count is unchanged. If the page count would change while user
    annotations exist, or the user added, deleted or reordered pages since the layout, the fill
    is refused with a reason. The XFA specification is silent here; this is a project rule.
    Built (#2029): each page dictionary is kept (outlines, links and `/Dest` into it stay
    valid); its `/Contents`, `/Resources`, page boxes and generated widgets are replaced; pages
    the new layout no longer needs are removed from the end and new ones appended. A page whose
    `/PieceInfo` ordinal no longer equals its index, or a nonzero `/Rotate`, refuses the fill.
14. **The `form` packet is reset when excise writes the datasets.** XFA 3.3 defines no syntax
    for the saved Form DOM (p81-82); Adobe products re-merge template and data on open and then
    apply the saved Form DOM content (p1263), so a stale non-empty `form` packet could override
    the new data. A non-empty `form` packet is replaced by an empty element and reported; an
    empty one is left byte-identical (`XfaStaticDataSync`, for static and dynamic fills). Acrobat-side state it held
    (calculation overrides, validation overrides) is dropped with it.
15. **The XFA 3.3 specification is local only.** Adobe's `xfa_spec_3_3.pdf` (1584 pages,
    January 2012) is kept at `test-pdfs/archives/xfa_spec_3_3.pdf`, which is gitignored and is
    never committed (Adobe copyright; source and checksum on #1547). Cite it by page number;
    its printed page numbers equal the PDF page index.
16. **XFA JavaScript runs in excise's own small engine (#2754, #2878).** `Excise.XfaJavaScript` runs a script
    or refuses it before its first line; #1571, a general engine, stays closed. The scripts that run are
    `initialize`, `calculate` and `ready` as the form opens (`ready` of a page's header or footer once for each
    page), and the `change`, `click`, `exit` and `validate` scripts of a field a person fills.
    - *Reach.* `XfaScripts.JavaScript.cs` is the whole of it: the merged form's objects, `$record`, `xfa.layout.page` and `pageCount`, and `xfa.host.messageBox`, whose text becomes a notice. A
      script can set a value, `presence`, `access`, `mandatory` and a text color. Any other name ends the script, except those
      under *Own values*; nothing reads as blank.
    - *Buttons (#2920).* A press runs the `click` scripts as an entry does, with the same clock, transaction and one Undo.
      A message box with a choice of buttons is a question: it ends the work on the copy, the person is asked, and the work
      is run again with the answer (`XfaQuestions`, ten questions at most). So the window never waits for a
      script nor a script for the window. Where nobody can be asked, a question ends the script. A button with `submit` or
      `execute`, in a header or footer, or without a script that runs here says why it does nothing (`XfaFieldInfo.WhyNoPress`).
    - *The form's own functions.* A `script` in `variables` is a library (`XfaLibraries`) that scripts reach by its name.
      Its variables last while the form is open: text and numbers a script leaves there are kept, and a changed list or
      object is not, so a later script that needs it is stopped and named. Every layout runs the opening scripts again. They get fresh
      libraries, so they can't reset what later scripts left. Names inside a library are looked for from where it is in the form;
      `$` and `resolveNode` mean the object whose script called, as forms that pass `"this"` rely on.
    - *Rows (#2920).* `addInstance`, `removeInstance` and `setInstances` change the merged form at once, so the script finds
      its new row, and are noted in order by SOM path (`XfaScripts.Rows.cs`). Afterwards the same changes go into the data through
      `XfaRepeatingInstances`, as the Form rows panel makes them, then the values, under the paths the rows have by then.
      What scripts hid, locked or colored moves with its row. Sections that bind by name, or by a `dataRef` that ends in
      `[*]`, take rows; others have no data to count them by. A new row's own scripts run in the next layout, so reading what they
      set ends the script. Scripts of the opening can't change rows: they run again in every layout, and
      would add theirs each time.
    - *Starting another script (#2633).* `execEvent` runs an object's own script at once, inside the one that asks, so one
      clock, one transaction and one Undo hold for both. In JavaScript it runs in the same interpreter (`JsScriptCall`), and the starting
      script can't catch its failure. Scripts may start each other, as a check and an exit script in one form do, 20 deep at most. The
      started script sees no typed text in `xfa.event`. An event that submits or executes ends the script.
    - *Own values.* A script can keep a value on an object under a name XFA doesn't have, such as `this.checked = true`
      (`XfaOwnValues`). A name that some script of the form sets reads as `undefined` until then; any other unknown name still ends
      the script. These values last while the form is open, and are never saved: they can hold what was answered, where a
      redaction would not look. A section without a row reads as `undefined` too.
    - *The form's data (#2633).* Scripts read and write the values and `typeName` of `$record`. What an opening script writes stays
      in the merged form; what an entry or a button writes is stored in the datasets. Data that a field shows is one
      value with the field. Where the two differ in form (a check box, a bind picture), the script ends.
    - *Failure.* A script that ends early is undone and named, like a formula. A value it should have worked
      out is not guessed.
    - *Not run.* `enter`, `mouseUp`, `mouseDown`, `full`, `docReady`, and every event for printing, saving, submitting and signing.
      A script cannot go online or open a file.
    - *Beside the window.* `XfaFormWork` copies the form's data, does the entry, the scripts and the layout on
      the copy, and then puts data and pages in the document in one go, on the thread that owns it. `XfaFormRuns` in the app
      takes entries one at a time. Saving, printing, exporting and Undo wait for it; changes to the pages
      are refused meanwhile. Closing the document drops the work.
      The pages are written on the copy too (#2925): it stands in for the document, with the same page numbers and new objects numbered
      from where the document ends, so `PdfXfaLayout.TakePages` moves the objects in and copies nothing. When the document has used
      those numbers since, or links its pictures by name, the pages are written on it as before. On the RESA journal (82 pages) the
      window was held 6 to 27 ms after the first change (102 ms), where it was 290 to 660 ms, on 2026-12-29.
    - *Ends.* All scripts of one entry, or of one opening, share `XfaScriptClock` (5 seconds of script time), which the Stop button
      also ends. Then nothing the scripts changed is kept, the entry is, and the form shows the results from before,
      with a notice that they may be out of date. The next entry runs them again. Calculations that set each other off stop as soon
      as their values repeat.
    - *What was just typed.* A `change` script runs once for the whole entry. When it reads or sets `xfa.event.change`, `selStart` or
      `selEnd`, that run is undone and `XfaTyping` goes through the entry letter by letter, as if typed without a mistake or a paste.
      What the script lets through replaces the entry, and the person is told. `fullText` is the field's whole text, as Adobe's
      scripting guide uses it. After `change`, these names end the script, because excise doesn't know which key left the field.
    - *Text patterns.* `JsPattern` reads a regular expression into steps and `JsPatternMatcher` follows them, with a list of ways to go
      back to in place of calls inside each other. Each step counts toward the script's limits, and at most a million ways are kept, so
      `/^(a+)+$/` on 40 letters ends as "too long". .NET's `Regex` is not used: only a clock stops it, it can't be
      charged for memory, and its loops, groups and letter cases differ from JavaScript's.
    - *Dates.* A form's own script or field called `Date` comes before JavaScript's, as two of the collected forms need; `new Date` is always
      JavaScript's. `JsCalendar` does the arithmetic of ECMAScript 5.1 itself; the clock and the time zone come from `JsLimits.Clock`.
      The methods that write a date in the computer's language are left out, and a text that JavaScript engines read differently as a date, such as
      `1/2/20`, ends the script. A loop that has read the clock since it was last compared doesn't count as repeating itself.
    - *Acrobat's date functions* (#2924). `util.scand` and `util.printd` (`JsAcrobatDates`) do what Adobe's reference says: numbers by the
      pattern, years below 50 in the 2000s, null for a text that is no date. A text with digits that doesn't fit the pattern,
      names of months and days, and am or pm when writing end the script, because the reference doesn't say what comes out. So does using a date
      whose pattern leaves out the year, month or day for more than asking whether there is one.
    - *Choice lists and captions* (#2924). `clearItems`, `addItem`, `deleteItem` and `#items` work on `XfaScriptProperty.Items`, and a caption's text
      is `XfaScriptProperty.Caption`. Both are kept, undone and saved like a presence. A list holds at most 2,000 items. Another caption font ends
      the script: real forms use it for Hindi text that is only readable in a font of its own.
    - *`this` in a function called on its own* is an object with what the script put in it. Reading anything else from it ends the script,
      because it could be a name of the form.
    - *Endless loops.* Each loop counts its rounds and each function its calls (`JsLimits`). After 1,000 rounds a loop is
      also compared with an earlier round, saved again each time the count doubles (Brent's method). When all it can reach is the same,
      the form included, it can never end and is stopped. The whole state is compared, not a hash, so a loop that would end is
      never stopped for this. The comparing costs nothing below 1,000 rounds and may use a quarter of the loop's own steps after that:
      90,000 rounds took 34 to 63 % longer, 12 to 22 ms, on 2026-12-29. The message says whether a script repeated itself, went round
      too often, used too much memory or took too long.
17. **Redacting a filled dynamic form flattens the generated fields first.** Generated hidden
    and duplicate widgets can hold a value that an area redaction removed from a visible field,
    so the generated fields are baked into the page content, then the normal parse, filter,
    rebuild pipeline runs, then decision 5 removes the datasets. The redaction report says
    "generated XFA fields flattened". The ENGINE does it (#2037): `XfaFormRedaction.Remove`
    calls `FlattenGeneratedXfaFields` first, before anything reads or rewrites page content, for
    every engine entry point (`RedactArea`, `RedactAreas`, `RedactText`, and the report variants),
    so a library caller cannot skip it; a flatten after the content rewrite would stamp the value
    back, and tests pin the order. `FlattenGeneratedXfaFields` stamps each shown widget's
    appearance through the AcroForm flatten path, removes the widgets and their fields, and records
    the row with the XFA removals; the report row reaches the user through `report.Carriers` (CLI
    and GUI notes). The two flattened-copy paths (GUI Save Flattened Copy, `fill-form
    --flatten`) still call it themselves, without the report row, because they make a flattened
    copy and do not redact; without it `FlattenAcroForm` would redraw a hidden field's `/V` as
    clipped page text. Lower-level public scrubbers (`PdfDocumentSanitizer.ScrubTerms`,
    `AppearanceStreamRedactor.RedactTerm`, `InteractiveRedactionScrubber`) never ran decision 5's
    removal and still do not.
18. **Reopening a form whose widgets and datasets disagree.** The datasets hash is stored with
    the layout marker. If the datasets still match it, a widget edit made by another tool is
    newer: it is written into the datasets and reported. If the datasets changed (Acrobat
    edited them), the datasets win and the widgets are regenerated. Built in slice S4 (#2031):
    `ApplyXfaLayout` on a marked document merges, runs FormCalc and lays the form out in memory,
    builds the field map over the pages as they are and keeps it as the fill session. With the
    hash equal and every generated field's `/V` equal to what the layout writes, the pages are
    kept. A differing `/V` is written into the datasets through the same checks as a fill (a value
    the field does not take is reported and dropped); calculated fields are skipped, because their
    value is derived again. Then, or when the hash differs, the form is laid out again in place.
    Pages that layout engine 2 placed differently (3.23 and earlier) are laid out again too.
    A form whose page ordinals no longer run 0..n-1, or that engine 1 wrote, keeps its pages and
    is not fillable; the field tooltips give the reason. A copy whose marker another tool removed
    lays out afresh, as before.
19. **Display formatting is separate from storage.** The Form DOM and `/V` hold canonical
    values (XFA 3.3 p152, p163-164); the drawn text goes through the format picture (decision 8).
    The datasets hold the bind picture's local form (p176): the merge parses data text through
    the field's `bind` picture into canonical, and text that does not match is taken as canonical
    (p163 Rule 2; in a numeric field, non-numeric text is 0, p156). A fill reads typed text with
    `XfaTypedValue` (#2638): the `ui`, `format` and `bind` pictures, canonical, then the locale's
    separators, with grouping only at whole group places. Text that could mean two numbers is refused,
    never guessed. The value is written back through the `bind` picture; one the picture cannot hold
    (#2622) is stored plain when it reads back the same, and noted. Undo and reopening pass a value the
    field held before, which is canonical already (`held`).
    A field is read-only for its bind picture only when the engine cannot apply it (#2019), and
    the reason names the clause. Any comparison of a widget's `/V` with the datasets (#2031)
    must go through the picture. The static (XFAF) data write-back applies the bind picture the
    same way: a value already in the picture's form stays, a canonical one is written through it, and
    one the picture cannot write is stored as typed and noted (it reads back as canonical, Rule 2), so
    a static fill is never refused for its picture. With it comes one redaction rule: a hit on a field's drawn value removes
    the field and every stored form of the value (decision 8). `/Perms` is stripped and reported
    on every save of a laid-out dynamic form (decision 12 extended).
    That part is built (#2024): `ApplyXfaLayout` registers
    the decision 12 strip on `LaidOut` and on `AlreadyLaidOut`, after the #2012 page cut, so the
    certification field whose widget sat on a placeholder page is pruned first and one field per
    name remains; the XFA banner says before a save that it removes the certification.

## Zero cost for non-XFA documents

The layout runs only when `PdfDocument.DetectXfaForm()` returns
`Dynamic` and the catalog sets `/NeedsRendering true`. The second condition is
the one pdf.js uses. A document that is "dynamic" only because it has no
AcroForm widgets can have real page content (PDFium's
`rectangles_multi_page_xfa.pdf` has five drawn pages), and replacing those
pages with a layout would lose them. That check reads two catalog keys. It walks the AcroForm field tree
only when an `/XFA` entry exists. The service calls the layout only on that
result, so no XML is parsed, no allocation happens, and no type is loaded for
any other document. The static write-back (decision 11) costs `PdfField.SetValue` one
`/AcroForm /XFA` lookup on a document without XFA.

## Pipeline

```
/AcroForm /XFA ──► XfaPackets        safe XML, packet selection by namespace
                     │
                     ▼
                  XfaTemplate        proto/use resolution, measurement parsing
                     │
datasets ────────►  XfaMerge         form DOM: occur instances, data binding
                     │
                     ▼
                  XfaLayout          virtual (unbounded) box tree, then
                     │               pagination into pageArea/contentArea
                     ▼
                  XfaPdfWriter       boxes → content streams on new pages
```

All code lives in `Excise.Xfa` (namespace `Excise.Core.Xfa`). It is
internal except `XfaForms.Enable()`, which a program calls once at its start, `PdfDocument.ApplyXfaLayout(...)` with its options and result
types, `PdfDocument.HasXfaLayoutPages()` and `PdfDocument.RemoveXfaForm()`.

### Packets

`/XFA` is one XDP stream or a `(name, stream)` array whose pieces concatenate
into one XDP document. Parsing uses the settings of `XfaXmlCarrier` (the
redaction carrier), shared through one helper: DTDs are prohibited, there is no
resolver (so no external entities and no network), and the character count is
capped. An ampersand that starts no reference is read as text, as pdf.js reads
it: IRCC's filled IMM 1344 has 18 of them in its datasets, and rejecting the
packet showed the form empty (#1824). A datasets packet that still cannot be
read is reported. Packets are chosen by namespace (`xfa-template`, `xfa-data`, ...), not
by local name, because the config packet has its own `<template>` element.

### Template

Measurements accept `in`, `cm`, `mm`, `pt`, `mp` and `px`, and default to
inches (XFA 3.3 "Measurements"). `use="#id"` and `usehref="#id"` /
`usehref=".#som($template...)"` prototypes merge with the referencing
element (a SOM path rooted anywhere else, e.g. `$data`, is a data-binding
concern, not resolved here). Attributes and single-occurrence property
children that the element does not set come from the prototype. Resolution
is depth- and count-bounded and detects cycles. Prototypes in other
documents (`usehref="file.xdp#..."`) are never fetched.

### Merge

The form DOM is a copy of the template with repeated subforms expanded:

- `occur` (p786): `min` defaults to 1; `max` and `initial` to `min` (p340,
  p344, p357), and a `max` below `min` reads as `min`, as in pdf.js. Without
  data, `initial` instances, clamped to `[min, max]`. With data, one instance per matching data group,
  clamped to `[min, max]`, where `max="-1"` is capped by a hard limit.
- Instances are added and removed (#2032, `XfaDynamicFill.AddInstance` /
  `RemoveInstance`, `excise fill-form --add-instance` / `--remove-instance`,
  the app's Form rows panel through `XfaRowService`) by
  editing the data and laying the form out again: every instance gets an
  explicit data group marked `xfa:dataNode="dataGroup"` (p149; pdf.js binds a
  subform only to a group), then one is appended after the last or the named
  one is deleted, within `[min, max]`. A subform with no instance is named
  through the template, as its instance manager `_Name` (p353). Nameless,
  `match="none"`, `global`, `dataRef` and `scope="none"` subforms are refused:
  they do not own the data their instances would be counted by. As for a fill,
  an XML signature (p559) or an `access` other than open on the subform or an
  enclosing one (p727) refuses the change. Several removals are resolved
  against the form as it was, checked together, and laid out once.
- Normal binding: a named subform consumes the next same-named data group in
  the current scope. A named field consumes the next same-named data value.
  Unnamed subforms are transparent. Same-named objects of one scope share out
  their nodes in document order (p191), so a fill that has to create a node
  first creates the missing ones of the namesakes before it (p209), each
  holding the value it shows; otherwise its answer is read back as the first
  one's.
- `bind match="none"` binds nothing. `match="global"` is matched by the normal
  rules first (p176, consuming the node); only when they find nothing does it
  take the first same-named node anywhere under the record, unconsumed, which
  many global fields share (p246, p348; pdf.js does the same). p246 gives
  `global` no effect outside record mode, which excise does not implement. `match="dataRef"` follows a simple SOM path (`$.a.b`,
  `$record.a[2]`, `$data..a`, `[*]` for repeats).
- `exclGroup`: the group binds to one value, and the member whose on-value
  matches is drawn on. A member of such a group (short format, p196) has no
  data node: its selection is written through the group (#2035).
- `bindItems` (p212) fills the items of a choice list, check box or radio
  button from data nodes; for a check button the values are its on, off and
  neutral values (p759). An `items` element's `ref` (p760) appends every child
  of the data node it names. Both are resolved per instance.
- A field with no bound data shows its template `<value>`.
- A multi-select choice list binds a data group whose `<value>` children hold
  one selection each (p198); a fill writes one child per selection. pdf.js
  5.4.530 neither binds such a group by name nor shows more than one selection,
  so qpdf's reading of the datasets is the independent check.
- A data node marked `xsi:nil="true"` is null whatever it holds (p139) and shows
  empty. A cleared value is written as its `nullType` says (p151): the nearest
  `dd:nullType` on its path in the default data description (named after the
  root subform, p987, p999), else `empty`: `empty` an empty element with no
  marker, `xsi` an empty element marked `xsi:nil="true"`, `exclude` no element.
  pdf.js ignores `xsi:nil`.

### Layout

Phase one builds an unbounded box tree:

- `position`: children at `x`/`y`, shifted by `anchorType`, inside the parent's
  margins.
- `tb`: stacked vertically.
- `lr-tb` / `rl-tb`: filled into rows that wrap at the available width.
- `table` / `row`: `columnWidths` (with `-1` auto columns), cell `colSpan`, and
  cells stretched to the row height.
- Sizes: `w`/`h` fixed; otherwise grown to content within `minW`/`maxW` and
  `minH`/`maxH`. A container's `minH` counts only under a `position` parent:
  under a flowing parent (`tb`, `lr-tb`, `rl-tb`, `table`, `row`) it is
  sized from its content, as pdf.js does. This departs from the attribute's
  definition; real forms carry design-time `minH` taller than their page
  (#1824). A table row's own `minH` still applies.
- `presence`: `hidden` and `inactive` take no space. `invisible` takes space
  and draws nothing. `relevant` (print/screen) is ignored for display.
- Fields: `caption` (placement, reserve, own font/para), `ui` border and
  margin, and `margin` insets.

Phase two paginates: the root subform's flowed content is poured into the
contentAreas of the current pageArea, in order. A pageArea within a
`pageSet` is chosen by `pagePosition` (`first`/`rest`/`last`/`only`) and
`oddOrEven`, falling back to the nearest less specific match, as pdf.js
does — a `simplexPaginated` set's `rest` area is real content-area geometry,
not a repeat of `first` (#1824). A box that does not fit moves to the next
contentArea. A flowed (`tb`, `table`) subform that does not fit splits
between its children, unless `keep intact` forbids it. A box up to 2pt
taller than a whole contentArea (`FitTolerance` in `XfaPaginator.cs`,
matching pdf.js's own fit check) is placed without a clipping report; only
beyond that is it placed and reported clipped. `breakBefore` and
`breakAfter` (`targetType="pageArea"` or `"contentArea"`, `target`,
`startNew`), `<break>`, and pageArea `occur max` select the next area.
A `contentArea` target can name one column of a pageArea: the break goes to that
column of the same page when it is still ahead, else of the next page. A block kept
whole that is taller than what is left moves to the next area; pdf.js lets one without
a fixed height run past the page area, which Excise does not copy.
Fixed content on a pageArea (its own draws and fields) is drawn on every page
that uses it. There is always at least one page, and page count is capped.

### Emission

Each page becomes `Pages.AddBlank(medium)` plus one content stream:

- Fills and borders: edge count, thickness, colour, `presence`, `hand`,
  dashed/dotted strokes, and corner radius. Every draw and field is clipped to
  its own box.
- Text: `typeface` maps to a base-14 family (serif, mono, symbol and dingbat
  names, else Helvetica), with `weight` and `posture`, `size`, and fill
  colour. `hAlign`/`vAlign` are honoured, with word wrap for multi-line and
  `draw` text, and `comb` cells. Characters base-14 cannot draw (CJK,
  Cyrillic, Greek...) use an installed wide-coverage Unicode font
  (`XfaFallbackFont`: a fixed per-platform list, read from the font directory
  by excise's own sfnt code, first font of a `.ttc`), embedded as a subset;
  excise bundles no font (#1577). Layout measures those characters in the
  same font.
- Widgets are drawn as their static appearance, with pdf.js's field chrome
  (decision 10). `checkButton`: box or circle (the widget border outlines it),
  with a check/circle/cross mark when on. `choiceList`: the selected display
  text (dropdown) or the item list (list box). `button`: its caption.
  `passwordEdit`: masked. `signature`: an empty box.
- Draw content: `rectangle`, `line` and `arc` values are drawn as shapes.
- Images (#1575): a draw's `<value><image>` and an `imageEdit` field's value
  (bound data first) are drawn. JPEG is embedded as is (`/DCTDecode`).
  Other formats are drawn only when the caller supplies a decoder
  (`XfaLayoutOptions.ImageDecoder`, internal): Excise.App passes a SkiaSharp
  one that opens PNG, BMP and GIF, and the pixels are embedded through
  `PdfImage.FromRgb`. The 50-megapixel cap is checked on the header's size
  before any pixel is decoded. Natural size comes from the JFIF, BMP or PNG
  `pHYs` density, else 72 dpi. Images are sized by `aspect` and anchored
  top-left as pdf.js anchors them. An `href` resolves only through the
  document's `/Names /XFAImages` tree; nothing is fetched.

After the new pages are written, the placeholder pages are removed and the new
pages are marked. Then the AcroForm fields are generated from the field map (decision 11); a
value no widget takes (the map or the generation failed) is drawn on its page, so a failure
costs the widgets, never a value. `XfaLayoutOptions.EmitWidgets = false` (internal) keeps the
Phase 2 pages, which the S1 oracles compare against.

### What is reported, not drawn

The result lists what the rendition leaves out, and the banner summarises it:

- scripts that did not run (event names counted);
- images, in a draw or an `imageEdit` field, that no decoder opens (without a
  decoder, anything but JPEG; Excise.App
  decodes the rest), and `href` images that are not in the document's
  `/Names /XFAImages` (#1575);
- barcodes (#1576);
- text outside WinAnsi that no installed fallback font covers, drawn as '?'
  (#1577);
- gradient and pattern fills, drawn as their base colour (#1578);
- `keep`/`overflow` leaders and trailers;
- `usehref` into another file.

### Fonts and line positions

- Widths: a font the form carries in `/AcroForm /DR` is used first (`XfaFormFonts`,
  #2626), by family, weight and slope. Its `/Widths` measure the text, and when it is
  embedded and has every glyph, it also draws it. Otherwise the text is drawn in the
  base-14 substitute scaled (`Tz`) to those widths, run by run, so lines wrap where the
  form's author saw them wrap. Myriad Pro, Designer's default face, has a built-in table
  for forms that carry no copy (`XfaMyriadWidths`, #1824).
- Line positions follow the text runs Designer caches in the template
  (`renderCache.textRun`): the first line is as high as its font size whatever the
  `lineHeight`, later lines advance by `lineHeight` or 1.2 times the size, and the
  baseline sits the face's own descent above the line's bottom.
- A box that grows to its text grows as in pdf.js, whose first line is the face's ascent
  plus descent. The cached runs say nothing about grown boxes. pdf.js then adds two things excise
  does not: the width of a border whose `presence` is `hidden`, and the field's margins a second
  time. It also gives an empty field no width, where excise keeps the `minW` the form asks for. So
  the page counts of a long form differ: Luxembourg's RESA journal of 2017-01-31 takes 82 pages here
  and 119 in pdf.js, with the same 685 entries in both (#2669). Every denomination, RCS number and
  deposit reference of those entries is on Excise's pages. A publication whose reference is a link
  keeps that number in a hidden field, and the form's JavaScript writes it into the visible caption (#2924); only the page
  headers still show the template's `RESA_YYYY_NNNN`. The form's own scripts hide its empty lines; without them it takes 100 pages here.
- A word may overhang its line by 0.05 em before it wraps or breaks.

### Speed

The whole form is laid out again after every entry, so per-layout work counts. An
embedded font is compressed when the document is saved, not when it is drawn (#2629), and
a picture on every page is decoded once per layout (#2630). The app stops a layout after
15 seconds; `XfaLayoutResult.TimedOut` lets its notice say that the form was too slow.

## Security bounds

XFA is untrusted input:

- XML: the carrier's limits, with DTD and resolver disabled.
- Tree: element count, nesting depth, prototype chain length, total `occur`
  expansion, box count and page count are all capped.
- Time: a wall-clock budget plus the caller's `CancellationToken`, checked in
  every loop.
- Failure: any breach, malformed packet or missing template returns `Failed`
  with a reason and leaves the document untouched. The GUI then keeps the
  phase-1 warning banner.

### FormCalc threat model

A FormCalc script is attacker-controlled code that runs when a document opens (decision 6).
The attacker's goals are denial of service (hang, exhaust memory, crash the process), reaching
beyond the form, and making a displayed value escape redaction. Values below are the fields
named; the code is the authority.

| Threat | Bound | Enforced by |
|---|---|---|
| Huge or deeply nested source | script length, token count, parse depth | `FormCalcLexer.MaxScriptLength`, `FormCalcParser.MaxTokens`, `FormCalcParser.MaxDepth` |
| Deep AST at run time (a long `a.b.c...` chain) | stack probe, reported as a script error | `RuntimeHelpers.EnsureSufficientExecutionStack` in `FormCalcInterpreter.Exec`/`Eval` |
| Endless loop | steps per run; wall clock and cancellation every 256 steps | `FcLimits.MaxSteps`, `FcLimits.TimeLimit`, `FormCalcInterpreter.Tick` |
| Recursion | user-function call depth | `FcLimits.MaxCallDepth` |
| String growth | one string's length; characters all built-ins return in one run | `FcLimits.MaxStringLength`, `FcLimits.MaxTotalStringChars`, charged in `FormCalcBuiltins.Add`; `Replace` and `Space` check before allocating |
| Wide SOM matches | objects in one match list or `foreach` | `FcLimits.MaxListItems` |
| Nesting to reset the budget | `Eval` depth; a nested `Eval` or `resolveNode` gets what is left of the caller's steps, characters and time, and its spending is charged back | `FcLimits.MaxEvalDepth`, `FormCalcInterpreter.Remaining`/`Absorb` |
| Many scripts in one form | script runs per form; one clock for all scripts of an entry or an opening; calculate passes, and an end when values repeat | `XfaScripts.MaxScriptRuns`, `XfaScriptClock`, `XfaScripts.MaxCalculatePasses` |
| Event scripts of one fill | the same clock; each script once | `XfaScriptClock` |
| The whole layout | wall clock plus the caller's token | `XfaLayoutOptions.TimeLimit`; the app passes `PdfDocumentService.XfaLayoutTimeLimit` |

Limits of the bounds: the clock is read between steps, never inside one built-in call, so a
single call on strings of `MaxStringLength` characters (`At`, `Replace`) runs to completion.
The JavaScript engine has its own bounds, `JsLimits`. Memory is bounded through strings; objects and lists come from the form, which
`XfaBudget` already caps.

`FormCalcFuzzTests` holds the bounds: seeded random programs, every built-in with hostile
arguments, mutations of built-in scripts and of every `<script>` in the corpus's XFA forms, and
hand-made hostile shapes. Each input may only return or throw one of the two script exceptions,
and must stay inside its steps, characters, allocation and time.

**What a script can read.** Only what `IFcHost` and `IFcObject` expose: the merged form
(`XfaScripts.Host.ResolveRoot` answers `xfa`, `$form` and `$record`;
every other root, `$data` and `$host` included, is empty) and its field values and properties. The built-ins
are pure functions of their arguments except `Date`, `Time` and `Uuid`. There is no
reflection, no dynamic code, no file, network, clipboard, environment or host-application
access: `Get`, `Post`, `Put` and every host method are absent for FormCalc, not stubbed (what JavaScript has is decision 16)
(`FormCalcInterpreterTests.HostFunctions_DoNotExist`, `NoBuiltinReachesTheOutsideWorld`).
The only methods a script may call on an object are `resolveNode`/`resolveNodes`, whose
argument must be a plain SOM accessor, and `xfa.layout.pageCount()`, which has none.
`execEvent` runs a script of the form that is there anyway (decision 16). India's LLP Form 1 and MGT-14 call it on
opening to find out whether JavaScript is on (#2633).
A script may read and write `$record` values and `typeName` (#2633): a US urgent care insurance
form labels its data that way, and those writes stay in the form. An event script's are stored (decision 16).

**What a script can write.** A field's `rawValue` and any object's `presence`, through
`IFcObject.TrySetProperty`, in the in-memory form model only. What an event script wrote there (#2690, an
exclusion group's `rawValue` too) `XfaDynamicFill.Store` then writes into the form data, with a fill's own checks. Each script is a transaction
(`XfaScripts.RunOne`): a syntax or runtime error undoes its writes and is reported in
`XfaLayoutResult.ScriptFailures`. Any other exception type is a defect in the interpreter and
propagates out of `ApplyXfaLayout`; the app (`PdfDocumentService.LayOutDynamicXfa`) logs it and
opens the document with its own pages. A stack overflow cannot be caught, which is why every
recursion over script-shaped input is either depth-checked or a loop.

**Where scripts run.** Only in `PdfXfaLayout.ApplyXfaLayout` and in `PdfXfaLayout.Relayout`
after a dynamic fill (#2029), and a filled field's event scripts in `XfaDynamicFill.TrySetValue` (#2690);
only when `XfaLayoutOptions.RunFormCalc` is set.
`FormCalcContainmentTests` fails on a new caller: on the command line only `fill-form` lays a
form out, and only `XfaDynamicFill` lays one out again. Redaction, save and printing never run
a script.

**How output reaches redaction.** A value a script writes is laid out as ordinary page text,
so it is found, removed and verified like any other text; redaction of a laid-out form also
removes the whole `/XFA` packet, script source included (decisions 5 and 8,
`XfaFormCalcRedactionTests`, `XfaLayoutResult.FieldsWrittenByScripts`).

## Verification

- **Oracle: pdf.js** (`pdfjs-dist`, `enableXfa`). Its XFA HTML is rendered in a
  real browser and the element boxes are read back. excise's generated PDF is
  read by **mutool** (text and positions) and rendered to PNG. excise never
  checks its own layout.
- Where pdf.js cannot open a file, the corpus row says "no oracle", not "pass".
- The redaction rule (decision 5) is checked by planting the defect: without
  the drop, pdf.js reads the redacted value back out of the saved file.
- The synthetic fixtures (datasets binding, repeats, tables, pagination) are
  checked into `Excise.Core.Tests`, because no corpus file carries datasets.
- The corpus comparison with pdf.js is not a gate yet (#1579). pdf.js departs
  from the spec in places: it draws captions whose `presence` hides them, and
  it honours breaks inside hidden subforms. So "agrees with pdf.js" needs
  per-file judgement.
- Area redaction of a static XFA form removes the packet too (#1574):
  `XfaLayoutRedactionTests.StaticXfaForm_AreaRedaction_RemovesTheDatasets_AndKeepsTheOtherField`
  checks it with mutool (catalog and text), Poppler (text and raster) and the
  saved bytes.
