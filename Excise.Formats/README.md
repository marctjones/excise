# Excise.Formats

Reads the files that are not PDFs and opens them as PDF pages. Each format has its own reader. What formats have in
common stands beside them, once. Excise writes none of these formats.

| Folder | Reads | Way in |
|---|---|---|
| [`Xps/`](Xps/README.md) | XPS and OpenXPS documents | `XpsConverter` |
| [`Ofd/`](Ofd/README.md) | OFD documents | `OfdConverter` |
| [`DjVu/`](DjVu/README.md) | DjVu files | `DjVuPages` |
| `Pictures/` | PNG, BMP, GIF, TIFF, JPEG and WebP files, one page for each picture | `ImagePages` |
| `Pictures/JpegXr/` | JPEG XR pictures in XPS files | `JpegXrPicture` |
| `Shared/` | What XPS and OFD have in common: the zip package and its limits, paths, fonts, and writing PDF content | |

`Excise.App/Services/PageFiles.cs` is the list of kinds that the app opens. A new format gets a folder here and a row there.

Signed `.p7m` files and FDF and XFDF stay out: the first are an envelope around any file, and the other two are form
data and comments for a PDF that is already there.

## Pictures

| File | What it does |
|---|---|
| `ImagePages` | Makes the page: its size, which way up, and the messages about files that can't be read |
| `PixelFile` | What the three simple formats share, and their limit of 100 million pixels |
| `PngFile`, `BmpFile`, `GifFile` | Excise's own readers. No Skia is involved |
| `TiffFile`, `OldStyleJpeg` | TIFFs, each page on its own |
| `PdfImagePixelConverter` | Takes the pixels out of a Skia bitmap, for WebP |

A JPEG goes into the PDF as it is, without its metadata. The rare kinds that a PDF can't
hold are decoded by `JpegPictureDecoder` in `Excise.Rendering`. Skia decodes WebP only. PNG files are
written by `PngWriter` in `Excise.Objects/Pictures`.

These files come from anywhere. A header is checked before memory is asked for. A file that ends early shows what it
has, and the rest of the picture stays empty; one with impossible data is refused.

- PNG: ISO/IEC 15948. Samples of 16 bits lose their lower byte. Profiles and gamma are not applied.
- BMP: Microsoft's "Bitmap Storage", and bmpsuite for OS/2 bitmaps. Not read: bitmaps with a JPEG, a PNG or fax data inside.
- GIF: the GIF89a specification. The first picture counts.

`Excise.Formats.Tests` compares the pixels with Skia's.
