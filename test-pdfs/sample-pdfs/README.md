# Sample PDFs for Redaction Testing

This directory contains real-world PDFs that demonstrate various text storage patterns and edge cases for redaction testing.

## PDF Inventory

### birth-certificate-request-scrambled.pdf

**Source**: Public government form
**Issues Demonstrated**:
- Letters encoded out of reading order in content stream
- CharacterMatcher shows scrambled candidates like `"R PLEEQAUSEES TPR FIONRT..."`
- Requires sorting by position to reconstruct reading order

**Test Cases**:
- Redact "FIRST" - single word
- Redact "MAKING" - word within larger phrase
- Redact "DO" - short word
- Redact "(optional)" - word with punctuation

**Known Behavior**:
- PdfPig text selection works correctly
- Current redaction has matching failures due to letter ordering

---

### usgs-fs-2020-3001-north-slope-oil-gas-assessment.pdf

**Source**: U.S. Geological Survey Fact Sheet 2020–3001, *Assessment of Undiscovered Oil and Gas Resources in the Central North Slope of Alaska, 2020*, <https://pubs.usgs.gov/fs/2020/3001/fs20203001.pdf> (doi:10.3133/fs20203001). SHA-256 `025940c0e214ac4a5b9746a258d2288683fbe11de0091a86fdee0c58cef54c66`, 1,316,547 bytes, fetched 2026-12-18.
**Licence**: public domain, as a work of the U.S. Government (17 U.S.C. §105). The fact sheet carries no copyright notice or third-party photo or map credit. Its base map is credited to the National Park Service. Figure 2 is "modified from" Bird and Houseknecht (2011, Geological Society of London Memoir 35) and Houseknecht (2019a, Elsevier). It is a USGS redrawing, but that rests on the fact sheet's own attribution and was not checked further.
**Replaces**: `acc-global-compensation-report.pdf`, a third-party report that was untracked and whose path is ignored (#1731).
**Issues Demonstrated**:
- Adobe InDesign 14.0 (Windows) through Adobe PDF Library 15.0, PDF 1.6, tagged (structure tree with marked content)
- 13 transparency groups, 11 Form XObjects, soft masks, vector map and cross-section artwork, and images
- Kerned `TJ` arrays in simple fonts, plus hex-string runs in Identity-H CID fonts

**Test Cases**:
- `StructElementMcidTextMapTests`: the checked-in tagged fixture
- `GraphicsSyntaxContentVerificationTests`: header version, page count and FlateDecode content against qpdf (marker "Introduction", a literal `Tj` on page 1)
- Extraction parity (`tests/extraction-parity`), the rendering contract under `test-pdfs/rendering-contracts/sample-pdfs/`, and the `usgs-fact-sheet-cover` reference-performance fixture

**Known Behavior**:
- All 4 pages render PASS against mutool, pdftocairo, Ghostscript, PDFBox and PDFium (2026-12-18, 150 dpi)
- Extraction matches mutool on every page (100% coverage and similarity)
- Advance parity measures no page of it. excise and mutool glyph X agree to 0.01 pt in content order, but that test sorts all of a page's glyphs by X across lines, and on these two-column pages it matches 25–57% of glyphs, below its 60% alignment threshold

---

## Adding New Test PDFs

When adding a new problematic PDF:

1. Copy the PDF to this directory with a descriptive name
2. Add an entry to this README documenting:
   - Source (anonymized if needed)
   - Issues demonstrated
   - Specific test cases
   - Known behavior with current implementation
3. Add corresponding test cases in `RealWorldPdfTests.cs`

## PDF Characteristics Checklist

For each PDF, document:

- [ ] Text operator types used (Tj, TJ, ', ")
- [ ] Positioning operators used (Tm, Td, TD, T*)
- [ ] Font encoding type
- [ ] Whether letters are in reading order
- [ ] Presence of Form XObjects with text
- [ ] Any other unusual characteristics
