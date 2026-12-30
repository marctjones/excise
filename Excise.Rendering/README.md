# Excise.Rendering

A **framework-neutral PDF render API** for .NET, built on
[`Excise.Core`](https://www.nuget.org/packages/Excise.Core) (parser) and
[SkiaSharp](https://github.com/mono/SkiaSharp) (rasterizer). No PDFium, no
platform lock-in — runs anywhere SkiaSharp does (Windows/Linux/macOS), trim/AOT-friendlier,
permissively licensed (MIT).

The rendering code is managed; the native libraries it stands on are SkiaSharp's
`libSkiaSharp` and, for OpenType shaping of synthesised annotation text,
[HarfBuzz](https://github.com/harfbuzz/harfbuzz)'s `libHarfBuzzSharp` via
`SkiaSharp.HarfBuzz`. Both are MIT and both arrive as NuGet runtime assets — there
is nothing to install separately, and no PDF engine is embedded. JPEG 2000 (JPX)
images decode in process through the managed CoreJ2K codec, and CMYK and other special JPEG
images through `Excise.LibJpeg`, a modified copy of LibJpeg.NET (BSD 3-Clause).

For an Avalonia UI control built on this, see
[`Excise.Avalonia`](https://www.nuget.org/packages/Excise.Avalonia). This package is the
engine; pair it with any UI (WPF, WinForms, MAUI, Blazor canvas, Uno) or a headless
service.

## Install

```
dotnet add package Excise.Rendering
```

## Render a page

```csharp
using Excise.Core.Document;
using Excise.Rendering;
using SkiaSharp;

using var doc = PdfDocument.Open("sample.pdf");
var renderer = new SkiaRenderer();

// -> SKBitmap (integrate into any Skia surface, or convert to your UI's image type)
using SKBitmap bmp = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 150 });

// -> PNG bytes / stream (framework-neutral)
using var fs = File.Create("page1.png");
renderer.RenderPageToPng(doc.GetPage(1), fs, new RenderOptions { Dpi = 200 });

// -> cancellable (checked between content-stream operators)
using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
using var bmp2 = renderer.RenderPage(doc.GetPage(1), new RenderOptions(), cts.Token);
```

## API surface

| Member | Returns | Notes |
|--------|---------|-------|
| `SkiaRenderer.RenderPage(page)` | `SKBitmap` | 150 DPI default |
| `SkiaRenderer.RenderPage(page, RenderOptions)` | `SKBitmap` | DPI, background, anti-alias, clip |
| `SkiaRenderer.RenderPage(page, RenderOptions, CancellationToken)` | `SKBitmap` | cancellable (#346/#366) |
| `SkiaRenderer.RenderPageToPng(page, Stream, RenderOptions?, CancellationToken)` | `void` | PNG output for non-Skia consumers |

`RenderOptions`: `Dpi` (default 150), `BackgroundColor` (default white), `AntiAlias`
(default true), `ClipRect` (page points). The renderer honours the page `/Rotate` entry.
`PrintIntent` (default false) judges each annotation's `/F` flags by ISO 32000-2
§12.5.3's **print** rule instead of the viewer's — Hidden suppresses paper too,
NoView says nothing about paper, and nothing prints without the Print flag — for
a raster that goes to a printer (#1573).

Page **metadata, text (`page.Letters`), links (`page.GetLinks()`), annotations
(`page.GetAnnotations()`)** come from `Excise.Core` — combine them with rendered bitmaps to
build selection, search, and link UIs (as `Excise.Avalonia` does).

For an `SKImage`/`SKPicture` path, call `RenderPage(...)` and use SkiaSharp directly on the
returned `SKBitmap`.

## Known engine gaps

Tracked in the [excise](https://github.com/marctjones/excise) issue tracker:
remaining JBIG2 edge cases, advanced shading precision, annotation appearance
fidelity, malformed/fuzzed PDFs, encrypted PDFs requiring non-empty passwords,
and large-file performance. Release-quality rendering checks use the pdf.js
all-pages corpus scanner against MuPDF plus Poppler, with optional
Ghostscript/GhostPDF, Apache PDFBox, and PDFium escalation oracles for
unsettled pages. Remaining `DIFF` cases are fixed, deferred, or documented
through the #491 quality dashboard.

JPEG2000/JPX images and JPX soft masks decode through one path: the managed
CoreJ2K codec, in process, with no external program. Large images decode at a
reduced resolution by dropping wavelet levels.

## Color preview boundary

`Excise.Objects.ColorSpaces.PdfColorConverter` is the shared CMYK-to-RGB boundary used
by renderer-facing color spaces. Raw `/DeviceCMYK` uses excise's deterministic
process screen-preview conversion when a document does not provide a calibrated
CMYK preview. `/DefaultCMYK`, ICCBased CMYK, and PDF/X output intents are used
for screen-preview color where the document supplies usable profiles. The
remaining tracked color work is not a blanket "ICC missing" gap; it is limited
to specific reference-disagreement and prepress-fidelity cases tracked through
the #491 quality dashboard and focused renderer issues.

## Overprint (#634)

The graphics state tracks `/OP`, `/op`, and `/OPM` from ExtGState dictionaries
(ISO 32000-1 §8.6.7, Table 58 — including the "/OP without /op sets both" rule
and OPM persistence across `gs` operators that omit it). What is simulated:

- **DeviceCMYK fills and strokes under OPM 1** ("nonzero overprint mode"): a
  zero source component leaves that colorant of the backdrop unchanged instead
  of knocking it out. Inside a DeviceCMYK transparency group this merges
  against the true per-pixel CMYK backdrop and is exact; outside a group the
  backdrop colorants are estimated by inverting the preview conversion, which
  is exact for the common prepress pairing (both objects DeviceCMYK with a
  zero component) and approximate for mixed backdrops. OPM 0 zero components
  paint (knock out), per spec.
- The spec oracle is Ghostscript `-dOverprint=/simulate`
  (`GhostscriptReferenceRenderer.TryRenderPageWithOverprintSimulation`) — the
  only reference renderer in the harness that simulates overprint on RGB
  output; mutool and pdftocairo apply overprint only on CMYK/spot targets.

Also simulated: Separation/DeviceN overprint (leave every colorant *outside*
the space unchanged, regardless of OPM — via the space's DeviceCMYK
tint-transform alternate) and, as of #803, ICCBased CMYK (N=4) overprint,
treated as DeviceCMYK under the same /OPM 1 gating. ICCBased participation is
preview-grade — the raw four components drive the merge, there is no real ICC
CMM.

Not yet simulated: overprint for text and image painting, and a real
colour-managed CMYK page buffer with rendering intents. Tint-transformed
Separation/DeviceN components are deliberately excluded from the OPM 1
zero-component skip — applying it there would over-apply overprint.

MIT licensed. Part of the [excise](https://github.com/marctjones/excise) project.
The licence of the Liberation fonts in this package is in its `licenses/` folder.
