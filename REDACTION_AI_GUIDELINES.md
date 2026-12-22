# Redaction Implementation Guidelines for AI Coding Assistants

**CRITICAL: READ THIS ENTIRE DOCUMENT BEFORE MODIFYING ANY REDACTION CODE**

## ⚠️ ABSOLUTE REQUIREMENTS

### 1. GLYPH-LEVEL REMOVAL IS MANDATORY

This project implements **TRUE content-level redaction** that removes text glyphs from the PDF structure. This is NOT negotiable.

**NEVER:**
- Replace glyph removal with visual-only redaction (just drawing black boxes)
- Simplify the redaction by removing content stream parsing
- Skip rebuilding the content stream after filtering
- Assume visual covering is sufficient for security

**ALWAYS:**
- Parse the PDF content stream to identify text operations
- Filter out text operations that intersect with redaction areas
- Rebuild the content stream WITHOUT the removed operations
- THEN draw the visual black box as confirmation

### 2. DEFINITION OF CORRECT REDACTION

Correct redaction means:
```
1. Text is REMOVED from PDF content stream
2. Text extraction tools (pdftotext, mutool, copy-paste) return empty/missing text
3. Black box provides visual confirmation (secondary)
```

Incorrect redaction (NEVER DO THIS):
```
1. Draw black box over text
2. Text still exists in PDF structure
3. Text can be extracted/copied ← SECURITY VULNERABILITY
```

### 3. WHAT "VISIBLY BLOCKED" MEANS

Text should be redacted when it is **visibly blocked** by:
- A black redaction box drawn by the user
- Any opaque shape that covers the text
- Overlapping visual elements that obscure the text

The key principle: **If a human can't see the text due to visual blocking, remove it from the PDF structure.**

### 4. CONTENT TYPES THAT MUST BE REACHED

Removal applies to **every** way content can land in the redaction area, not just top-level page text:

