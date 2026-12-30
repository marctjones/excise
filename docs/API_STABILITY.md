# Versioning and API stability

What the published libraries promise between releases.

The publishable libraries — **`Excise.Core`** the libraries below it (`Excise.Objects`, `Excise.Fonts`, `Excise.Content`) and the eleven on it (`Excise.Xfa`, `Excise.Authoring`, `Excise.Assembly`, `Excise.Signatures`, `Excise.Interchange`, `Excise.Validation`, `Excise.HiddenContent`, `Excise.Unredact`, `Excise.Redaction`, `Excise.Safety`, `Excise.Commands`), **`Excise.Rendering`**, **`Excise.Avalonia`** — ship at the same version as the app (`VersionPrefix` in `Directory.Build.props`, #2816) and follow [Semantic Versioning](https://semver.org/) on their **public** API. A library can still take its own version later if a public API change needs a different number.

- **MAJOR** — a breaking change to a public type/member.
- **MINOR** — backward-compatible additions (new types/members/overloads).
- **PATCH** — backward-compatible fixes with no public-API change.

One exception: splitting `Excise.Core` into libraries, which began in 3.54.0, stays in 3.x. A type that moves to another library keeps its name and namespace, but a program that uses it has to refer to the new package and be compiled again. The changelog names the packages of each release that does this.

What counts as the supported public contract:

- Public types and members of these libraries are the contract. Up to 3.53.0 the ten were part of the `Excise.Core` package: their types keep their names and namespaces, but a program that uses them has to refer to the new package. The same holds for `Excise.Xfa` from 3.55.0 on, which a program also has to switch on with `XfaForms.Enable()`. `Excise.Core` brings `Excise.Objects`, `Excise.Fonts` and `Excise.Content` with it and forwards their types. Anything marked `internal` (or excluded from the public surface) may change in any release.
- The high-level authoring surface — `Excise.Core.Authoring.*` (`PdfDocumentBuilder`, `TextStyle`, `PageSize`, `PageMargins`, `FontFamily`, `LayoutContext`) — is the recommended, stable entry point for *writing* PDFs. The low-level `PdfGraphics` / `AcroFormAuthoring` API remains available as an escape hatch.
- The public API is **gated in CI**: `PublicApiApprovalTests` snapshots the full public surface of each library against a committed baseline (`Excise.Core.Tests/PublicApi/Excise.Core.approved.txt`, and the same in the test project of each other library). Any addition, removal, or signature change fails the build until the baseline is intentionally regenerated (`APPROVE_PUBLIC_API=1`) and committed — so every public-API change is a deliberate, reviewable SemVer decision.

**Distribution:** packages ship as `.nupkg` + `.snupkg` (symbols) with [SourceLink](https://github.com/dotnet/sourcelink) for step-into debugging, attached to each [GitHub Release](https://github.com/marctjones/excise/releases). They are **not published to nuget.org** — consume them via a local/private feed or a project reference. See issues #383 (writer DX) and #384 (viewer/render DX).
