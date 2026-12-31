# Redaction rules

Read this before changing redaction code. `CLAUDE.md` has the short version.

## Redaction removes content

A redaction removes the glyphs, graphics and images from the PDF structure. The black box is only
the visual confirmation. Text that a person can no longer see but a tool can still extract is a
security failure.

Removal is necessary, not sufficient. The positions of the text that remains leak too: the default keeps
the layout, so the removed text's width can be measured from the gap, and small shifts on the letters
that remain are kept in every mode but Maximum, which evens them out.
`docs/REDACTION_BASELINE.md` lists the published attacks, what the engine does about each, and the measurement. Never describe glyph removal alone as complete.

- Keep the pipeline: parse, filter, rebuild, replace, draw. Never replace it with drawing a box.
- Select by real bounding-box intersection, not by an operator's start position.
- Keep text outside the area, and keep the `Tf` state that later text needs.
- Do not simplify bounding-box calculations, and do not weaken or remove a redaction test.

## Content types that must be reached

Removal applies to **every** way content can land in the redaction area, not just top-level page text:

| Content type | How it is handled | Source |
|--------------|-------------------|--------|
| Page text (`Tj`/`TJ`/`'`/`"`) | Glyph-level removal | `GlyphRemover` |
| Named image XObjects (`Do` → `/Image`) | Blank the samples under the area, in the image and in its mask; drop the `Do` when that can't be done (JPEG 2000, unknown color spaces) or the area covers it. An image with a mask also goes whole for a redacted word | `ImageRedactor` |
| **Inline images (`BI…ID…EI`)** | Drop the operator incl. embedded bytes (#354). Under a part of a marked area it becomes an image XObject without that part | `ImageRedactor` |
| **Form XObjects (`Do` → `/Form`)** | Flatten-then-redact (#355) | `FormXObjectFlattener` |
| **Underline, box or highlight sized to a redacted word**, drawn or annotated | Removed with the word under every width policy, the keep-layout default included: beside a closed gap it states the width, and under a keep-layout box an underline below it or an annotation drawn on top of it does. Only a decoration sized to the word and on its line; one under a neighbouring word, spanning more, or above or below is kept (#1753). A removed annotation's Popup and its structure-tree `/OBJR` go too (#2045) | `WordDecorationRemover`, `InteractiveRedactionScrubber` |
| **Embedded files, every route** | Removed by default on every entry point; kept only on request, then redacted or reported (#1572) | `AttachmentCarrierScrubber` |
| **XFA form (`/AcroForm /XFA`)** | Removed whole on any redaction (#1547, #1574) | `XfaFormRedaction.Remove` |
| **JavaScript, `/Launch`, `/SubmitForm`, `/ImportData`, `/GoToR`, `/GoToE`** | Removed whole by the output profile, found by walking the reachable graph (#1586, #1581) | `RedactionFeatureStripper` |
| **`/PieceInfo`, page `/Thumb`, hidden-annotation `/AP`, OFF optional-content layers, XObjects no content stream draws (#1868, #1872, #1873), `/Info` + XMP, metadata inside JPEG and JPEG 2000 images (#1689, #2610)** | Removed whole by the output profile (#1586, #1583) | `RedactionFeatureStripper` |
| **Strings in a content stream no operator draws** (a stray operand, one an operator does not take, operands ended by a keyword that is no operator or by the end of the stream), and comments, dead names and unknown keywords | Term masked in place by the term scrub; the operand keeps its slot and type (#2256). A comment or unknown keyword holding the term is dropped, the keyword with its operands (#2257). Any term still in a stream's bytes afterwards (a resource name, a tag, a number) is reported, never reported clean | `UnexecutedOperandScrubber` |

**Inline images (#354):** the parser now retains the binary data on
`ContentOperator.InlineImageData` and `ContentStreamWriter` re-emits valid
`BI <params> ID <data> EI`. Never re-break this round-trip — if the writer
drops the bytes, every redaction silently corrupts inline images.

**Form XObjects (#355) — flatten-then-redact contract:** `RedactArea` inlines
each overlapping Form XObject into the page content stream (wrapped
`q · Matrix cm · BBox re W n · …form ops… · Q`, with the form's resources
merged into the page and collision-renamed), then runs the text/image passes
on the now-flat stream. **Crucial:** after inlining it also *prunes* the
orphaned form objects (`FormXObjectFlattener.PruneInlinedForms`). The writer
writes only the objects reachable from the Catalog and Info
(`PdfDocumentSaveLifecycle.BuildReachableObjectSnapshot`), so a form object
stays in the file exactly as long as something references it. The prune drops
the page's `/XObject` entry for each inlined form no surviving `Do` invokes;
that is what makes the original unreachable and keeps its text out of the
output. Skip it and the form stays reachable and leaks the very text you just
removed — the prune is a security requirement, not an optimization. A form still referenced
by another page is left intact (its content legitimately remains there).

> ⚠️ If you add a new way for content to reach a page (a new XObject kind, a
> pattern, a soft mask), make sure the redaction passes reach into it too, or
> it becomes a cover-don't-remove leak.

## When a scrub cannot work, remove it and say so (#1586)

Some carriers cannot be made safe by cutting the term out, for structural
reasons rather than unfinished work. The **output profile** removes those
WHOLE, on every entry point, and every removal is in the report.

| Carrier | Why a term scrub cannot work |
|---|---|
| JavaScript | can COMPUTE the string (`"Zan" + "zibar"`); no substring match finds it |
| `/Launch` & friends | the external name IS the leak, and a stripped filename reveals its own length and shape |
| `/PieceInfo` | a producer's private dictionary with no schema — nothing to parse |
| page `/Thumb` | a rendered picture of the page BEFORE the redaction; nothing regenerates it |
| OFF optional-content layers, hidden-annotation `/AP` | invisible to the reviewer, readable by every tool |
| `/Info`, XMP | §14.3.3 and XMP both admit ARBITRARY keys/schemas, so a targeted scrub must know names a producer is free to invent |

The same reason applies to a value with a fixed syntax: what is left of
`irs.gov/your-account`, `applicant_name_1` or a JSON key shows which word was
cut out. By default link addresses, internal names, scripts that are kept, and
entries in kept data files go whole when they hold the term
(`CarrierScrubPolicy.Default`, `FormNameScrubber`, `StructureNameScrubber`, `AttachedEntries`), and
`WholeValueRows` lists them in the report by place, never by value. Sentences,
such as bookmark titles, tooltips and comments, lose only the term.

Five rules that are load-bearing, each from a measured defect:

1. **Walk the reachable object graph; never enumerate locations.** The old
   `ScrubJavaScript` knew about the document name tree, `/OpenAction` and the
   catalog `/AA`. #1581 was four leaks in the places it did not know about,
   including `/JS` stored as a **stream**. Prune the `/Next` chain of each
   SURVIVING action too: a kept `/GoTo` whose `/Next` is a script still runs it.
2. **Report every removal.** These happen with NO term match, so the report is
   the only thing between a removal and "the tool mangled my document"
   (`RedactionReport.Removals`). Maximum additionally reports
   `AccessibilityAndInteractivityRemoved` — destroying accessibility silently
   is the same class of failure as a carrier that silently keeps a term.
3. **A removal a caller opted out of must not happen anyway.**
   `RemoveHiddenLayerContent` is gated on `IncludeHiddenLayers`, because
   deleting the layers a caller asked you not to touch is worse than either
   answer alone. And removing a `/GoToE` action orphans the embedded file it
   targets, so under `KeepAttachments` that filespec is re-anchored and
   reported rather than silently lost. The same is true of a `FileAttachment`,
   `Sound` or `Movie` annotation, which Maximum removes as markup: the
   annotation IS the only reference to the file, so the filespec is re-anchored
   on the catalog `/AF`. A `Sound` clip is a bare stream with no filespec to
   re-anchor, so that annotation is kept instead.
4. **A removal pass must reach as deep as its report claims.** The hidden-layer
   pass walked only the page content stream, so a hidden `/OC` span inside a
   *visible* form XObject survived while the report said hidden spans were
   removed. When a pass and its report disagree about scope, the report is the
   defect. Recurse, or narrow what the row says — never leave the gap unstated.
5. **When a carrier CANNOT be checked, say so — do not infer.** An `/Alt` that
   describes an image an AREA redaction blacked out has no `/MCID` link to
   match on and no removed TEXT to compare against, so neither structure-tree
   pass can reach it. The answer is a `CarrierResult` refusal that turns
   `IsCleanSuccess` false (Standard) and a reported whole-value removal
   (Maximum) — not a guess in either direction. Stripping every `/Alt` near a
   redaction would delete correct descriptions, and an `/Alt` is all a blind
   reader gets.

⚠️ **Our own enumerators are not evidence that a file was KEPT.** Measured
while wiring the annotation salvage above: `RedactedCopySafetyPolicy` reported
6 attachments whether or not the salvage ran, because the writer keeps every
object and the evaluator finds the orphaned filespec by object scan. pdfdetach
said the file was unreachable. Assert the ANCHOR, and check reachability with a
tool that is not excise.

⚠️ **The engine reads the FLAGS, never `RedactionOptions.Profile`.** The enum is
a label for the report. Anything that rebuilds `CarrierScrubPolicy` from
`CarrierScrubPolicy.Default` silently undoes most of Maximum — two front ends
did exactly that while #1586 was being wired.

⚠️ **The covering box is `/Artifact`-marked content** (§14.8.2.2), and that is
a security-adjacent FIX rather than polish: an untagged filled rectangle on a
tagged page fails PDF/UA-1 clause 7.1, so every excise redaction of a tagged
PDF produced a non-conformant file, silently, until #1586's veraPDF gate found
it. Do not unwrap it.

A Form XObject is a stream, so it can never sit inside a compressed object stream (ISO 32000-1
§7.5.7, #1097). The flatten and prune passes therefore reach every form.

## Where the code is

| File | Role |
|---|---|
| `Excise.Redaction/PdfDocumentRedactionExtensions.cs` | `RedactText`, the document entry point |
| `Excise.Content/Text/Search/SearchablePage.cs`, `PageLines.cs`, `PageSearchText.cs` | The one search for a term on a page, over its line model. Find uses it too, through `PageFind.cs` |
| `Excise.Content/Text/WordSpaces.cs`, `Excise.Content/Text/Search/WordSpacing.cs` | Where a word ends without a space, and the other spacings a term is searched in besides |
| `Excise.Content/Text/Search/PageTermSearch.cs` | That search as the letters to remove, and what a line break hides from it |
| `Excise.Redaction/Glyphs/RedactionBoxes.cs` | The area that removes a line of a match, and the box drawn over it |
| `Excise.Redaction/PdfPageRedactionExtensions.cs` | `RedactArea*`, the page entry points, and their report |
| `Excise.Redaction/ReportRows.cs` | The report rows that redaction by term, by area and the check of the copy share |
| `Excise.Redaction/Matching/` | Finds the matches for a review (`TextMatchFinder.cs`) and follows those the reviewer keeps (`ReviewedRedaction.cs`) |
| `Excise.Redaction/PageAreaRedaction.cs` | The steps that remove a list of areas from a page, for marks and for terms |
| `Excise.Redaction/Drawings/AreaDrawingRemover.cs`, `AreaPath.cs` | Lines, shapes and shadings in a marked area or under a removed word: cut, or reported when they can't be |
| `Excise.Redaction/Glyphs/GlyphRemover.cs` | The glyph pass, in the three steps below |
| `Excise.Redaction/Glyphs/GlyphSelection.cs`, `TextObjectRange.cs`, `LetterFinder.cs` | Choose the glyphs that go |
| `Excise.Redaction/Glyphs/WidthClosureLedger.cs`, `TextPen.cs` | Plan and place the text that stays when a width policy closes gaps |
| `Excise.Redaction/Glyphs/TextObjectWriter.cs`, `OperandGlyphSplitter.cs`, `OperationReconstructor.cs` | Write the text operators without the removed glyphs |
| `Excise.Redaction/AttachedFiles/AttachmentCarrierScrubber.cs`, `KeptAttachmentRedactor.cs` | The attachments a redaction keeps: decide what each kind of file loses, then write it |
| `Excise.Redaction/Fields/InteractiveRedactionScrubber.cs` | Form fields and annotations under a redaction, which are not in the page's content |
| `Excise.Redaction/Fields/FormFieldScrubber.cs`, `TermFieldCut.cs`, `WholeFieldCut.cs` | Select the fields, and cut a term or everything from each by its type |
| `Excise.Redaction/Fields/WidgetAppearanceCut.cs` | Cut a term from what a field's widgets draw |
| `Excise.Content/ContentStreamParser.cs`, `ContentStreamWriter.cs` | Read operators with bounds and write them back, both on `ContentStreamWalker` |
| `Excise.Content/Text/TextExtractor.cs` | The letters and positions that matching depends on |
| `Excise.App/Services/RedactionService.cs` | GUI orchestration only |

Tests are in `Excise.Redaction.Tests/`, `Excise.HiddenContent.Tests/`, `Excise.Unredact.Tests/` and
`Excise.Rendering.Tests/Differential/`. Run them only when Marc asks, and say when a redaction change
is untested.

## What a leak test asserts

Check that the text was there before, that it is gone after, and that unredacted text is still there.
`ExtractAllText` alone is not proof, because excise cannot be its own oracle. Also assert one of:

```csharp
SavedPdfLeakScanner.FindTerm(savedBytes, "SECRET").Should().BeEmpty();     // decompresses streams
MutoolTextExtractor.ExtractPage(path, page).Should().NotContain("SECRET"); // independent tool
InkFractionIn(after, box).Should().BeLessThan(0.001);                      // independent renderer
```
