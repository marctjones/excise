# Excise.Core

A **pure-managed PDF parser and document model** for .NET — no native dependencies. Open,
inspect, edit, and save PDF documents; extract text, links, annotations, and form fields.
Cross-platform, trim/AOT-friendlier, MIT-licensed.

This is the document layer. Up to version 3.53.0 this package also held what is now in packages of its own: `Excise.Redaction` (`page.RedactArea`, `doc.RedactText`), `Excise.Authoring`
(`PdfDocumentBuilder`), `Excise.Assembly` (merge, split, shrink), `Excise.Signatures`, `Excise.Interchange`,
`Excise.Validation`, `Excise.HiddenContent`, `Excise.Unredact`, `Excise.Safety` and `Excise.Commands`.

Up to version 3.54.0 it also held XFA forms. To fill them in, add `Excise.Xfa` and call `XfaForms.Enable()` once when
your program starts. Without it, setting a field of an XFA form throws.

Since version 3.56.0 a namespace starts with the name of its package, so `Excise.Core.Redaction` is now
`Excise.Redaction`. The changelog lists the old and new names.

Up to version 3.57.0 it also held `Excise.Forms` (filling in, making and flattening forms), `Excise.Annotations`
(adding and changing comments), `Excise.Attachments` and `Excise.Drawing` (`page.GetGraphics()`). Core still reads the
fields and comments of a document. Changing them takes the package and its `using` line.

For rendering to bitmaps see
[`Excise.Rendering`](https://www.nuget.org/packages/Excise.Rendering); for an Avalonia viewer
control see [`Excise.Avalonia`](https://www.nuget.org/packages/Excise.Avalonia).

## Install

```
dotnet add package Excise.Core
dotnet add package Excise.Annotations
```

## Use

```csharp
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects.Primitives;

using var doc = PdfDocument.Open("sample.pdf");
int pages = doc.PageCount;
var page = doc.GetPage(1);

foreach (var letter in page.Letters ?? Enumerable.Empty<Excise.Content.Text.Letter>())
    Console.Write(letter.Value);

foreach (var link in page.GetLinks())   { /* internal-document links */ }
foreach (var annot in page.GetAnnotations()) { /* widgets, notes, … */ }

doc.AddTextAnnotation(1, new PdfRectangle(72, 700, 108, 736), "Review this");
doc.AddHighlightAnnotation(1, new PdfRectangle(100, 650, 260, 670), "Important");

doc.Save("commented.pdf");
```

Capabilities include encryption (RC4 / AES-128/256), reading AcroForms (including
widget metadata for checkbox/radio/choice workflows), Type0/CID (CJK) fonts with
ToUnicode, optional content groups, XMP metadata, and a broad content-stream operator set.
Hostile input fails with typed `PdfParseException`s rather than CLR crashes
(fuzz-tested), with recursion-depth and cancellation guards.

MIT licensed. Part of the [excise](https://github.com/marctjones/excise) project.
The licences of the third-party code and data in this package are in its `licenses/` folder.
