# DjVu

Reads DjVu files (`.djvu`, `.djv`): scanned books and papers, often with the recognized text behind the picture (#2766).
It only reads. It starts no programs and uses no network.

`DjVuPages` is the way in. It makes a PDF whose pages are filled in while the first is already showing.

## Where it comes from

Written from the published description of the format, *Lizardtech DjVu Reference, DjVu v3* (November 2005),
<https://www.epapyrus.jp/docs/techinfo/DjVu3Spec.pdf>. "Table 9" or "10.5.4" in a comment is a place in that document.
No source code of a DjVu decoder was read. DjVuLibre is under the GPL, so don't take code or tables from it.
Its programs were only run from outside, to compare what they draw.

## What it reads

| Part | Where |
|---|---|
| Files: one page, many pages in one file, or many files; a single picture (PM44, BM44) | `DjVuDocument`, `DjVuDirectory`, `DjVuChunk` |
| Arithmetic decoder, and the text compression on top of it | `Coding/` |
| Black and white layer (JB2), with shapes shared between pages | `Mask/` |
| Color layers (IW44 wavelets), and a color for each shape | `Color/`, `DjVuPalette` |
| Hidden text, bookmarks, links, page labels, rotation | `DjVuText`, `DjVuBookmark`, `DjVuLink`, `DjVuPageInfo` |

`DjVuDocument` hands on fax and JPEG layers as they are, and `DjVuPageLayers`, `DjVuFaxMask` and `HiddenTextFont` make the PDF page. Not read: thumbnails, highlights without a link, metadata, the
gamma value, and the format from before version 3.

`DjVuLimits` holds what one file may ask for. A damaged file ends in a `DjVuFormatException` with a message
that can be shown.

## Where it differs from the document

The document has misprints, and a few rules that real files do not follow. Each was settled by decoding real files.

| Place | Printed | Here |
|---|---|---|
| Table 9, rows 49, 50, 95, 97, 99, 123, 140, 151, 163, 195 | A value with a wrong or unreadable digit | The value of the row's mirror image in the same table |
| Figure 1, comparing C with Z | `C > Z` | `C >= Z`, also for bits without a context |
| Figure 1, adapting to the likely symbol | Every time | Only when the interval is rescaled |
| 11.2.5.2 | A 0 bit goes on to the next range | A 1 bit does |
| 11.5.8 | The first shape is placed from column 1 | From column 0 |
| 10.5.3.1 | The context counts coefficients that are zero | That are not zero, up to 3 |
| 12.4, in compressed text (13.2) | `Z = 0x8000 + 3A / 8`, as in color layers | `0x8000 + A / 2`. It shows only after the first block |
| 10.6.4, prediction | The lifting formula again | `c + floor((9 * near - far + 8) / 16)` |

One difference is on purpose. For a wavelet coefficient that was seen once and never refined, the document puts the
value at 1.5 steps (10.5.4), and we do too. DjVuLibre uses 1.375, so its photos differ from ours by a few levels of 256.
