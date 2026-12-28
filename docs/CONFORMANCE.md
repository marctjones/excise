# PDF 2.0 conformance testing (#1709)

How excise is tested against ISO 32000-2, what already exists for free, what is
wired, and what is still to build. Measurements are dated 2026-09-20 unless
stated; re-run before quoting one.

The answer to "how conformant is excise" is the derived table in §1a, not a
percentage. The old capability registry counted claims we wrote and tests we
cited, so it measured our own paperwork; it was deleted on 2026-12-08, and the
hand-asserted PDF 2.0 matrix that outlived it was replaced by the table on
2026-12-18 (#1709). Conformance is measured here against structured data the
PDF Association publishes and against tools that are not excise.

## 1. What is being claimed

ISO 32000-2 distinguishes conforming **files**, **readers** and **writers**.
excise is a reader (open, render, extract, search, analyse) and a writer (save,
redact, fill, merge, encrypt). So three claims, tested three ways:

| claim | test | oracle |
|---|---|---|
| excise **writes** conforming files | run each operation, judge the output | an existing validator with its own parser |
| excise **reads** every conforming construct | feed it files whose content we know, compare what it exposes | the generator that wrote the bytes |
| excise **preserves** conformance through an edit | validate input and output, judge the difference | the same validator, on both sides |

A tool must not be its own oracle. The reader test needs no external tool
because we author the fixture bytes and so know the truth; the writer test
needs an outside parser because otherwise a writer bug and a matching reader
bug cancel.

## 1a. The conformance table

`test-pdfs/manifests/pdf20-conformance.tsv`, built by
`scripts/build-pdf20-conformance.py`. Derived: regenerate, never edit.

```bash
dotnet build Excise.Rendering.Tests        # the generator runs its tests
python3 scripts/build-pdf20-conformance.py --wiki ../excise.wiki   # a clone of the project wiki
```

**Rows are the spec's published data, each counted once:** the 3,973 (object,
key) rows of the Arlington model (`arlington-inventory.json`), the 73 Annex A
operators, the operator variants (below), and one row for each ISO table that
neither covers (lexical syntax, the xref-stream layout, structure types, ICC,
Type 4 function operators, inline image entries). Each row cites its ISO table, from Arlington's table map in
`iso32000-2-table-checklist.json`, and the clause that table is in. The clause
is read from the ISO text in the wiki, as the nearest sub-clause heading above
the table's caption. One link is hand-authored: operator → table. Each of the 73 was checked against
the body of the table it names. Annex A's own text in the wiki points `c`, `BT`
and `BMC` at the wrong tables (60, 107 and 351), and the map follows the
defining tables (58, 105 and 352). Key rows cite every table their object
appears in, not the key's own table, so every stream key also cites Table 5.

**Status is machine output, never a claim.** Without evidence a row is `unknown`.

