# Excise.Xps

Turns an XPS or OpenXPS document into a PDF, so that Excise can open it. The rest of Excise sees only
the PDF, so search, copying, notes, redaction, printing and saving need nothing of their own for XPS.
Excise does not write XPS.

`XpsConverter.ToDocument` is the way in. The caller hands it a reader for picture files, because the
app already has one. No network, no other program and no part of Windows is used.

## How a document becomes pages

| File | What it does |
|---|---|
| `XpsPackage`, `XpsLimits` | The zip package: parts, relationships, safe XML, limits on size and nesting |
| `XpsScope`, `XpsNumbers`, `XpsColor` | Resources, markup compatibility, numbers and colours |
| `XpsPainter`, `XpsCanvas` | Walks a page's markup and writes PDF content |
| `XpsGeometry`, `XpsBounds` | Shapes, arcs and their extent |
| `XpsBrush`, `XpsShading`, `XpsPicture` | Plain colours, tiles, gradients and pictures |
| `XpsFontFile`, `XpsPdfFont`, `XpsGlyphRun`, `XpsText` | Fonts, embedded as they are, and the text that each glyph stands for |
| `XpsNavigation` | Links, bookmarks and their targets |
| `XpsNote` | The box that says what a page can't show |

## What is left out

- **JPEG XR pictures.** No decoder; a note on the page takes the picture's place.
- **Colour profiles.** Colours that name an ICC profile use their plain values.
- **Digital signatures, print tickets and the document structure** other than the outline.
- **Line ends** that differ between the start and the end of a line, and triangular ends: a PDF line has one kind.
  A corner sharper than its miter limit is cut off straight between its outer corners, not farther out.

A page that is damaged says so, and the others still show.

## Sources

Written for Excise, from published documents only. No code of another XPS reader was copied
or translated.

- ECMA-388, Open XML Paper Specification, first edition (June 2009). Its clauses are cited in the code
- XML Paper Specification 1.0 (Microsoft), for the names that .xps files use
- ECMA-376 part 2, Open Packaging Conventions
- Microsoft's articles on the XPS Object Model, and "XPS 0.95 Sideways Text Origin and Advance Width Clarification"
- ISO 32000-2 for the PDF side

`Excise.Xps.Tests` writes its own XPS files, and compares the pages with MuPDF, which it runs as a separate program.
