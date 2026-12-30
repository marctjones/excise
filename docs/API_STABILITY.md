# Versioning and API stability

What the published libraries promise between releases.

The publishable libraries — **`Excise.Core`** the libraries below it (`Excise.Objects`, `Excise.Fonts`, `Excise.Content`) and the fifteen on it (`Excise.Drawing`, `Excise.Annotations`, `Excise.Forms`, `Excise.Attachments`, `Excise.Xfa`, `Excise.Authoring`, `Excise.Assembly`, `Excise.Signatures`, `Excise.Interchange`, `Excise.Validation`, `Excise.HiddenContent`, `Excise.Unredact`, `Excise.Redaction`, `Excise.Safety`, `Excise.Commands`), **`Excise.Rendering`**, **`Excise.Avalonia`** — ship at the same version as the app (`VersionPrefix` in `Directory.Build.props`, #2816) and follow [Semantic Versioning](https://semver.org/) on their **public** API. A library can still take its own version later if a public API change needs a different number.

- **MAJOR** — a breaking change to a public type/member.
- **MINOR** — backward-compatible additions (new types/members/overloads).
- **PATCH** — backward-compatible fixes with no public-API change.

One exception: splitting `Excise.Core` into libraries, which began in 3.54.0, stays in 3.x. A program that uses a type that moved has to refer to the new package, and from 3.56.0 on also use the new namespace, which starts with the name of the package. The changelog names the packages and namespaces of each release that does this.

What counts as the supported public contract:

- Public types and members of these libraries are the contract. Up to 3.53.0 ten of them were part of the `Excise.Core` package, `Excise.Xfa` was up to 3.54.0, and `Excise.Drawing`, `Excise.Annotations`, `Excise.Forms` and `Excise.Attachments` were up to 3.57.0. A program also has to switch `Excise.Xfa` on with `XfaForms.Enable()`. `Excise.Core` brings `Excise.Objects`, `Excise.Fonts` and `Excise.Content` with it. Their types are no longer forwarded from `Excise.Core`, because their namespaces changed. Anything marked `internal` (or excluded from the public surface) may change in any release.
- The high-level authoring surface — `Excise.Authoring` (`PdfDocumentBuilder`, `TextStyle`, `FontFamily`, `LayoutContext`), with `PageSize` and `PageMargins` from `Excise.Core.Document` — is the recommended, stable entry point for *writing* PDFs. The low-level `PdfGraphics` / `AcroFormAuthoring` API remains available as an escape hatch.
- The public API is **gated in CI**: `PublicApiApprovalTests` snapshots the full public surface of each library against a committed baseline (`Excise.Core.Tests/PublicApi/Excise.Core.approved.txt`, and the same in the test project of each other library). Any addition, removal, or signature change fails the build until the baseline is intentionally regenerated (`APPROVE_PUBLIC_API=1`) and committed — so every public-API change is a deliberate, reviewable SemVer decision.

**Distribution:** packages ship as `.nupkg` + `.snupkg` (symbols) with [SourceLink](https://github.com/dotnet/sourcelink) for step-into debugging, attached to each [GitHub Release](https://github.com/marctjones/excise/releases). They are **not published to nuget.org** — consume them via a local/private feed or a project reference. See issues #383 (writer DX) and #384 (viewer/render DX).
