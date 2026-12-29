# Excise.Xps

Turns an XPS or OpenXPS document into a PDF, so that Excise can open it. The rest of Excise sees only
the PDF, so search, copying, notes, redaction, printing and saving need nothing of their own for XPS.
Excise does not write XPS.

`XpsConverter.ToDocument` is the way in. The caller hands it a reader for PNG, JPEG and TIFF files, because
the app already has one. No network, no other program and no part of Windows is used.

## How a document becomes pages

| File | What it does |
|---|---|
| `ZipPackage`, `PackageLimits` | The zip package: parts, relationships, safe XML, limits on size and nesting |
| `XpsScope`, `MarkupNumbers`, `XpsColor` | Resources, markup compatibility, numbers and colours |
| `XpsPainter`, `ContentCanvas` | Walks a page's markup and writes PDF content |
| `MarkupPath`, `PageBounds` | Shapes, arcs and their extent |
| `XpsBrush`, `XpsShading`, `PackagePicture` | Plain colours, tiles, gradients and pictures |
| `PackageFontFile`, `PackageFont`, `XpsGlyphRun`, `XpsText` | Fonts, embedded as they are, and the text that each glyph stands for |
| `XpsNavigation` | Links, bookmarks and their targets |
| `JpegXr/` | Decodes JPEG XR pictures |
| `PageNote` | The box that says what a page can't show |

## What is left out

- **Rare JPEG XR pictures**: more than four colour channels, and colours that are not stored as gray, RGB or CMYK.
  A note on the page takes the picture's place.
- **Colour profiles.** Colours that name an ICC profile use their plain values.
- **Checking digital signatures.** The app says that a file has them and that they were not checked. Who signed isn't shown.
- **Print tickets and the document structure** other than the outline.
- **Line ends** that differ between the start and the end of a line, and triangular ends: a PDF line has one kind.
  A corner sharper than its miter limit is cut off straight between its outer corners, not farther out.

A page that is damaged says so, and the others still show.

## Sources

Written for Excise, from published documents only. No code of another XPS reader was copied
or translated. The one exception is `JpegXr/`, translated from Microsoft's jxrlib (BSD 2-Clause,
see `JpegXr/LICENSE-jxrlib.md`). It gives the same samples as jxrlib, except in two cases where
jxrlib's decoder does not fit the format: trimmed pictures with their opacity inside, and pictures
whose tiles are smoothed separately, when the rows of tiles are not spaced like the columns.

- ECMA-388, Open XML Paper Specification, first edition (June 2009). Its clauses are cited in the code
- XML Paper Specification 1.0 (Microsoft), for the names that .xps files use
- ECMA-376 part 2, Open Packaging Conventions
- Microsoft's articles on the XPS Object Model, and "XPS 0.95 Sideways Text Origin and Advance Width Clarification"
- ISO 32000-2 for the PDF side

`Excise.Xps.Tests` writes its own XPS files, and compares the pages with MuPDF, which it runs as a separate program.
The JPEG XR pictures among its files were made with jxrlib's encoder, from patterns drawn for the tests.
