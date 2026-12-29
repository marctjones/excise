# Redaction compared with published attacks and guidance

What others have published about failed redactions, and what Excise does about each point
([#1689](https://github.com/marctjones/excise/issues/1689)). Last checked 2026-12-26.

**Removing the letters is necessary, but it is not always enough.** With the default settings the space
a removed word leaves still shows how wide it was. For a name or one or two words, that can be enough to
pick the word out of a list. Use the Maximum profile, or redact the whole line.

## Sources

1. Bland, Iyer and Levchenko, *Story Beyond the Eye: Glyph Positions Break PDF Text Redaction*, PoPETs 2023(3).
2. Adhatarao and Lauradoux, *Exploitation and Sanitization of Hidden Data in PDF Files*, 2021 (arXiv 2103.02707).
   Its list of eleven kinds of hidden data comes from NSA guidance.
3. NSA, *Redacting with Confidence*, I333-015R-2005.
4. A guide to redaction for court filings, published by a US federal court.

**Does**: handled by default unless the line says otherwise. **Does not**: possible, but not built.
**Cannot**: outside what a program that edits the PDF can do.

## What the position of the remaining text gives away (source 1)

| Leak | Excise | Detail |
|---|---|---|
| The width of the removed text, from the gap it leaves | **Does not** by default; **does** with `--profile maximum`, `--fixed-marker` or `--close-width` | Measured below. The default keeps every other letter where it was |
| The width of the covering box | As the first line | By default the box is wider than the text only by the free space beside it, so within a line it is about as wide as the text. Under Maximum it has one fixed size |
| The number of characters, in a fixed-width font or a number | As the first line | There the width is the count |
| How the page drew the removed text: in how many pieces, and the kerning or spacing of each | **Does** | A removed word leaves one move at most, which is the width in the first line. In a tagged PDF that tags the pieces one by one, the empty tags stay |
| Small shifts of the letters that remain on the line, which some programs make depend on the removed text | **Does** with `--profile maximum`; **does not** otherwise | Maximum gives the letters of the line even distances, so the kerning there is lost. Two traces stay: the average distance, and wider spaces that stretch a line to the margin. Letters that the page places one by one are not evened out. Redact the whole line where this matters |
| The width of a word covered in a scanned page | **Does not** | The area you mark is blanked in the picture. Mark more than the word |
| Neighbouring words that give away the removed one | **Cannot** | The choice of what to redact is yours |

### Measurement

Measured on 2026-12-26. 40 first names, each in the same sentence in 12-point Times, drawn in one string and redacted on its own, then
examined with `excise unredact --mode residue --tolerance 0.02`. The list was the 700 most common first names of women
and of men in the US census of 1990, 1,355 different ones.

| Setting | Different gap widths left by the 40 names | What the gap tells |
|---|---|---|
| Default (`--preserve-layout` is the same) | 34 | The name is one of about 38 in the list (median), and one of 2 in the worst case |
| `--quantize-gap` | 4 | Roughly how long the name is: the gap is a whole number of ems |
| `--fixed-marker`, `--profile maximum` | 1 | Nothing: the gap is the same for every name |
| `--close-width` | none | Nothing: there is no gap |

This is one simple kind of page. It does not measure the small shifts in the table above.
`excise unredact` lists the lines that have them, and gaps that
are made of several numbers. It does not work out what the text was.

## Hidden data (sources 2 and 3)

"The term" is the text you redact. Every removal, and everything Excise could not remove, is in the report.

| Kind | Excise | Detail |
|---|---|---|
| Metadata of the document | **Does** | Document properties and XMP removed; a PDF/A or PDF/UA marker stays |
| Metadata inside a picture | **Does** for JPEG and JPEG 2000 | Camera, place, captions and comments removed; the picture is not recompressed |
| Attached files and embedded content | **Does** | Removed unless you keep them |
| Scripts | **Does** | Removed, with actions that open files or send data |
| Hidden layers | **Does** | Content on layers that are switched off is removed, and so are the layer's name and its label in the list of layers |
| Embedded search index | **Does**, not tried on a real file | Private application data is removed whole |
| Form data | **Does** for the term | XFA data is removed whole. Maximum flattens the form |
| Comments and review marks | **Does** for the term | Maximum removes them all |
| Hidden pages, thumbnails, earlier versions of the file | **Does** | Thumbnails removed; the file is written anew without earlier versions |
| Text under a box or another object | **Does** for the term | Other covered text stays: find it with `excise audit` |
| Parts of a picture under a box | **Does** where you mark an area | Text inside a picture is not searched, and the report says so |
| Comments in the PDF's code | **Does** | The file is written anew; a comment in page content goes when it holds the term |
| Unreferenced data | **Does** | Only what the document uses is written; pictures and forms no page draws are removed |
| File paths and names in alternate text and links | **Does** for the term | Anything else in them stays |
| Bookmarks | **Does** for the term | Maximum removes them |
| Character tables and outlines in fonts | **Does** for most fonts | A CFF font that draws through subroutines can be cleared. What cannot be changed safely is reported |

## Advice about the way of working (sources 3 and 4)

| Advice | Excise | Detail |
|---|---|---|
| Delete, do not cover, highlight or shrink | **Does** | That is what redaction does here |
| Leave the text out of the original document and make a new PDF | **Cannot** | Safest where you have the original |
| Replace the text with meaningless text of the same length | **Does not** | It would keep the width; Maximum uses one fixed size instead |
| Check the result | **Does** in part | The report, `excise audit` and `excise unredact` help. Excise cannot prove its own redaction, so try selecting and searching in another reader too |
