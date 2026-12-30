# Excise

## What Marc wants

- Plain git. Commit locally, and push only when Marc asks. No pull requests.
- Run tests, benchmarks, scripts and CI only when Marc asks.
- The app never touches the network, except the assistant: it is off until the user sets it up, and sends
  document text only when the user asks it something. No update checks, cloud features or telemetry.

## What it is

A cross-platform PDF reader and editor for Windows, Linux and macOS, in C# on .NET 10 with Avalonia.
The PDF engine is our own; PdfPig, PDFsharp and PDFtoImage were removed on purpose.

| Project | Role |
|---|---|
| `Excise.Core` | Parsing, writing, text, fonts, encryption, forms and the redaction engine. Pure managed code |
| `Excise.Rendering` | Draws pages with SkiaSharp |
| `Excise.LibJpeg` | Our copy of LibJpeg.NET, for bug and security fixes only. Read its `README.md` before changing it |
| `Excise.Redaction` | The redact-a-file workflow shared by the app and the CLI |
| `Excise.Avalonia` | The PDF viewer control |
| `Excise.App` | The app: views, view models and services |
| `Excise.Desktop` | Starts the app on Windows, Linux and macOS, and how it is published |
| `Excise.Android` | Starts the app on Android. Not in `excise.sln`, because it needs the Android workload |
| `Excise.Cli` | The command line |
| `Excise.Pages` | A program without a window that draws a PDF's pages for another program. Its messages are Rackmac's, so read its `README.md` before changing one |
| `Excise.Native` | A C ABI over `Excise.Core` for other languages. See `docs/native-api.md` |
| `Excise.Formats` | Turns XPS, OFD, DjVu and picture files into PDF pages when they are opened. Each format has its own folder; `Shared/` is what XPS and OFD have in common. Read its `README.md`, and the folder's, before changing it |
| `Excise.XfaJavaScript` | A small JavaScript interpreter for XFA forms only. Only `Excise.Core/Xfa` uses it. See its `README.md` |
| `Excise.ReferenceTools` | Other PDF tools to compare against, for development only |
| `Excise.Benchmarks` | Performance benchmarks. Not in `excise.sln`; run it from `bench/README.md` |
| `tools/Excise.ImageTools` | Image inspection for development. Not in `excise.sln` |
| `tools/Excise.PerfScenarios` | Drives the app for speed and memory measurements. In the app only when built with `-p:PerfScenarios=true` |

## Build and run

```bash
dotnet build excise.sln            # warnings are errors
dotnet run --project Excise.Desktop
dotnet run --project Excise.Cli -- --help
```

Use Microsoft's .NET SDK. Homebrew's produces different PDF bytes and breaks Native AOT publishing.
Test commands are in `LOCAL_GATES.md`, benchmarks in `bench/README.md` and release steps in
`docs/RELEASE_CHECKLIST.md`. A release runs `scripts/test-release.sh`, not `scripts/test-all.sh`,
unless Marc asks for the full run. The tag is the one package build.

## Where things are

- Redaction engine: `Excise.Core/Redaction/`. The app's `Services/RedactionService.cs` only calls it.
- Text recovered from under redactions: `Excise.Core/Unredact/`. Finding hidden content: `Excise.Core/HiddenContent/`;
  removing it: `Excise.Core/Redaction/HiddenContent/`.
- Content streams: `Excise.Core/Content/`. Text extraction: `Excise.Core/Text/`, and searching it: `Excise.Core/Text/Search/`.
- Signs of attack and damage (`excise scan`), and removing them (`excise clean`), both also in the app's banner: `Excise.Core/Safety/`.
- App: XAML in `Views/`, state and commands in `ViewModels/`, logic in `Services/`.
- Texts a person reads: `Excise.App/Localization/Strings.resx`; what the engine and the viewer say is in
  `Excise.Core/Localization/Messages.resx`. Code uses `Strings.Name`, `UiText.Format` and `UiText.Plural`, XAML
  `{x:Static l:Strings.Name}`. Text written into a PDF, logs and the command line stay English in the code.
- Translations: `Strings.fr.resx` and `Messages.fr.resx` beside the English files, and the same for de, es, it and pt.
  A text without a translation shows in English. The language choice is `Excise.App/Localization/InterfaceLanguage.cs`.
- Spacing and corners: use the scale at the top of `Excise.App/Styles/Sizes.axaml`. A panel sets one
  gap; items carry no margin, padding or corner numbers.
- Design: `docs/architecture/README.md`. Redaction in depth: `REDACTION_AI_GUIDELINES.md`.

## Design decisions

- **Redaction removes content.** Glyphs, graphics and images leave the file, and the black box is only
  drawn on top. Anything the engine cannot remove is reported.
- **Redaction can only remove text that extraction can read,** so a change to extraction changes redaction.
- **Excise cannot prove its own redaction.** Leak tests check the saved bytes or use another tool, such
  as mutool, because our own extractor has missed leaks.
- **Redaction profiles are option flags.** `RedactionOptions.Profile` is only a label for the report.
- **One content-stream walker.** `ContentStreamWalker` holds all graphics and text state. Redaction, text
  extraction and rendering are sinks on it, because separate parsers drifted apart and caused leaks.
- **Missing values take the PDF specification's default,** even where real files seem never to rely on it.
- **Coordinates convert in one place.** PDF counts from the bottom left and Avalonia from the top left;
  `PdfCoordinateMapper` converts between them.
- **Encrypted files stay encrypted on save.** The app applies permission restrictions; the engine does not.
- **mutool and PDFium run as separate processes:** mutool because of its AGPL licence, PDFium because its
  crashes cannot be caught.
- **`Excise.App.Tests` runs serially,** because parallel tests crash SkiaSharp's font manager.
