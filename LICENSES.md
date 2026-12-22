# Third-Party Licenses

excise ships several third-party libraries. The complete list — with each
package's name, version, license, copyright, and verbatim license text —
is available three ways:

1. **In-app**: open the GUI and choose **Help → About PDF Editor**.
   The About dialog reads the same manifest used to generate this file.
2. **As JSON**: see [`Excise.App/Assets/third-party-licenses.json`](Excise.App/Assets/third-party-licenses.json).
   Regenerate via `scripts/generate-license-manifest.sh [--scancode]`.
3. **In every published package**: the `licenses/` folder (on macOS,
   `excise.app/Contents/Resources/licenses/`). It holds this file, the JSON
   manifest, the full license texts of the vendored data below, and the notices
   that Skia, HarfBuzz and the .NET runtime ship for the code inside them.

## License summary

All runtime dependencies use **permissive** licenses (MIT, Apache-2.0,
BSD-3-Clause, OFL-1.1). No copyleft (GPL/LGPL/AGPL).

The release **verifies** this manifest rather than regenerating it
(`scripts/verify-license-manifest.sh`, #1082): it regenerates into a temp path,
diffs against the checked-in file, and fails on drift. Before that, the release
ran the generator and shipped whatever came out — so the attribution users saw
was not the attribution that had been reviewed and gated. That is only possible
because regeneration is byte-identical (#1081); with the old `generatedAt`
timestamp inside, every release drifted by construction.

Completeness and **policy** are enforced by `scripts/check-license-compliance.sh`,
which runs in **t0** — on every push. It reads the actual restored package closure from
NuGet's own `project.assets.json` (an independent source, so the manifest cannot
vouch for its own completeness) and fails if any shipped package is missing an
attribution, carries an unresolved license, or shows only a link instead of
verbatim license text. A new dependency therefore cannot ship without appearing
in the About dialog.

Build-time tooling and reference-only packages that carry no runtime DLL
(`Microsoft.NETCore.Platforms`, `NETStandard.Library`, `Avalonia.Diagnostics`,
`Microsoft.CodeAnalysis.Analyzers`, `Avalonia.BuildServices`, `Fody`) are
excluded as non-redistributed. The check RE-DERIVES that list from
`scripts/generate-license-manifest.sh` rather than restating it, so the two
cannot drift.

> ⚠️ This was three xunit tests in `Excise.App.Tests` until 2026-08-19. It
> shelled out to `dotnet list package`, MSBuild node-reuse workers inherited the
> redirected pipe, the read never returned, and three consecutive full-suite runs
> aborted — leaving 1,310 correctness tests with no verdict because a compliance
> check was blocked on a pipe. It never gated them logically; xunit runs an
> assembly in one process, so any test that can hang takes every other test's
> RESULT with it. **A compliance check must not be able to stop correctness
> tests from reporting**, which is why a static file check now lives in
> `scripts/` beside the other t0 gates (#1068).

The script `scripts/generate-license-manifest.sh --scancode` cross-checks
each package against [scancode-toolkit](https://scancode-toolkit.readthedocs.io/)
to verify that the license declared in the package metadata matches the
license texts actually shipped in the package files. Discrepancies are
flagged in the JSON manifest as `scancodeMismatch: true` and surfaced
in the About dialog with a warning banner.

## Vendored data files

The license files linked below are in the repository; packages carry the same texts in `licenses/`.

Beyond NuGet packages, excise embeds a bounded set of **Adobe CMap resource
files** (registered CJK CMaps: `UniGB-UCS2-H/V`, `UniCNS-UCS2-H/V`,
`UniJIS-UCS2-H/V`, `UniKS-UCS2-H/V`, `90ms-RKSJ-H/V`, and the
`Adobe-{GB1,CNS1,Japan1,Korea1,KR}-UCS2` CID→Unicode maps) into
`Excise.Core` for Type0 font text extraction (#515). They are unmodified
copies from
[adobe-type-tools/cmap-resources](https://github.com/adobe-type-tools/cmap-resources)
and
[adobe-type-tools/mapping-resources-pdf](https://github.com/adobe-type-tools/mapping-resources-pdf),
both **BSD-3-Clause**. The verbatim license text and per-file provenance are
in [`Excise.Core/Resources/CMaps/LICENSE.md`](Excise.Core/Resources/CMaps/LICENSE.md).

excise also embeds the **Adobe Glyph List** (`glyphlist.txt`) into
`Excise.Core`, to decode glyph names in font `/Differences` arrays for text
extraction and rendering (#2205). It is an unmodified copy from
[adobe-type-tools/agl-aglfn](https://github.com/adobe-type-tools/agl-aglfn),
**BSD-3-Clause** (Copyright 2002-2019 Adobe). Provenance and the verbatim license
text are in [`Excise.Core/Resources/AGL/LICENSE.md`](Excise.Core/Resources/AGL/LICENSE.md).

excise also includes the advance widths of the standard 14 fonts, taken from
**Adobe's Core 14 AFM files** (Copyright 1985-1997 Adobe Systems Incorporated),
in `Excise.Core/Fonts/StandardFontAfm.cs` (#2210). Only the widths are used, as
a table of numbers, not the files themselves. Adobe's notice permits use,
copying and distribution "for any purpose and without charge", provided
copyright notices are retained; this paragraph retains it.

excise also embeds the **Liberation fonts 2.1.5** (Sans, Serif and Mono, four
styles each) into `Excise.Rendering`, to draw the twelve Latin standard PDF
fonts when a document does not embed them and the system has no matching font
(#2191). They are unmodified copies
from [liberationfonts/liberation-fonts](https://github.com/liberationfonts/liberation-fonts),
licensed under the **SIL Open Font License 1.1**. Per-file SHA-256 hashes and the
verbatim license text are in
[`Excise.Rendering/Resources/StandardFonts/LICENSE.md`](Excise.Rendering/Resources/StandardFonts/LICENSE.md).

excise also uses **PDFium's DeviceCMYK to sRGB table and lookup**
(`kCMYK` and `AdobeCmykToStandardRgb` in `core/fxge/dib/cfx_cmyk_to_srgb.cpp`) in
`Excise.Core` to draw DeviceCMYK colour (#2193). The table values are copied
unchanged and the lookup is translated to C#, from
[PDFium](https://pdfium.googlesource.com/pdfium/), under PDFium's **BSD-style
license** (Copyright The PDFium Authors; original code copyright Foxit Software
Inc.). Provenance and the verbatim license text are in
[`Excise.Core/ColorSpaces/LICENSE-pdfium.md`](Excise.Core/ColorSpaces/LICENSE-pdfium.md).

excise's toolbar and menu icons (`Excise.App/Styles/Icons.axaml`) are mostly
**Fluent System Icons** (#2535), the published path data with arcs rewritten as curves, from
[microsoft/fluentui-system-icons](https://github.com/microsoft/fluentui-system-icons),
under the **MIT License**:

> MIT License
>
> Copyright (c) 2020 Microsoft Corporation
>
> Permission is hereby granted, free of charge, to any person obtaining a copy
> of this software and associated documentation files (the "Software"), to deal
> in the Software without restriction, including without limitation the rights
> to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
> copies of the Software, and to permit persons to whom the Software is
> furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all
> copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
> IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
> FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
> LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
> OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
> SOFTWARE.

## Why permissive only

You can:

- Use commercially
- Modify the code
- Distribute modified versions
- Embed in proprietary software
- Ship without source disclosure

## Regenerating the manifest

```bash
# Quick: pulls SPDX/copyright/URL from each package's .nuspec metadata.
scripts/generate-license-manifest.sh

# Verified: also runs scancode-toolkit to cross-check the declared
# license against the actual license text in each package. Slower
# (~10 minutes for the full package set) but produces evidence-backed results.
scripts/generate-license-manifest.sh --scancode

# Both write to:
#   Excise.App/Assets/third-party-licenses.json  (embedded into the GUI)
#   artifacts/scancode/<package>.json           (per-package scancode runs)
```

## excise itself

The excise source is MIT-licensed. See [LICENSE](LICENSE) for the full
text.