| Content type | How it is handled | Source |
|--------------|-------------------|--------|
| Page text (`Tj`/`TJ`/`'`/`"`) | Glyph-level removal | `GlyphRemover` |
| Named image XObjects (`Do` → `/Image`) | Drop the `Do` | `ImageRedactor` |
| **Inline images (`BI…ID…EI`)** | Drop the whole operator incl. embedded bytes (#354) | `ImageRedactor` |
| **Form XObjects (`Do` → `/Form`)** | Flatten-then-redact (#355) | `FormXObjectFlattener` |
| **Underline, box or highlight sized to a redacted word**, drawn or annotated | Removed with the word under every width policy, the keep-layout default included: beside a closed gap it states the width, and under a keep-layout box an underline below it or an annotation drawn on top of it does. Only a decoration sized to the word and on its line; one under a neighbouring word, spanning more, or above or below is kept (#1753). A removed annotation's Popup and its structure-tree `/OBJR` go too (#2045) | `WordDecorationRemover`, `InteractiveRedactionScrubber` |
| **Embedded files, every route** | Removed by default on every entry point; kept only on request, then redacted or reported (#1572) | `AttachmentCarrierScrubber` |
| **XFA form (`/AcroForm /XFA`)** | Removed whole on any redaction (#1547, #1574) | `PdfXfaLayout.RemoveXfaFormForRedaction` |
| **JavaScript, `/Launch`, `/SubmitForm`, `/ImportData`, `/GoToR`, `/GoToE`** | Removed whole by the output profile, found by walking the reachable graph (#1586, #1581) | `RedactionFeatureStripper` |
| **`/PieceInfo`, page `/Thumb`, hidden-annotation `/AP`, OFF optional-content layers, XObjects no content stream draws (#1868, #1872, #1873), `/Info` + XMP** | Removed whole by the output profile (#1586, #1583) | `RedactionFeatureStripper` |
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

### 5. WHEN A SCRUB CANNOT WORK, REMOVE — AND SAY SO (#1586)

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

Three rules that are load-bearing, each from a measured defect:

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

Not a limitation (corrected #1097): a Form XObject **cannot** live inside a
compressed object stream. ISO 32000-1 §7.5.7 forbids stream objects in an
`/ObjStm` — and a Form XObject is a stream object (it has `/Length` and a
`stream`…`endstream` body). So a form is *always* an ordinary indirect object,
and the flatten/prune passes reach it. The earlier note here claimed the
opposite ObjStm case was an unpruned leak; that case cannot occur, so the note
described a mental model of a reachability gap that does not exist. Only a
form's *dictionary-adjacent* metadata (never its stream) could sit in an ObjStm,
and that carries no page content to leak.

---

## Critical Files - DO NOT SIMPLIFY

These files contain the core glyph removal logic. **DO NOT** replace their functionality with simpler visual-only solutions:

### 1. `Excise.Core/Redaction/PdfPageRedactionExtensions.cs` and `PdfDocumentRedactionExtensions.cs`

`RedactAreasInternal` (page) and `RedactText` (document) run the pipeline:

```csharp
// Step 1: Parse content stream -> List<ContentOperator> (with source spans)
var content = page.GetContentStream(trackSourceSpans: true);

// Step 2: Flatten overlapping forms, scrub marked-content carriers, then
// filter operations intersecting the area (GlyphRemover / LetterFinder)
working = remover.ProcessOperations(working, letters, glyphAreas, strategy);

// Step 3: Image pass (ImageRedactor), then rebuild the stream WITHOUT the removed operations
// Step 4: Replace page content
page.SetContentStream(new ContentStream(working) { SourceBytes = content.SourceBytes, ... });
```

**WHY THIS MATTERS:** This is the actual glyph removal. Without it, text is just hidden, not removed. `Excise.App/Services/RedactionService.cs` only orchestrates these calls.

### 2. `Excise.Core/Redaction/GlyphRemover.cs`, `LetterFinder.cs`, `OperationReconstructor.cs`

Select the letters inside the area and rebuild the surviving text operators (including their `Tf` state).

**DO NOT** remove or simplify the text operation handling.

### 3. `Excise.Core/Content/ContentStreamParser.cs` and `ContentStreamWriter.cs`

Parse content streams into operators with bounding boxes, and write the filtered operators back byte-preservingly. Both sit on `ContentStreamWalker`, the one content-stream state machine.

**DO NOT** remove or simplify - this is essential for glyph removal.

### 4. `Excise.Core/Text/TextExtractor.cs`

Produces the letters (with positions) the matcher and `LetterFinder` select from. Accuracy of the bounding boxes is critical.

**DO NOT** simplify bounding box calculations.

---

## Required Tests for Glyph Removal

### MUST-PASS Tests

These tests verify actual glyph removal. If ANY of these fail, the redaction is broken:

#### Test 1: Text Extraction After Redaction
```csharp
[Fact]
public void RedactText_ShouldRemoveFromPdfStructure()
{
    // Create PDF with known text
    CreatePdfWithText("CONFIDENTIAL");

    // Verify text exists
    var textBefore = ExtractText(pdf);
    textBefore.Should().Contain("CONFIDENTIAL");

    // Apply redaction over text
    RedactArea(page, textBoundingBox);

    // CRITICAL: Text must be ABSENT after redaction
    var textAfter = ExtractText(pdf);
    textAfter.Should().NotContain("CONFIDENTIAL",
        "Glyph must be REMOVED from PDF structure, not just visually hidden");
}
```

#### Test 2: Selective Removal
```csharp
[Fact]
public void RedactText_ShouldPreserveUnredactedText()
{
    // Create PDF with multiple text items
    CreatePdfWithText("REDACT-ME", "KEEP-ME");

    // Redact only first item
    RedactArea(page, firstTextBox);

    // CRITICAL: Only targeted text removed
    var textAfter = ExtractText(pdf);
    textAfter.Should().NotContain("REDACT-ME");  // Removed
    textAfter.Should().Contain("KEEP-ME");       // Preserved
}
```

#### Test 3: Content Stream Modification
```csharp
[Fact]
public void RedactText_ShouldModifyContentStream()
{
    // Get content stream before
    var contentBefore = GetContentStream(page);

    // Apply redaction
    RedactArea(page, textArea);

    // Content stream MUST be different
    var contentAfter = GetContentStream(page);
    contentAfter.Should().NotEqual(contentBefore,
        "Content stream must be modified for glyph removal");
}
```

#### Test 4: Independent Verification
```csharp
[Fact]
public void RedactText_ShouldPassIndependentVerification()
{
    // Apply redaction
    RedactArea(page, textArea);
    SavePdf(path);

    // Use DIFFERENT library (mutool, via MutoolTextExtractor) to verify
    using var verifier = PdfDocument.Open(path);
    var text = verifier.GetPages().First().Text;

    text.Should().NotContain("REDACTED-TEXT",
        "Independent PDF library must confirm glyph removal");
}
```

### Test File Locations

```
Excise.Core.Tests/Text/Segmentation/   <- GlyphRemoverTests, OperationReconstructorTests, *RedactionLeakTests
Excise.Core.Tests/Redaction/           <- redaction entry-point tests
Excise.Rendering.Tests/Differential/   <- tests against independent renderers and text extractors
```

### Running Critical Tests

Run these when Marc asks, not before every commit or push.

```bash
# Run ALL redaction tests (must all pass)
dotnet test --solution excise.sln --filter-method "*Redaction*" --ignore-exit-code 8

# Run with verbose output to see glyph removal logs
dotnet test --solution excise.sln --filter-method "*Redaction*" --ignore-exit-code 8 --output Detailed
```

---

## Common Mistakes to AVOID

### ❌ Mistake 1: Visual-Only Redaction
```csharp
// WRONG - This just draws a black box, text is still extractable
public void RedactArea(PdfPage page, Rect area)
{
    using var gfx = XGraphics.FromPdfPage(page);
    gfx.DrawRectangle(XBrushes.Black, area);  // ← INSECURE
}
```

### ❌ Mistake 2: Removing Content Parsing
```csharp
// WRONG - Removing the parser breaks glyph removal
public void RedactArea(PdfPage page, Rect area)
{
    // "Simplified" version without parsing
    DrawBlackRectangle(page, area);  // ← INSECURE
}
```

### ❌ Mistake 3: Not Rebuilding Content Stream
```csharp
// WRONG - Must rebuild content stream after filtering
var filtered = operations.Where(op => !op.IntersectsWith(area));
// Missing: BuildContentStream(filtered) and ReplacePageContent()
DrawBlackRectangle(page, area);  // ← Glyphs still in PDF
```

### ❌ Mistake 4: Using Wrong Intersection Logic
```csharp
// WRONG - Must check actual bounding box intersection
if (operation.Position == area.TopLeft)  // ← Too restrictive
{
    // Miss operations that overlap but don't start at same point
}
```

### ✅ Correct Implementation
```csharp
public void RedactArea(PdfPage page, Rect area)
{
    // 1. Parse content stream
    var operations = _parser.ParseContentStream(page);

    // 2. Filter operations
    var filtered = operations.Where(op => !op.IntersectsWith(area)).ToList();

    // 3. Rebuild content stream
    var newContent = _builder.BuildContentStream(filtered);

    // 4. Replace page content (GLYPH REMOVAL HAPPENS HERE)
    ReplacePageContent(page, newContent);

    // 5. Draw visual confirmation
    DrawBlackRectangle(page, area);
}
```

---

## How to Verify Glyph Removal

### Method 1: Run the Test Suite
```bash
cd Excise.App.Tests
dotnet test --solution excise.sln --filter-method "*Redaction*" --ignore-exit-code 8
```

All tests MUST pass. If any fail, glyph removal is broken.

### Method 2: Manual Text Extraction
```bash
# Using pdftotext (Linux)
pdftotext redacted.pdf output.txt
grep "REDACTED_TEXT" output.txt  # Should return nothing
```

### Method 3: PDF Editor Test
1. Open redacted PDF in Adobe Acrobat/other viewer
2. Try to select text under black box → Nothing selectable
3. Use Find (Ctrl+F) → Text not found
4. Try copy-paste → No text copied

### Method 4: Code Verification
```csharp
using var doc = PdfDocument.Open("redacted.pdf");
var text = doc.GetPages().First().Text;
Assert.DoesNotContain("REDACTED_TEXT", text);
```

---

## Regression Prevention Checklist

When Marc asks for redaction testing, check:

- [ ] **All redaction tests pass**: `dotnet test --solution excise.sln --filter-method "*Redaction*" --ignore-exit-code 8`
- [ ] **Verify text extraction fails for redacted content**
- [ ] **Confirm content stream is modified (not just black box added)**
- [ ] **Check that unredacted content is preserved**
- [ ] **Test with independent tool (mutool or SavedPdfLeakScanner)**

### Required Test Coverage

| Test | Purpose | Must Pass |
|------|---------|-----------|
| `GeneratePDF_ApplyBlackBox_VerifyContentRemoval` | Core glyph removal | ✅ YES |
| `RedactMappedContent_ShouldRemoveOnlyTargetedItems` | Selective removal | ✅ YES |
| `RedactRandomAreas_ShouldOnlyRemoveIntersectingContent` | Intersection accuracy | ✅ YES |
| `RedactComplexDocument_ShouldRemoveSensitiveDataOnly` | Real-world scenario | ✅ YES |
| `RedactText_ShouldModifyContentStream` | Structure modification | ✅ YES |

---

## When Modifying Redaction Code

### Acceptable Modifications
- Improving bounding box accuracy
- Adding support for more PDF operators
- Optimizing performance without changing behavior
- Adding more comprehensive tests
- Improving logging/debugging

### UNACCEPTABLE Modifications
- Removing content stream parsing
- Removing content stream rebuilding
- Replacing glyph removal with visual-only
- Simplifying intersection detection to be less accurate
- Removing or weakening tests

### Before/After Test Pattern

A redaction test asserts both sides:

```csharp
// Before modification
var textBefore = ExtractText(pdf);
Assert.Contains("SECRET", textBefore);

// Apply redaction
RedactArea(page, area);

// After modification - this MUST change
var textAfter = ExtractText(pdf);
Assert.DoesNotContain("SECRET", textAfter);
```

---

## Summary for AI Coding Assistants

When working on this codebase:

1. **UNDERSTAND** that redaction means glyph removal from PDF structure
2. **NEVER** simplify redaction to visual-only (drawing black boxes)
3. **ALWAYS** maintain: parse → filter → rebuild → replace → draw
4. **RUN** redaction tests only when Marc asks, and say when a change is untested
5. **VERIFY** with independent tools (pdftotext, mutool)
6. **PRESERVE** working glyph removal code - do not "improve" by simplifying
7. **WRITE** tests that redacted text cannot be extracted after redaction

**The goal is SECURITY, not simplicity. Visual-only redaction is a security vulnerability.**

---

## Quick Reference

### File Locations
```
Excise.Core/Redaction/PdfDocumentRedactionExtensions.cs  <- RedactText (document entry point)
Excise.Core/Redaction/PdfPageRedactionExtensions.cs      <- RedactArea* (page entry points)
Excise.Core/Redaction/GlyphRemover.cs, LetterFinder.cs, OperationReconstructor.cs
Excise.Core/Content/ContentStreamParser.cs, ContentStreamWriter.cs, ContentStreamWalker.cs
Excise.App/Services/RedactionService.cs                  <- GUI orchestration only
```

### Test Locations
```
Excise.Core.Tests/Text/Segmentation/GlyphRemoverTests.cs
Excise.Core.Tests/Text/Segmentation/OperationReconstructorTests.cs
Excise.Core.Tests/Text/Segmentation/*RedactionLeakTests.cs
Excise.Rendering.Tests/Differential/
```

### Commands
```bash
# Build
dotnet build

# Run tests
dotnet test --solution excise.sln --filter-method "*Redaction*" --ignore-exit-code 8

# Run demo
dotnet run --project Excise.App.Demo
```

### Key Assertion
```csharp
// This is the core assertion - if this fails, redaction is broken
var textAfter = PdfTestHelpers.ExtractAllText(redactedPdf);
textAfter.Should().NotContain("REDACTED_TEXT",
    "Text must be REMOVED from PDF structure, not just hidden");
```
