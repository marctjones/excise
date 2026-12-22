# Generated PDFs and hard pages (#2198 step 3, #2333), 2026-12-22

Scanned at `843e26a2` against mutool, pdftocairo, Ghostscript, PDFBox, PDFium and Apple's renderer.

## The same texts from seven tools

`containers/corpus-generator` makes 59 PDFs: nine texts through pdfLaTeX, XeLaTeX, LuaLaTeX,
LibreOffice, Typst, WeasyPrint and Ghostscript's ps2pdf (pdfLaTeX for the English ones only), a slide
deck and a ledger. Six of the texts are the Universal Declaration of Human Rights in Arabic, Hebrew,
Hindi, Chinese, Japanese and Korean.

**Drawing: 168 of 168 sampled pages PASS**, none flagged. The largest differences are pdfLaTeX's Type 1
fonts and LibreOffice's Chinese and Japanese ones, whose strokes Excise draws a little bolder at
96 DPI. The two pages looked at have the right letters in the right places.

**Text**, compared with pdftotext and, where they differed, mutool:

| Finding | Tool | |
|---|---|---|
| Hindi words are read wrongly, and some Hebrew punctuation | LibreOffice, Typst, LuaLaTeX | #2607 |
| Hebrew and Arabic lines repeat many times over | WeasyPrint | The file says so: one letter's `/ToUnicode` entry holds a whole line. mutool repeats them too |
| Stray symbols for Chinese, Japanese and Korean | ps2pdf | The file does not say what these letters are. pdftotext leaves them out |

A few Arabic vowel marks from LibreOffice and Typst are also read as other letters. The remaining texts
agree with pdftotext, apart from line-end hyphens it leaves out and a few letters it cannot read.

## Hard pages, with Apple's renderer

`test-pdfs/manifests/hard-pages.tsv` lists 16 pages that have caused drawing defects or are the
heaviest to draw. **15 PASS.** The numbers are the share of pixels that differ.

| Page | Excise and nearest reference | Excise and Apple | References among themselves (mean) |
|---|--:|--:|--:|
| Altona technical 2, p1 | 2.6% | 10.0% | 6.8% |
| Altona one patch per page, p5 | 0.3% | 1.3% | 2.1% |
| Altona one patch per page, p7 | 5.4% | 8.1% | 12.5% |
| plans-x20, p1 | 3.0% | 5.5% | 2.9% |
| IRS 1040 instructions, p1 | 0.1% | 1.3% | 1.2% |
| bug_2034, p1 | 0.0% | 0.0% | 0.0% |
| issue19517, p1 | 0.0% | 0.1% | 60.0% (pdftocairo and PDFBox differ everywhere) |
| bug1721218, p1 | 0.0% | 0.0% | 0.0% |
| bug1703683, p1 | 0.0% | 0.0% | 0.1% |
| GWG030, p1 | 3.8% | 14.1% | 8.4% |
| freeculture, p1 | 0.2% | 0.2% | 2.9% |
| safedocs 0002177, p1 | 0.0% | 2.2% | 2.0% |
| safedocs 0017129, p7 | 0.0% | 0.1% | 0.4% |
| safedocs 0042374, p1 | 0.0% | 0.1% | 0.4% |
| govdocs1 000142, p1 | 0.0% | 2.1% | 9.7% |
| govdocs1 000142, p4 | 0.0% | 3.2% | 7.5% |

GWG030 is the page that does not pass. It is an overprint test on which only mutool simulates
overprint, and Excise's result is the one its ReadMe calls correct; its contract already says so.
The five pages from files that earlier scans flagged now pass.

pdf.js and Acrobat were left out: Marc chose Apple's renderer only.

## To run it again

macOS, after building `tools/Excise.RenderTools` in Release and making the PDFs as the Containerfile says:

```bash
dotnet tools/Excise.RenderTools/bin/Release/net10.0/Excise.RenderTools.dll corpus-scan test-pdfs/generated-producers --output logs/generated/scan.json --page-mode sample --extra-oracles all,apple --oracle-policy always --pdf-timeout-ms 90000
dotnet tools/Excise.RenderTools/bin/Release/net10.0/Excise.RenderTools.dll corpus-scan test-pdfs --output logs/hard-pages/scan.json --page-manifest test-pdfs/manifests/hard-pages.tsv --extra-oracles all,apple --oracle-policy always --pdf-timeout-ms 90000
```
