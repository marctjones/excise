# Scope and known limitations

What excise is for, and where it stops. Current limitations are tracked in GitHub Issues.

excise targets an everyday PDF workbench: open, read, search/copy, annotate,
organize pages, fill/flatten forms, add flat typewriter text, audit hidden
content, and perform true content-level redaction. It is not an Acrobat Pro
replacement for prepress, color-managed print production, JavaScript workflows,
portfolio workflows, or certificate-authority trust decisions.

Current release-quality limitations are tracked in GitHub Issues and surfaced in
release notes:

- **Dynamic XFA forms** — layout is experimental. Many forms match other readers,
  but some still break pages or place fields differently, so verify the complete
  form in Adobe Acrobat Reader or Firefox. When Excise knows that the layout left
  something out, or a calculation failed, the notice says the form may be
  incomplete. JavaScript and button scripts do not run, so totals, checks and
  barcodes the form computes with them do not update, and sections they add do
  not appear. When scripts add sections as the form opens, or nearly all of its
  fields are locked, the notice says it can't be completed here (#2640). A form
  that takes longer than 15 seconds to lay out is not shown, and the notice says
  so (#2630).
  Its fields can be filled (#2030), except those the form does not link to its
  data. A form excise saved can be filled again (#2031), unless pages were added
  or removed since or an earlier excise laid it out. Rows of a repeating section
  are added and removed in the app's Form rows panel and with
  `excise fill-form --add-instance` / `--remove-instance` (#2032); a row is
  always added after the last one.
- **Printing — macOS, Windows and Linux** (#1545, superseding #621; #1546; #1710).
  File → Print… (⌘P / Ctrl+P) prints the document **as currently edited**:
  unsaved page changes, filled form fields, pending type-over text, and
  pending redactions, which are *removed* from the printed copy rather than
  covered. Page scaling (shrink oversized / fit to page / actual size) is in
  Preferences → Printing, and each page is turned to the paper orientation
  that fits it. Print… is disabled when the document's permissions deny
  printing (`/P` bit 3), and also when they allow only degraded printing
  (bit 12 clear), because excise cannot produce degraded output. To print,
  excise writes a temporary plaintext copy (owner-only, under the app's cache
  folder) and deletes it when the print operation ends.
  Excise's own renderer draws the pages on every system. macOS and Linux take a
  PDF, so there excise writes one that holds the drawn pages (#2374, #2715):
  text and lines stay sharp, and what shapes cannot express (soft masks, special
  blending, overprinted inks) goes in as a picture of up to 600 DPI. The file is
  drawn before the print dialog opens, and the status bar counts the pages.
  Hidden content stays out of it: text that is covered, invisible or off the
  page, the covered or masked part of a picture, and layers that do not print.
  Two things can remain: the hidden part of a line drawing that is only partly
  covered, and a shape in the colour of what is under it.
  **File → Print to PDF** saves the same drawn pages as a new PDF on every system.
  - **macOS** opens the standard print sheet — printer, copies, page range,
    paper, orientation, scale, duplex where the driver supports it, preview,
    and the PDF menu. macOS turns excise's shapes into dots. A PDF saved from
    this sheet is written by macOS from excise's file: its visible text can be
    searched, but a scan loses the invisible text that made it searchable. Use
    File → Save As to keep that. ⚠️ Built and tested on Linux; not yet checked
    on a Mac.
  - **Windows** opens the standard Windows print dialog (printer, page ranges,
    copies and collation, and the printer's own Preferences for paper,
    orientation and duplex). There is no print preview. Pages are rasterised by
    excise's own renderer at the printer's resolution, capped at 600 DPI, and
    sent through the Windows print spooler, so the printout matches the viewer
    and no Acrobat or other PDF handler is needed. "Print to file" is hidden;
    choose *Microsoft Print to PDF* instead, or use Save As. Each annotation's
    *print* flag decides whether it reaches paper (#1573, ISO 32000-2 §12.5.3),
    as in Acrobat and macOS: review markup without that flag is not printed
    even though the viewer shows it, and a print-only stamp or watermark
    (*NoView* + *Print*) is printed even though the viewer does not show it.
    ⚠️ The Windows path was built and unit-tested on macOS and
    has not yet been checked on a Windows machine.
  - **Linux** prints through CUPS (#1710). Linux gives excise no system print
    dialog — Avalonia has no printing support, and GTK's and Qt's dialogs
    belong to their own toolkits — so excise shows its own small chooser:
    the CUPS queues, with your system default preselected, copies with
    collation, and a page range. The PDF of the drawn pages is handed to
    `lp`; PDF is CUPS's native spool format, and the printer's own filters turn
    it into dots. Paper, orientation and duplex come from
    the queue's defaults (set them in your desktop's printer settings, or with
    `lpoptions`); *Fit to page* is passed through as CUPS's `fit-to-page` and
    the other two scaling modes leave placement to the queue, because CUPS has
    no shrink-only mode. When CUPS is not installed, the scheduler is not
    running, there are no queues, or `lp` refuses the job, Print… says so and
    quotes CUPS's own message — it never reports a job it did not submit.
    **What is tested:** the queue parsing, the `lp` command line, permission
    gating and every failure path run on every platform in the normal test
    suite; `scripts/run-linux-print-test.sh` prints a real multi-page PDF to a
    real `cupsd` in a container and checks the page count with qpdf/mutool, not
    with excise. Printing to physical hardware has not been checked, and there
    is no print preview.
- **Digital signatures** — excise checks ByteRange structure, verifies the
  detached CMS signature/digest over the signed bytes, and evaluates the signer
  certificate chain against the OS trust store, reporting a consolidated state
  (valid+trusted / valid-but-untrusted / invalid / indeterminate). Certificate
  revocation (CRL/OCSP) is deliberately not checked — it would require network
  access — and LTV (long-term validation) material is not evaluated (#466).
  A document timestamp is checked like a signature; a timestamp inside a
  signature is not used, so the date shown is the signer's own claim. When
  something was added after the last signature, excise says so but does not
  work out what: Open Signed Version shows the file as it was signed (#2558).
  A signer's name in letters the standard PDF fonts lack, such as Greek, is
  drawn as shapes in the signature's box, so it cannot be searched there; the
  signature itself holds it as text (#2557). Password-protected files cannot
  be signed, and Excise adds no timestamp, because that needs the network.
  Installed certificates come from the Windows personal store and the macOS
  default keychain. On Linux .NET has its own store, usually empty, so a
  certificate file is the normal way there; Firefox's certificates are not
  read. Whether smart cards appear depends on the system (#2559).
- **Rendering fidelity** — contracted pages retain their raw differential
  observations. Remaining non-exact rows are issue-linked
  accepted-reference matches, malformed-input/refusal classifications, or named
  accepted limitations rather than unclassified `DIFF` blockers (#491).
- **Deferred extraction/counting disagreements** — symbolic custom-font
  fallback mappings in `font_ascent_descent.pdf` remain semantically unresolved
  (#1953). Plain MuPDF text disagrees with structured MuPDF and Poppler on
  coincident-draw counts in `issue1350.pdf` (#1954). The exact observations
  remain visible; changed fixtures, missing corroboration, wrong removal counts,
  and residual terms are not excused by their deferred classification.
- **Color-managed print preview** — excise renders DeviceCMYK through a
  deterministic screen-preview conversion, resolves `/DefaultCMYK` and ICCBased
  CMYK through managed ICC preview support, and uses document output-intent data
  in the CMYK transparency-preview paths covered by the release corpus. It is
  still not a prepress proofing engine; shade/tone-only differences are tracked
  below missing content, geometry, and unreadable-output defects.
- **Encrypted and malformed PDFs** — PDFs requiring a non-empty user password,
  some owner-password-only flows, unsupported compression filters, invalid
  geometry, and intentionally malformed xref/stream structures are classified by
  the corpus scanner rather than treated as everyday-release blockers.
- **Redaction and the position of the remaining text** — by default the gap a
  removed word leaves still shows how wide it was, which can narrow a name down
  to a few candidates. The Maximum profile, `--fixed-marker` and `--close-width`
  close it. Small shifts on the letters that remain on the line are kept in
  every mode, and in files from some programs they depend on the removed text.
  Redact the whole line where that matters. See
  [REDACTION_BASELINE.md](REDACTION_BASELINE.md) (#1689).
- **Text-extraction parity** — redaction completeness is bounded by extraction
  coverage: `RedactText` cannot remove what excise cannot read. The report names
  what excise knows it could not read or check, but it cannot name text it did
  not recognise, and no other program checks the result: open an important file
  in another PDF reader and search it for what you removed. What follows is a dated measurement, not a standing property.
  Measured against `mutool` (1.27.2) on 2026-09-08 across 332 pages / 13
  fixtures (real-world government PDFs plus checked-in edge-case fixtures
  covering CJK/Type0 text and scrambled glyph order), excise extracted **100.0%**
  of mutool's Unicode letter/digit count in aggregate, counted per-script and
  not ASCII-folded so CJK/accented-text loss cannot cancel out on both sides.
  The worst per-page coverage was 0.946 and the worst per-page content
  similarity 0.923; no page fell below 0.92. The earlier 102.6% over-extraction
  figure and the marked-content `/Artifact` leak it was attributed to (#649,
  closed) no longer reproduce. A green gate means "no worse than the checked-in
  floors", not "no blindness": the floors were set at whatever the behaviour was.
  The per-page floors are checked in at `tests/extraction-parity/baseline.json`
  and ratchet; regenerate with `scripts/check-extraction-parity.sh --update`
  (requires `mutool`), and see #645/#513. Re-run the gate before restating any
  of these numbers.
  The smoke corpus has no dynamic XFA form; `--xfa` grades those pages (laid out
  with generated widgets, plus a synthetic filled form) against
  `tests/extraction-parity/xfa-baseline.json` (#2039).
