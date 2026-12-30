# OFD

Turns an OFD document into a PDF, so that Excise can open it. OFD is China's national format for fixed
pages, GB/T 33190-2016. The rest of Excise sees only the PDF, so search, copying, notes, redaction,
printing and saving need nothing of their own for OFD. Excise does not write OFD.

`OfdConverter.ToDocument` is the way in. No network and no other program is used.

## How a document becomes pages

| File | What it does |
|---|---|
| `OfdPackage`, `OfdXml` | The zip package: finding parts, safe XML, numbers and path data |
| `OfdDocument`, `OfdResources` | Pages, templates, resources, signatures, and which drawing parameters an object has |
| `OfdPainter`, `OfdPictures` | Shapes, pictures, groups, clips and patterns |
| `OfdColor`, `OfdShading` | Colours and gradients |
| `OfdText`, `OfdFontFile`, `OfdSubstituteFont` | Text, embedded fonts made whole, and fonts the file only names |
| `OfdSeals` | The pictures of electronic seals |
| `OfdNavigation` | Links and bookmarks |

OFD is close to XPS, so the zip package, its limits, path data, embedded fonts and the writer of PDF
content are the ones in `Shared/`. Pictures are read by `Pictures/ImagePages`.

## What is left out

- **Signatures and seals are not checked.** Seals are drawn, and the app says that they were not checked.
- **Encrypted documents** (GM/T 0099) are refused with a message.
- **Chinese fonts that the file does not hold** come from the computer. Without a Chinese font there, the letters show as boxes.
- **An image's mask,** because the sources do not say which side of it shows, and the only file found with one was made by one toolkit to test itself.
- **Annotations** are drawn into the page as they look. Their author and remark are not taken over.
- **Attachments marked as not visible,** such as the data of an invoice, are not taken over.
- **Sound, film, custom tags, extensions, permissions,** and links to other files.
- **Colour profiles.** Colours are read as plain gray, RGB or CMYK.

A page that is damaged says so, and the others still show. So does a picture or a seal that can't be read.

## Where files differ from the standard

- `g 3 5.5` in a list of distances means 5.5 three times. The standard's text leaves it out, and most programs write it.
- The namespace, the case of file names and the folder a location is relative to vary, so all of these are read leniently.
- The standard contradicts itself on a few defaults. An object without `Alpha` is opaque (the schema; a table says 0), and the miter limit is 4.234 (the schema; a table says 3.528).
- A gradient or pattern is placed in the object's box, without the object's `CTM`. Real files need this.
- The clip of a picture in Foxit's files is in the picture's own space, without the flag that says so. The transform of the clip's path undoes the picture's, which tells them apart.
- Text ends at its box, but only where a letter starts more than a quarter of its size outside. Real files have boxes that cut a comma's tail.
- Glyph numbers of an OpenType font that numbers its characters itself are those numbers in most files, and the glyphs' places in the font in others. The two differ in a font cut down to what the document uses. The numbers of a whole page tell which it is.
- A seal's picture can be called "ofd" and be a PNG, or have random bytes for its type. The type is not read.
- Programs on Windows write part names in GB18030 without saying so. They are read so when they are not valid UTF-8.
- Some programs write ZIP records for very large files into small ones.
- Text outlined to look bold, without a line width, gets a thin outline. The default width would fill it in.

## Sources

Written for Excise. No code of another OFD reader was copied or translated.

- GB/T 33190-2016, in Chinese, from a scan. There is an English edition, which was not bought
- GM/T 0031-2014 for where a seal keeps its picture. Newer versions (GB/T 38540) were not available; the picture is found by its shape
- ISO 32000-2 for the PDF side

`Excise.Formats.Tests/Ofd` writes its own OFD files, so no real document with somebody's data is in the repository.
`scripts/corpus.sh fetch xps-ofd` downloads real ones, to try by hand.