| axis | rows | observed by | states |
|---|---|---|---|
| read | object keys | `ArlingtonKeyObservationTests` (the recorder) over real corpora | `exposed`, `mistyped`, `unknown` |
| read | operators | `OperatorParseRecognitionTests`, which the generator runs: qpdf confirms the operator is in the fixture, excise must classify it, and an invented operator is the negative control. `BI`, `ID` and `EI` never reach excise as operators (the parser returns one `BI` per image), so their rows assert what each delimits: the dictionary, exactly the data between `ID` and `EI`, and the operator after `EI`; an image whose `EI` touches its data is the control | `recognised`, `not-recognised`, `unknown` |
| render | operators | the mutool/pdftocairo pixel differentials (`OperatorVerificationParityTests`, `RendererRequirementVerificationOperatorTests`, and the operator probes below), which the generator runs. The test → operator map is hand-authored in the script; a probe that did not run fails the build. A probe that only asserts "output unchanged" credits nothing: with `ri`, `i`, `n`, `h`, `BDC` and `EMC` routed to the ignored default, four such probes still passed | `matches-reference`, `differs-from-reference`, `unknown` |
| render | operator variants | `OperatorVariantConformanceTests` (below) | `matches-reference`, `differs-from-reference`, `unknown` |
| render | operators with variants | their in-scope variants: all match, or some match and none differ | `matches-reference`, `partial`, `differs-from-reference`, `unknown` |
| write | all | nothing yet: the writer-delta check (#1732) is parked | `unknown` |

**Scope is a decision, kept apart from status.** `test-pdfs/manifests/pdf20-scope.tsv`
is hand-authored: one row per opt-out, as `selector  out  reason  #issue`, where
the selector is `table:N`, `key:Object.Key`, `operator:op` or `variant:op:value`.
An out-of-scope row stays in the table with its reason in `scope_reason`, and the
header counts it apart; status counts are over in-scope rows. A table that is out
takes with it every key whose cited tables are all out. The build fails on a
selector that matches no row. Today it holds only the #1741 decisions: the FDF
tables for encryption, scripts and page templates (247, 248, 251–253) and the linearization hint tables (F.2–F.12). Opting
out of anything else is a decision for an issue, then a row here; never a row
added to move a number.

### Operator variants: the synthetic suite

One operator row hides partial support: `Tr` passing for mode 3 says nothing
about mode 7. So an operator whose operand or resource the spec enumerates has
one row per value, each citing the table that defines it (`VARIANTS` in the
generator): `Tr` 0–7 (Table 104), `J` and `j` 0–2 (Tables 53, 54), `cs`/`CS` per
colour space family (Table 61), `scn`/`SCN` per pattern kind (Tables 74, 75), `sh`
per shading type 1–7 (Tables 78–83, 85), `Do` image and form (Tables 87, 93), and
`Tf` per font type (Table 108). A variant with no fixture says why and stays
`unknown`; since 2026-12-19 every variant has one. The ICC profile and the
Type 1 program those two need are written byte by byte in `Pdf20Programs.cs`,
not tracked, so there is no licence question and no excise code in them.
ICCBased's control is the `/Alternate` DeviceRGB, which is what a renderer that
does not apply the profile draws. The profile swaps the red and blue colorants
so the two differ. MMType1 embeds an ordinary Type 1 program, because ISO 32000-2
§9.6.2.3 requires an embedded instance to be a snapshot, not a multiple master
program. That is also why its pass is not credited: excise has no MMType1 path
of its own, so its planted failure stays green and the row reads `unknown`
(`UNCREDITED_VARIANTS` in the generator, #2339).

The fixtures are in `Excise.Rendering.Tests/Differential/Conformance/Pdf20/`:
`OperatorVariantCases.cs` builds one PDF 2.0 page per variant byte by byte
(`Pdf20Fixture`, not excise's writer), and `OperatorVariantConformanceTests`
(`Kind=Oracle`) runs each through three checks:

1. **The fixture can fail.** Every case is a pair: the variant, and a control
   showing what a renderer that ignored it would draw. mutool must render them
   at least 64 apart (`CellGrid.ControlMargin`, the largest per-channel
   difference of any 10×10-pixel cell mean). For `Tr`, `J` and `j`, each value
   must also render 64 apart from every sibling value. A failure here is
   prefixed `NON-DISCRIMINATING FIXTURE:` and the generator refuses to build.
2. **The references agree.** mutool and pdftocairo within 32. Otherwise the
   case is skipped with both distances, and the row reads `unknown`: there is
   nothing to hold excise to (today: `DeviceCMYK`, `DeviceN`).
3. **excise matches.** excise within 32 of mutool. Because the control is at
   least 64 away, an excise that drew the control cannot pass.

Fonts are embedded from tracked files (Liberation Sans Bold, Inconsolata CFF,
Libertinus Serif), so the references draw the same outline and the case
measures the font machinery, not substitution. `CellGridTests` checks the
comparison itself: a one-pixel shift stays under the tolerance, a missing cap or
a wrong colour clears the margin. The generator fails if it did not pass.

An initial value (`Tr:0`, `cs:DeviceGray`, `CS:DeviceGray`) passes for an excise
that ignores the operator, and no control can change that. It is credited only
when a non-initial sibling of the same operator matches too.

Each check was shown able to fail on 2026-12-18 by routing operators to the
ignored default in `ContentOperatorRoute`. With `J j Tr sh Do` and then
`cs CS scn SCN Tf` mutated, every variant failed except those three initial
values. The first runs found three fixtures that could not fail. `J:2` and
`j:2` were preset by an ExtGState to the value under test. `cs:CalGray` used
gamma 2.2, which cancels against sRGB. And a bare CFF that Skia cannot open had
gone unchecked. The generator was checked the same way: a non-discriminating
failure, a dropped theory row, a failed comparator test, an id outside the
catalogue and an unused scope selector each stop the build.

**Operators that enumerate nothing** (`Tc`, `BT`, `h`, ...) get one probe
each, `OperatorVariantCases.Probes`, run by the same class under the same three
checks (`Operator_RendersAsTheReferenceRenderersDo`) and credited to the
operator row by `OPERATOR_PROBES` in the generator, not as variant rows. Ten
have one: `Tc` and `Tw` move glyphs; `BT` resets the text matrix between two
text objects; `ET` applies a `7 Tr` clip to the fill after it; `h` closes a
stroked triangle (a fill closes implicitly, which is why the LVYH probe could
not fail); `n` drops a square that a later `f` would otherwise fill; `d1`
makes a glyph procedure's own red give way to the page's blue; `BMC` nested in
an OFF `/OC BDC` keeps its `EMC` from ending the hidden span early; `EMC` ends
it, so what follows paints; `BI` paints a 2×2 inline image. Seven have none,
and their rows say why (`NO_RENDER_PROBE`): `MP` and `DP` have no visual
effect; `BX` and `EX` only silence unknown-operator errors, and mutool and
pdftocairo paint past an unknown operator outside `BX` anyway; `d0` declares the
coloured glyph a renderer ignoring it draws; `ri` changed no pixel of a Lab fill
in either reference, and no ICC profile is tracked; `i` is a tolerance
renderers may ignore. `ID` and `EI` reach no
renderer as operators, so no mutation isolates them; `BI`'s probe renders the
data they delimit.

**2026-12-19: each probe was shown able to fail.** Each operator was routed to
the ignored default in `ContentOperatorRoute`, in batches that keep
interacting operators apart (`BT` from `ET`, `BMC` from `EMC`). The first batch
was `Tc BT h d1 BMC`, the second `Tw ET n EMC`, the third `BI`. Every probe
went red at 188 to 255 from mutool. Its control sat 188 to 255 away and
pdftocairo 0 to 6. With `ET` ignored, `Tr:4` to `Tr:7` failed too, since their
clip applies at `ET`. With `EMC` ignored, `BMC` failed too, since its fixture
closes with one. Nothing else moved. The parse rows were already falsifiable:
the invented-operator fact, and for the inline image an `EI` that touches its
data, which the inline-image assertion rejects.

The two variants added later were planted the same way. With `ICCBased` parsed
as DeviceRGB in `PdfColorSpace`, `cs:ICCBased` and `CS:ICCBased` went red at
218 from mutool, their control 218 away and pdftocairo 1, and nothing else
moved. With `MMType1` removed from the simple-font gates in `PdfFontResolver`
and `SimpleFontEncoding`, `Tf:MMType1` stayed green: excise loads `/FontFile`
whatever the subtype, so the fixture cannot fail and is not credited.

**To cover more of the spec,** add a value to `VARIANTS` with its table, and a
case under the same id in `OperatorVariantCases.cs`: the variant, and the
control that an excise ignoring it would draw. Run the class alone with
`--filter-class '*OperatorVariantConformanceTests'`, then regenerate the table.
A new operator is the same: a `VARIANTS` entry per value it enumerates.

`exposed` is the weakest word in the table. It means excise's own object API
returned the key, with a type-compatible value, in a real document. That is
excise reporting on its own parser. It does not show that the feature is
handled. The round-trip survival tests are never evidence: excise byte-copies
unedited content streams, so they pass for invented operators
(`OperatorRoundTripScopeTests`).

**2026-12-19, the operator probes and the ICC and MMType1 fixtures on `701aa1af`.** 4,154 rows, 21 of them out of scope:

| rows | read | render | write |
|---|---|---|---|
| 3,973 object keys | 135 exposed (smoke, 10 docs; pdf20, 25 docs), 3,838 unknown | — | 3,973 unknown |
| 73 operators | 73 recognised | 61 match the reference, 3 partial (`cs`, `CS`: CMYK, DeviceN unknown; `Tf`: MMType1 uncredited), 9 unknown (`MP` `DP` `BX` `EX` `d0` `ri` `i` `ID` `EI`: no probe, reason in the row) | 73 unknown |
| 57 operator variants | — | 52 match the reference, 5 unknown | 57 unknown |
| 30 uncovered tables in scope, 21 out | 30 unknown | — | 30 unknown |

Of the key rows, 382 cite no ISO table, because they belong to Arlington helper
objects such as `ArrayOf*`. Another 122 cite a table but have no clause: §13.2
Multimedia, Tables 277–304, is missing from the wiki text.

**What this replaced, and why the numbers moved.** The registry's headline was
84.8%, then 59.3% after the round-trip audit, then 74.1%, over 282 capabilities
migrated from internal matrices. After it was deleted, the remaining
`pdf20-renderer-requirements.json` marked 91 of its 95 rows `COVERED` by hand:
73 operators and 22 one-row-per-area entries, with all of clause 11 as one row,
and `pdf20-operator-evidence.json` citing the vacuous round-trip test for every
operator. The new table has 4,076 rows. What is observed is 135 keys, 70
operators parsed (73 since 2026-12-19), 51 operators rendered against a
reference (52 before the variant rows: an operator is no longer credited for one
variant; 61 since the operator probes), and nothing written. The difference is the denominator: the old rows were our own list,
and the 3,838 key rows that no corpus document reaches are what that list
could not show.

The Arlington inventory and the table checklist are frozen inputs: the scripts
that built them were deleted on 2026-12-08 (`61ed1d2f`). Regenerating either
means restoring its script from that commit's parent.

## 2. Layers

The spec is not one thing. Arlington covers its object model and says plainly
what it does not (`MODEL_NOTES.md`): lexical rules, content streams, xref
structure and revisions, linearization, FDF, Annex L, reader behaviour.
`test-pdfs/manifests/iso32000-2-table-checklist.json` routes all 436 spec
tables to the source that must cover them. 36 are descriptive and are not
obligations, leaving 400, all of which are in the table below (331 + 6 + 21 +
35 + 3 + 4):

| layer | spec tables | oracle | have | missing |
|---|---:|---|---|---|
| Object model | 331 | Arlington, via veraPDF-Arlington | TSVs pinned; checker wired (§4); table checklist | fixture generator; writer-delta script; TSV loader with every column |
| Syntax, xref, object streams | 6 | none deterministic; `qpdf --check`, corpora | isartor 205, pdfium 331, pdf.js 685 | hand-authored fixtures for Tables 1–4 and the xref-stream layout |
| Content-stream operators | 21 | mutool and other renderers | `OperatorParseRecognitionTests` (70 operators), renderer differentials | none structural |
| Filters and image decode | (in Table 6, 8–13) | decoded bytes from an independent decoder | 25 tracked `pdf20/` image fixtures | JBIG2/JPX/CCITT have no free decoder oracle here |
| Rendering | — | mutool, pdftocairo, Ghostscript, PDFium, PDFBox | five reference renderers, one per engine; pdfium, pdf.js, poppler, altona, ghent corpora | — |
| Text extraction | — | mutool, pdftotext | `scripts/check-extraction-parity.sh` | — |
| Profiles (PDF/A, UA, X) | — | veraPDF; Matterhorn | verapdf 2,694, pdfua 428, ghent | — |
| Encryption | — | qpdf | iText fixtures 29 | — |
| Structure elements, linearization, FDF | 35 | Arlington marks these TBD | structure elements are partly covered in practice by veraPDF's PDF/UA validation and the 428 `pdfua` tagged PDFs; nothing for linearization or FDF | no Arlington-based check. Annex L is a machine-readable XLSX inside the ISO PDF, which we pin by hash and do not hold. Excise reads and writes form data and comments in FDF; encrypted FDF, scripts and page templates are out of scope. |
| Name/number-tree primitives | 3 | Arlington built-ins (`name-tree`, `number-tree`) | exercised by the object-model layer | — |
| ICC profile data, and "any object can have Metadata" | 4 | no oracle chosen | nothing | unrouted in the checklist; decide whether they are obligations (open question 1 of the #1709 handoff) |
| Robustness | — | crash/hang is its own oracle | isartor, pdfium, safedocs (planned, absent) | deterministic corpus mutation |

## 3. Arlington, and how it is used

The Arlington PDF Model is a machine-readable definition of the PDF object
model derived from ISO 32000-2:2020 and its resolved errata, published by the
PDF Association under DARPA's SafeDocs program (Apache-2.0). One TSV per
object, one row per key: type, required (possibly conditional), version
introduced and deprecated, direct or indirect, allowed values, cross-key
predicates, and the object type a value links to. 611 objects, 3,973 rows.

It is a **grammar**. It says whether a file's structure is legal. It gives no
rendered result, no expected output and no behaviour. It is used three ways:

1. **The requirements list.** Every row is a testable statement.
2. **A file validator**, through existing implementations (§4).
3. **A fixture source.** No existing tool turns the model into test files. This
   is the gap worth building into.

72% of rows (2,867) carry no predicate at all; 921 keys are plainly required;
831 have a concrete list of allowed values. The remaining 28% use 45 predicate
functions, dominated by `Eval` (761), `ArrayLength` (353), `IsPresent` (305) and
`IsRequired` (192).

## 4. Wired now

Free tools only. Nothing is copied into git; each is fetched by a tracked
script into its own contained environment.

```bash
scripts/corpus.sh fetch arlington-model verapdf-arlington   # or run the two scripts directly
scripts/run-arlington-check.sh up
scripts/run-arlington-check.sh check --profile arlington2.0 test-pdfs/pdf20 path/to/output.pdf
scripts/run-arlington-check.sh down
```

veraPDF's Arlington checker runs as a container image pinned by digest
(`verapdf/arlington` v1.30.2, GPL/MPL, so invoked over HTTP and never linked,
the same boundary as `VeraPdfReferenceValidator`). Output is one JSON report per
file plus a `summary.tsv`. It is `linux/amd64` only, so on Apple Silicon it runs
emulated: 37 small files took 21 s, an ordinary form 4–17 s once warm. The
first file after a cold `up` is slow (26 s for a 100 KB form that later took 4 s),
so do not time a single run.

**Limits, from upstream's own notes and from running it.** It does not support
six predicates (`AlwaysUnencrypted`, `FontHasLatinChars`, `Ignore`,
`IsLastInNumberFormatArray`, `IsMeaningful`, `KeyNameIsColorant`), does not check
object numbers against `/Size`, and behaves as a PDF 1.5 processor. Its parser
requires `startxref` in the last 1024 bytes and does not reconstruct a damaged
xref, so a hand-built file like Arlington's `RuleBreaker-INVALID.pdf` reports
`PARSE_FAILED`. That means "this checker could not judge it", never "invalid".

**Pick the profile that matches the file.** Validating a PDF 1.7 document
against `arlington2.0` reports every 1.x-only feature as "deprecated since PDF
2.0" (`/ProcSet` alone is hundreds of checks). For an input/output comparison
use the same profile on both sides and judge the difference.

### What running it found (2026-09-20)

- **The tracked `pdf20/` fixtures are not valid PDF 2.0.** All 32 excise-authored
  fixtures veraPDF could open (25 in `pdf20/`, 7 in `generated-regressions/`)
  fail "Entry ID in FileTrailer is required" (`/ID` is required by 2.0); the
  three real-world documents in `sample-pdfs/` do not. Some also lack `/Widths`, `/FirstChar`, `/LastChar` and `/FontDescriptor` on Type 1
  fonts, or have annotations with no appearance stream. They are minimal render
  probes, not conformance claims, but the directory name says otherwise.
- **The writer test works with existing tools.** Six real documents run through
  `excise redact` (a no-match term, so a pure save) and judged on both sides:
  **0 rules introduced**, 3–10 rules per document no longer failing (the
  deprecated `/Info` fields and XFA that the Standard profile strips). Six
  documents proves the method, not the property, and the check has not yet been
  shown able to go red on a planted violation.
- **Corpus survey, not verdict.** The read-side key observation showed the ten
  smoke documents exercise 135 of 3,973 keys (3.4%), which is the argument for
  generated fixtures over real corpora as the reader test.

### Rejected and deferred

- **Arlington's `arlington.py`** (Python, pikepdf): evaluated and not adopted.
  Its PDF mode is a key-set walker (`+` key only in the PDF, `?` key present but
  mistyped). It checks no required keys and no predicates, so it is a weaker
  subset of what veraPDF already does.
- **Arlington's `TestGrammar`** (C++ reference implementation): deferred after
  three failures. The qpdf backend segfaults at startup on every input we tried:
  macOS against qpdf 12.3.2 (crash inside `libqpdf`'s `BaseDictionary`
  constructor), and Ubuntu 24.04 against qpdf 11.x on both a well-formed document
  and RuleBreaker. Upstream's README lists the QPDF binding as still being
  finished. The working backends are PDFium and PDFix; PDFix is commercial and
  excluded. Revisit if upstream finishes the QPDF binding, or by building the
  PDFium backend against the prebuilt library already in `tools/vendor/pdfium`
  (untested). Until then RuleBreaker has no checker that can both open it and
  check predicates.
- **Commercial**: PDFix, QualityLogic's PDF 2.0 Functional Test Suite. Excluded
  by the free-tools-only rule.

## 5. Corpora

Organised well: `tests/corpora.tsv` (25 rows) is the registry and
`scripts/corpus.sh` the dispatcher (`list`, `fetch`, `du`, `verify`, `remove`).
Every registered destination must be gitignored (`verify` enforces it).

Gaps, found 2026-09-20:

- **No unified per-file index, but the pieces exist and are fragmented.** Per-file
  records today: a SHA-256 and size for six corpora (pdfjs 682, pdfua 428,
  ghent 98, poppler 81, itext 29, altona 7) in six differently named manifests;
  URL, agency, licence and SHA-256 for `federal` (12) and title and licence for
  `local-real-world` (3); an **expected render status** for 3,915 files
  (`tests/corpus-expectations*.tsv`: path, page, status, which is a ratchet and
  not a purpose note); and prose triage contracts with root cause for 3,712 pages
  (`test-pdfs/rendering-contracts/`). Per-file *purpose* is implicit: the veraPDF,
  Isartor and PDF/UA filenames encode the clause tested and the expected verdict
  (`6-2-2-t01-fail-a.pdf`), which is parseable but not parsed. There is no single
  table, the formats differ, and `smoke` and `redaction-*` have no per-file record
  beyond the download script.
- **Five directories are unregistered:** `pdf20`, `generated-regressions`,
  `sample-pdfs` (all git-tracked, 36 files, 2.9 MB), plus `redaction-adversarial`
  (generated) and `reader-bench`. The registry cannot hold tracked directories
  (`verify` requires gitignored), so the excise-owned corpus has no index at all.
- **Pinning is uneven.** `download-test-pdfs.sh` pins the veraPDF corpus to a
  commit and Isartor to its dated release, each with an archive SHA-256 that
  refuses on mismatch; both were proven byte-identical, file by file, to the
  copies the expectation manifests were generated against (#1727).
  `download-pdfium-corpus.sh` and `download-pdfjs-corpus.sh` pin a commit
  (PDFium `1125be28`, pdf.js `f2f3a7fd`) and verify the fetched files, not an
  archive, against a tracked per-file SHA-256 list (`tests/corpus-pins/`)
  before installing; both lists were proven identical to the files their
  expectations were generated against. The pdf.js corpus is a 685-file subset
  of `test/pdfs` (the old listing call was capped at 1,000 entries), and its
  `.link` files are not mirrored. Other downloaders still fetch a branch or
  `latest` (`download-pdfua-matterhorn.sh`, among others) or verify no
  digest; the per-downloader state is on #1727.
  `download-arlington-model.sh` is the pattern for revision plus tarball digest.
- **The third-party report once at `sample-pdfs/acc-global-compensation-report.pdf`
  is untracked** and its path ignored (#1731); a public-domain USGS fact sheet
  replaced it. History was not rewritten.

### What belongs in git

An excise-owned corpus should supplement the third-party ones with what they
cannot provide, and stay small and unambiguous:

| kind | in git? | why |
|---|---|---|
| Files we generate (from a script or from Arlington) | the generator and its expected results; the outputs if under ~1 MB in total | reproducible, and the generator is the source |
| Minimised regression files, one per bug | yes | authored by us, tiny, each names its issue |
| Public-domain documents under ~100 KB with clear provenance | yes, with source URL, SHA-256 and licence in a tracked manifest | otherwise fetched |
| Everything else, including all real-world documents | no. Manifest of URL, pinned revision, SHA-256, licence; fetched by script | licensing, size, and no history bloat |

## 6. Where it lives, and what is generic

**Generic core, thin excise adapter, in a top-level `conformance/` directory with
its own solution, outside `excise.sln`.** Nothing in the core knows excise exists.

| part | knows about excise? |
|---|---|
| Arlington TSV loader and predicate parser | no |
| byte-level fixture emitter and variant generator | no |
| validator adapters (veraPDF-Arlington today) | no |
| per-ISO-table report | no |
| **excise adapter** (open, expose the object model, save) | **yes, the only project referencing `Excise.Core`, through its public API** |
| the known-failures baseline and the writer-delta operation list | yes, they are excise's data |

Why generic: Arlington is implementation-neutral, no .NET implementation of it
exists (searched 2026-09-20), and the generator's independence from excise is
the property that makes it an oracle. The cost of the abstraction is one small
interface. Running the harness against a second .NET PDF library is a cheap test
that the tool is not excise-shaped. Not planned: a multi-implementation runner,
or anything generic beyond what the excise adapter needs.

Why a subdirectory: it is a separate tool with a separate dependency direction.
It also keeps the generated corpus and the harness from being mistaken for excise
tests.

**Existing conformance-related tests do not move.** They are xunit tests coupled
to excise internals (`Excise.Rendering.Tests/Differential/`, `Excise.Core.Tests/`),
and the conformance table's generator runs some of them by class and method
name; moving them churns both for no gain. `docs/CONFORMANCE.md` is the index that maps them to
layers. Download and run scripts stay in `scripts/`, per the existing convention.

## 7. To build, in order

Each item leads with what it costs and what failure it closes. Nothing below
starts until a decision in §8 is made. Tracked in milestone **P3.2**.

1. **Pin the two unpinned core downloaders** (veraPDF corpus, Isartor), and every other downloader (#1727). Small.
   Closes: baselines that silently drift when upstream `master` moves.
2. **Per-file corpus index** (`corpus.sh index`, #1728; the bulk validation run is #1733): path, SHA-256, bytes, corpus,
   licence, PDF version, producer, pages, encrypted, and the Arlington result.
   Small script, then a long emulated run (hours for ~4,800 files; a native
   veraPDF install would be far faster). Closes: not knowing which PDFs exercise
   which spec features, and the untracked owned corpus.
3. **Writer-delta script** (`arlington-delta`, #1732): run an excise operation over a set
   of inputs, validate both sides, fail on any introduced rule. Small, and mostly
   done by hand above. Closes: excise emitting non-conformant structure without
   anything noticing, the class of the PDF/UA `/Artifact` defect found by
   veraPDF in #1586. Must be shown to go red on a planted violation.
4. **The C# conformance tool** (#1734 loader, #1735 emitter, #1736 variants, #1737 predicates, #1738 excise adapter and reader harness), separate from excise (own directory and solution,
   referencing excise only through its public API behind an adapter interface):
   a loader for every TSV column, a byte-level fixture emitter that is not
   excise's writer, valid and invalid variants per row, and a reader harness.
   Start with the predicate-free 72% and add predicates by frequency. Medium.
   Closes: the reader claim, which is untested at 3.4% key coverage.
5. **Feed the conformance table (§1a) from the tool's results**: the reader
   harness's per-key verdicts replace corpus exposure as the `read` source,
   and #1732's verdicts fill the `write` column.
6. **Hand-authored syntax fixtures** for the six lexical and xref tables (#1740).

Not planned: encryption, scripts and page templates in FDF; Annex L until the XLSX is in hand (decision: #1741).

Also tracked: the `pdf20/` fixtures are not valid 2.0 (#1730); the tracked third-party report (#1731). Umbrella: #1709, milestone **P3.2**. What is already done is recorded and closed in #1743 to #1748.

**Closed, not planned** (2026-09-20, on Marc's direction, because they account for something rather than change what excise does): registering the owned fixtures (#1729), and the TestGrammar deferral (#1742, a dead end; its RCA is in §4 and in the issue, reopen criteria there). What #1729 gave up: the 36 tracked fixtures keep no per-file SHA-256 or stated purpose and `corpus.sh verify` cannot see them. That is partly recovered because the index in #1728 covers every PDF under `test-pdfs/`, tracked or not, and the licence risk it named has one known instance, tracked as #1731.

The route each ISO table belongs to, and the issue that owns its work, are recorded in the checklist data itself (`summary.tracking` in `iso32000-2-table-checklist.json`); the conformance table (§1a) carries the route of every uncovered table.

## 8. Decisions

1. (#1733) Bulk runs of a `linux/amd64` container emulated on Apple Silicon are slow.
   For the per-file index, keep the container, or fetch veraPDF's native
   installer zip (GPG-signed, needs the Homebrew JDK)?
2. Where does the generated-fixture corpus live once it exists: tracked if under
   1 MB, regenerated otherwise?
