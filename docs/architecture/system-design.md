# Excise system design

## Purpose and boundary

Excise is a cross-platform PDF workbench whose defining security property is
content-level redaction: selected information is removed from the PDF object and
content model, not merely hidden by drawn ink. The application also provides
viewing, search, editing, document assembly, forms, annotations, and
signature inspection through shared domain libraries. Excise has no OCR.

This document describes the intended architecture. Implementation status,
known gaps, and proof belong in GitHub Issues rather than prose.
The current dependency graph contains no PdfPig, PDFsharp, or PDFtoImage package
dependency. A source-provenance and independent-implementation review is not currently
scheduled (issue #1240 was closed as not planned on 2026-09-21).

## Principles

1. **Specification-directed domain behavior.** PDF semantics derive from the
   supported ISO 32000 contract and explicit interoperability evidence.
2. **One authoritative semantic path.** Parsing, content walking, glyph
   interpretation, mutation, and writing are shared domain capabilities, not
   reimplemented by each delivery surface.
3. **True removal for redaction.** Visual marks are secondary feedback. Saved
   bytes, independent extraction, and rendered ink establish the relevant
   security result.
4. **Explicit state ownership.** Document lifetime, mutations, render state,
   UI state, caches, and native handles have named owners and bounded lifetimes.
5. **Dependency direction is inward.** UI, CLI, platform, and verification
   layers may depend on stable domain contracts; domain code does not depend on
   delivery or operating-system policy.
6. **Conservation is a first-class property.** A mutation preserves unrelated
   document content and security properties unless an explicit policy says
   otherwise.
7. **Evidence precedes completion claims.** A path or type proves presence, not
   correctness, reachability, conformance, or completeness.
8. **Complexity follows responsibility.** Large cohesive state machines may
   remain intact; mixed ownership, duplicated policy, and parallel code paths
   are decomposition signals.

## Layers and components

Dependencies normally move from the bottom of this table toward the top-level
delivery surfaces. Stable IDs are shown in parentheses.

| Layer | Components | Responsibility |
|---|---|---|
| Foundation | Core project (`core`), PDF primitives (`core-primitives`), parsing and filters (`core-parsing`), encryption contracts and standard security handler (`core-encryption`) | Represent, safely load, and decrypt untrusted PDF structures. |
| Domain engine | Document/mutation (`core-document`), content walking (`core-content`), fonts (`core-fonts`), text (`core-text`), redaction (`core-redaction`), writing (`core-writing`), document validation (`core-security`) | Own PDF semantics and mutations without UI or platform policy. |
| Rendering engine | Renderer (`rendering`) | Rasterize pages behind a stable API. Drawing is a sink on the shared content walker, not a second operator interpreter. |
| Redaction workflow | Redact a file (`redaction`) | The one redact-a-file workflow the app and CLI share. |
| Presentation | Reusable Avalonia viewer (`avalonia`) | Own viewport layout, scheduling, input, selection, and accessibility presentation. |
| Delivery | CLI (`cli`), native C-ABI library (`native-abi`), desktop app (`app`), Android host (`android`), main-window orchestration (`app-main-window`) | Compose workflows, translate user intent, and own transient delivery state. Desktop and Android start the same app library. |
| Assurance | Verification (`verification`) | Judge properties independently. |

`Excise.Core` is the domain boundary. `Excise.Rendering` may depend on it.
`Excise.Redaction` holds the redact-a-file workflow on top of Core. No shipped
code runs a third-party PDF tool; mutool and the others are for tests only.
`Excise.Avalonia`, the CLI, the desktop app, and the Android host consume those
layers; they do not become alternate PDF engines.

## Primary workflows

The main chains are:

- **Open and view (`open-view`)**: delivery resolves input → parser loads
  untrusted bytes → document model owns lifetime → renderer rasterizes requested
  pages → viewer schedules and presents → text model supplies search/selection.
- **Redact and save (`redact-save`)**: delivery captures intent → shared text
  semantics locate candidates → redaction removes glyph/image/carrier content →
  the shared safe-copy policy applies requested scrub and audit channels → the
  delivery adapter preserves its explicit encryption and presentation contract
  while the writer produces a fresh copy → independent verification judges
  saved bytes, extraction, and ink.
- **Edit and save (`edit-save`)**: delivery owns transient intent → typed domain
  mutations apply under conservation policy → writer serializes → reopened
  rendering and focused tests judge the result.
- **Verify signature (`verify-signature`)**: parser validates structure and byte
  ranges → security layer judges CMS integrity and permissions → platform layer
  evaluates trust where supported → independent fixtures/tools corroborate.

## State and ownership rules

- `PdfDocument` owns the object graph and lifetime, but focused mutation and
  conservation services own workflow-specific policy.
- The content-stream walker is the shared text and graphics semantic path.
  Redaction, text extraction, hidden-content review, and rendering are sinks on
  that walk. A new consumer adds a sink; it does not add a parser.
- Rendering draws. The walker owns text state (font included), clip, and colour
  for every content stream, including paths that never clip. Text-render-mode
  clips stay on the renderer because they need glyph outlines. That is not a
  second interpreter and not permission to create more walkers.
- A render operation owns one context. Operator-family modules receive the
  walker's state rather than recreating graphics or text state.
- Raster consumers share `SkiaRenderer` semantics but do not share an ambient
  bitmap cache. Their keys, memory budgets, invalidation events, and ownership
  differ, so cache unification would couple unrelated lifetimes.
- The reusable viewer owns layout, input, selection, accessibility, and render
  scheduling. Its typed viewport diagnostics and scroll intents expose values,
  never template controls. The desktop app owns product workflows, automation
  scenarios, artifact paths, and dialogs.
- CLI command adapters own option parsing, presentation, and exit/error
  translation. Focused handlers own typed delivery inputs/results,
  cancellation, and resource lifetime; they compose Core and Rendering
  without copying those engines or pushing console policy inward.
- Redacted-copy scrub and audit requests, options, statuses, and reports belong
  to `core-redaction`. Desktop dialogs, CLI notes/JSON/exit codes, file paths,
  passwords, and encryption choices are delivery adapters. Delivery surfaces
  may choose different explicit option sets, but they do not reimplement the
  underlying carrier, text, hidden-content, or raster audit policy.
- `MainWindowViewModel` builds the features of one window (`FeatureContext` and
  the `…Feature` classes) and names them for the views. A feature builds its own
  helpers from what the context shares and from the features built before it, and
  never takes the window's view-model.
- The app's folders refer to each other in one direction only. From the bottom:
  `Models` (which needs only the settings in `Services/Assistant`),
  `Services/Host` (interfaces to the window and its pickers), `Services`, the
  other folders in `Services`, `ViewModels`, `Views`, `SingleView` (the phone
  layout) and `Workspace` (windows and sessions), then `Composition` and `App`.
  A view model that needs something from a window asks through an interface in
  its own folder, such as `IDocumentSessionHost`.
- Operating-system services are accessed through narrow adapters;
  capability absence has an explicit outcome.

### Raster and bitmap lifetime ownership

| Consumer | Owner and contract | Retention and termination |
|---|---|---|
| Page viewer, both layouts | `ContinuousViewPipeline` owns grid keys, scheduling, coalescing, and a 200 MiB tile LRU. | Document/content invalidation cancels the document generation, drops slot references, and disposes the cache. LRU eviction releases cache ownership without disposing a bitmap that may still be bound to a realized image; it becomes collectible after the slot releases it. Visual-tree detach cancels work while preserving reattachable state. Single page is a layout of the same view that shows one page; it keeps the page it leaves on screen until the next one is drawn (`SinglePageTurn`). |
| Thumbnail sidebar | `ThumbnailSidebarSession` owns demand, prefetch/prewarm cancellation, and displayed Avalonia bitmaps; `ThumbnailCacheService` owns serialized raster requests and the persistent WebP cache. The whole-document prewarm starts only after a quiet period (`PrewarmIdleDelay`, pushed in from the `IdleTrimSeconds` preference — the app's one idle delay, 30 s by default) that any document activity restarts, and warms the disk cache through `WarmAsync`, which produces no bitmap (#1565). | Session reset/document replacement cancels background demand and disposes displayed bitmaps. The persistent cache is content/version keyed and trims least-recently-used document directories to 500 MiB; a missing or trimmed entry is regenerated. |
| Page-image export | `DocumentImageExportWorkflowService` owns the render/encode/write transaction through the internal `IPageImageRenderer` boundary. | Export renders the current live `PdfDocument` exactly once per requested page, retains no cache, observes caller cancellation, and disposes each bitmap immediately after encoding. App code owns prompts, permission checks, paths, and progress; Rendering owns raster semantics. |

The application responsiveness report is timing evidence, not cache telemetry.
Schema version 2 reports document-open phases only. Hosts that need interactive
cache evidence call `PdfViewerControl.GetRenderDiagnostics()`, whose immutable
snapshot covers the page view's tiles and composites.

## Cross-cutting invariants

### Security

- All PDF input is untrusted and subject to bounded size, nesting, recursion,
  decompression, time, and native-resource policies.
- Redaction never degrades to visual covering or reports located matches as
  verified removals.
- Integrity, cryptographic validity, trust, permissions, and conformance are
  separate results.
- Secrets and credentials are not stored in architecture data or source.

### Verification

- Security and fidelity claims use an independent oracle where one exists.
- Zero-test discovery, skipped gates, missing fixtures, unavailable tools, and
  clean results are distinguishable outcomes.

### Performance and maintainability

- Lazy loading, streaming, caching, and pooling require explicit ownership and
  bounded retention.
- File length and complexity metrics identify review candidates; responsibility,
  coupling, duplicate semantics, and state ownership determine the refactor.
- A decomposition preserves public API, saved bytes, rendered output, security
  properties, and measured hot-path budgets relevant to the changed boundary.

## Views and status

Do not add a prose implementation matrix here. Status and remaining work live in GitHub Issues.
