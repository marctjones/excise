# Government forms and publications scan (#2198 step 2), 2026-12-22

49 public PDFs (`test-pdfs/manifests/gov-and-books.tsv`), 153 sampled pages, scanned at develop
`ff51e025` against mutool, pdftocairo, Ghostscript, PDFBox, PDFium and Apple's renderer. All six
references rendered every page.

**Scanner result: 153 of 153 PASS.** No page was flagged. One page is blank in every renderer.

Looking at the pages with the largest differences found two defects the thresholds let through:

| Issue | Defect | Seen in (producer) |
|---|---|---|
| #2594 | 1-bit soft masks are point-sampled when reduced: broken letters, lost rules | Internet Archive scans (LuraDocument) |
| #2595 | Very thin rules and borders fade or vanish at low resolution | AO 440 (Distiller), MC-030, eLife (Adobe PDF Library) |

Only the pages that stood out were looked at, so this is not a claim that the other pages are free of
defects.

Not fetched: OpenStax, World Bank and WHO refuse scripted downloads.

To run it again (macOS, after building `tools/Excise.RenderTools` in Release):

```bash
scripts/download-gov-and-books.sh
dotnet tools/Excise.RenderTools/bin/Release/net10.0/Excise.RenderTools.dll corpus-scan test-pdfs/gov-and-books --output logs/gov-and-books/scan.json --page-mode sample --extra-oracles all,apple --oracle-policy always --pdf-timeout-ms 90000
```
